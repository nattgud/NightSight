using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace NightSight.Fps;

/// <summary>
/// En ETW-session i realtid som bara tar emot "en bildruta visades"-händelser från DXGI, D3D9 och grafikdrivrutinen
/// (samma källor som PresentMon använder). Händelserna filtreras redan i Windows på händelse-id, så att
/// bara de få typerna når programmet. Kräver administratörsbehörighet.
/// </summary>
public sealed unsafe class PresentTrace : IDisposable
{
    public const string SessionName = "NightSight-FPS";

    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnl = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    // DxgKrnl: Present, PresentHistory (start), PresentHistoryDetailed (start), Blit, Flip, FlipMultiPlaneOverlay.
    private static readonly ushort[] DxgKrnlIds = { 184, 171, 215, 166, 168, 252 };

    private static FrameCounter? _counter;
    private ulong _session;
    private ulong _consumer = InvalidHandle;
    private Thread? _thread;
    private IntPtr _props;

    private const ulong InvalidHandle = ulong.MaxValue;
    private const int PropsSize = 120;
    private const int NameChars = 256;

    public PresentTrace(FrameCounter counter) => _counter = counter;

    /// <summary>Startar sessionen. Returnerar 0 vid lyckat, annars Windows felkod.</summary>
    public uint Start()
    {
        if (sizeof(EVENT_TRACE_PROPERTIES) != PropsSize) return 1;
        var total = PropsSize + NameChars * 2;
        _props = Marshal.AllocHGlobal(total);
        InitProps(total);

        var err = StartTraceW(out _session, SessionName, _props);
        if (err == ERROR_ALREADY_EXISTS)
        {
            // En gammal session (t.ex. efter en krasch): stoppa den och försök igen.
            InitProps(total);
            ControlTraceW(0, SessionName, _props, EVENT_TRACE_CONTROL_STOP);
            InitProps(total);
            err = StartTraceW(out _session, SessionName, _props);
        }
        if (err != 0) return err;

        err = Enable(Dxgi, 0x2, new ushort[] { 42 });
        var d3d9 = Enable(D3D9, 0x2, new ushort[] { 1 });
        var krnl = Enable(DxgKrnl, 0x8000000, DxgKrnlIds); // nyckelordet "Present"
        if (err != 0 && d3d9 != 0 && krnl != 0)
        {
            Stop();
            return err;
        }

        var logfile = Marshal.AllocHGlobal(LogfileSize);
        try
        {
            new Span<byte>((void*)logfile, LogfileSize).Clear();
            var name = Marshal.StringToHGlobalUni(SessionName);
            *(IntPtr*)((byte*)logfile + 8) = name; // LoggerName
            *(uint*)((byte*)logfile + 28) = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD;
            *(IntPtr*)((byte*)logfile + 424) = (IntPtr)(delegate* unmanaged[Stdcall]<EVENT_RECORD*, void>)&OnEvent;
            _consumer = OpenTraceW(logfile);
            Marshal.FreeHGlobal(name);
        }
        finally
        {
            Marshal.FreeHGlobal(logfile);
        }
        if (_consumer == InvalidHandle)
        {
            var e = (uint)Marshal.GetLastPInvokeError();
            Stop();
            return e == 0 ? 1u : e;
        }

        _thread = new Thread(() =>
        {
            var h = _consumer;
            ProcessTrace(&h, 1, IntPtr.Zero, IntPtr.Zero);
        }) { IsBackground = true, Name = "etw", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
        return 0;
    }

    private void InitProps(int total)
    {
        new Span<byte>((void*)_props, total).Clear();
        var p = (EVENT_TRACE_PROPERTIES*)_props;
        p->Wnode.BufferSize = (uint)total;
        p->Wnode.Flags = WNODE_FLAG_TRACED_GUID;
        p->Wnode.ClientContext = 1; // QPC-klocka
        p->BufferSize = 64; // kB
        p->MinimumBuffers = 4;
        p->MaximumBuffers = 16;
        p->LogFileMode = EVENT_TRACE_REAL_TIME_MODE;
        p->FlushTimer = 1;
        p->LoggerNameOffset = PropsSize;
    }

    private uint Enable(Guid provider, ulong keywords, ushort[] ids)
    {
        // Filtret: bara de här händelse-id:na släpps igenom.
        var filterSize = 4 + 2 * ids.Length;
        var filter = stackalloc byte[filterSize];
        filter[0] = 1; // FilterIn
        filter[1] = 0;
        *(ushort*)(filter + 2) = (ushort)ids.Length;
        for (var i = 0; i < ids.Length; i++) *(ushort*)(filter + 4 + 2 * i) = ids[i];

        var desc = new EVENT_FILTER_DESCRIPTOR { Ptr = (ulong)filter, Size = (uint)filterSize, Type = EVENT_FILTER_TYPE_EVENT_ID };
        var parameters = new ENABLE_TRACE_PARAMETERS { Version = 2, EnableFilterDesc = (IntPtr)(&desc), FilterDescCount = 1 };
        var err = EnableTraceEx2(_session, &provider, EVENT_CONTROL_CODE_ENABLE_PROVIDER, 4, keywords, 0, 0, &parameters);
        if (err != 0)
        {
            // Äldre Windows utan filterstöd: utan filter (fler händelser, men fortfarande bara nyckelordet).
            err = EnableTraceEx2(_session, &provider, EVENT_CONTROL_CODE_ENABLE_PROVIDER, 4, keywords, 0, 0, null);
        }
        return err;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static void OnEvent(EVENT_RECORD* rec)
    {
        var counter = _counter;
        if (counter is null) return;
        var id = rec->EventHeader.Id;
        var provider = rec->EventHeader.ProviderId;
        int source;
        if (provider == Dxgi) source = id == 42 ? 0 : -1;
        else if (provider == D3D9) source = id == 1 ? 1 : -1;
        else if (provider == DxgKrnl)
        {
            source = id switch { 184 => 2, 171 => 3, 215 => 4, 166 => 5, 168 => 6, 252 => 7, _ => -1 };
        }
        else source = -1;
        if (source < 0) return;
        counter.OnPresent((int)rec->EventHeader.ProcessId, source, rec->EventHeader.TimeStamp);
    }

    private void Stop()
    {
        if (_consumer != InvalidHandle)
        {
            CloseTrace(_consumer);
            _consumer = InvalidHandle;
        }
        if (_props != IntPtr.Zero)
        {
            InitProps(PropsSize + NameChars * 2);
            ControlTraceW(_session, null, _props, EVENT_TRACE_CONTROL_STOP);
            Marshal.FreeHGlobal(_props);
            _props = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        Stop();
        _thread?.Join(2000);
        _counter = null;
    }

    // ---- Windows-API ----

    private const uint ERROR_ALREADY_EXISTS = 183;
    private const uint WNODE_FLAG_TRACED_GUID = 0x00020000;
    private const uint EVENT_TRACE_REAL_TIME_MODE = 0x00000100;
    private const uint EVENT_TRACE_CONTROL_STOP = 1;
    private const uint EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1;
    private const uint EVENT_FILTER_TYPE_EVENT_ID = 0x80000200;
    private const uint PROCESS_TRACE_MODE_REAL_TIME = 0x00000100;
    private const uint PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;
    private const int LogfileSize = 448; // sizeof(EVENT_TRACE_LOGFILEW) på x64

    [StructLayout(LayoutKind.Sequential)]
    private struct WNODE_HEADER
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE_PROPERTIES
    {
        public WNODE_HEADER Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public IntPtr LoggerThread;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_FILTER_DESCRIPTOR
    {
        public ulong Ptr;
        public uint Size;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ENABLE_TRACE_PARAMETERS
    {
        public uint Version;
        public uint EnableProperty;
        public uint ControlFlags;
        public Guid SourceId;
        public IntPtr EnableFilterDesc;
        public uint FilterDescCount;
    }

    [StructLayout(LayoutKind.Explicit, Size = 80)]
    private struct EVENT_HEADER
    {
        [FieldOffset(12)] public uint ProcessId;
        [FieldOffset(16)] public long TimeStamp;
        [FieldOffset(24)] public Guid ProviderId;
        [FieldOffset(40)] public ushort Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_RECORD
    {
        public EVENT_HEADER EventHeader;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint StartTraceW(out ulong handle, string name, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong handle, string? name, IntPtr properties, uint control);

    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(ulong handle, Guid* provider, uint control, byte level,
        ulong matchAny, ulong matchAll, uint timeout, ENABLE_TRACE_PARAMETERS* parameters);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern ulong OpenTraceW(IntPtr logfile);

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong* handles, uint count, IntPtr start, IntPtr end);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong handle);
}
