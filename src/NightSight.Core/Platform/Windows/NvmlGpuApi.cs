using System.Runtime.InteropServices;
using System.Text;
using Serilog;

namespace NightSight.Core.Platform.Windows;

/// <summary>NVIDIA Management Library (följer med NVIDIA-drivrutinen). Endast läsning.</summary>
public sealed class NvmlGpuApi : IGpuApi
{
    private static readonly object Gate = new();
    private static bool _unavailable;

    public IReadOnlyList<NvGpu> GetNvidiaGpus()
    {
        if (_unavailable) return Array.Empty<NvGpu>();
        lock (Gate)
        {
            try
            {
                if (nvmlInit_v2() != 0) return Array.Empty<NvGpu>();
                try
                {
                    if (nvmlDeviceGetCount_v2(out var count) != 0) return Array.Empty<NvGpu>();
                    var list = new List<NvGpu>();
                    for (uint i = 0; i < count; i++)
                    {
                        if (nvmlDeviceGetHandleByIndex_v2(i, out var d) != 0) continue;
                        var nameBuf = new byte[96];
                        var name = nvmlDeviceGetName(d, nameBuf, (uint)nameBuf.Length) == 0
                            ? Encoding.ASCII.GetString(nameBuf).TrimEnd('\0')
                            : "NVIDIA GPU";
                        int? U(Func<uint?> f) { try { return f() is { } v ? (int)v : null; } catch { return null; } }
                        var genCur = U(() => nvmlDeviceGetCurrPcieLinkGeneration(d, out var v) == 0 ? v : null);
                        var genMax = U(() => nvmlDeviceGetMaxPcieLinkGeneration(d, out var v) == 0 ? v : null);
                        var wCur = U(() => nvmlDeviceGetCurrPcieLinkWidth(d, out var v) == 0 ? v : null);
                        var wMax = U(() => nvmlDeviceGetMaxPcieLinkWidth(d, out var v) == 0 ? v : null);
                        var temp = U(() => nvmlDeviceGetTemperature(d, 0, out var v) == 0 ? v : null);
                        int? util = nvmlDeviceGetUtilizationRates(d, out var ur) == 0 ? (int)ur.gpu : null;
                        long? bar1 = nvmlDeviceGetBAR1MemoryInfo(d, out var bm) == 0 ? (long)bm.bar1Total : null;
                        long? vram = nvmlDeviceGetMemoryInfo(d, out var mm) == 0 ? (long)mm.total : null;
                        bool? thermal = null;
                        try
                        {
                            if (nvmlDeviceGetCurrentClocksThrottleReasons(d, out var reasons) == 0)
                            {
                                thermal = SlowedByHeat(d, reasons, temp);
                            }
                        }
                        catch (EntryPointNotFoundException)
                        {
                            // äldre/nyare NVML kan sakna funktionen
                        }
                        list.Add(new NvGpu(name, genCur, genMax, wCur, wMax, bar1, vram, temp, util, thermal, ReadClocks(d)));
                    }
                    return list;
                }
                finally
                {
                    nvmlShutdown();
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                _unavailable = true;
                return Array.Empty<NvGpu>();
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "NVML-anrop misslyckades");
                return Array.Empty<NvGpu>();
            }
        }
    }

    /// <summary>Klockor, fläkt, effekt och klockoffset. Varje värde läses för sig så att ett saknat värde inte stoppar resten.</summary>
    internal static NvGpuClocks ReadClocks(IntPtr d)
    {
        static T? Try<T>(Func<T?> f) where T : struct
        {
            try { return f(); }
            catch (EntryPointNotFoundException) { return null; }
            catch (Exception) { return null; }
        }
        // nvmlClockType: 0 grafik, 2 minne
        var core = Try(() => nvmlDeviceGetClockInfo(d, 0, out var v) == 0 ? (int?)v : null);
        var coreMax = Try(() => nvmlDeviceGetMaxClockInfo(d, 0, out var v) == 0 ? (int?)v : null);
        var mem = Try(() => nvmlDeviceGetClockInfo(d, 2, out var v) == 0 ? (int?)v : null);
        var memMax = Try(() => nvmlDeviceGetMaxClockInfo(d, 2, out var v) == 0 ? (int?)v : null);
        var fan = Try(() => nvmlDeviceGetFanSpeed(d, out var v) == 0 && v <= 100 ? (int?)v : null);
        var power = Try(() => nvmlDeviceGetPowerUsage(d, out var v) == 0 ? (double?)(v / 1000.0) : null);
        var limit = Try(() => nvmlDeviceGetEnforcedPowerLimit(d, out var v) == 0 ? (double?)(v / 1000.0) : null);
        // Offset finns från drivrutin 510 och framåt. Bärbara datorer svarar ofta "stöds inte".
        var coreOff = Try(() => nvmlDeviceGetGpcClkVfOffset(d, out var v) == 0 ? (int?)v : null);
        var memOff = Try(() => nvmlDeviceGetMemClkVfOffset(d, out var v) == 0 ? (int?)v : null);
        string? driver = null;
        try
        {
            var buf = new byte[80];
            if (nvmlSystemGetDriverVersion(buf, (uint)buf.Length) == 0) driver = Encoding.ASCII.GetString(buf).TrimEnd('\0');
        }
        catch
        {
            // valfritt
        }
        return new NvGpuClocks(core, coreMax, mem, memMax, fan, power, limit, coreOff, memOff, driver);
    }

    public PcieLink? GetPcieLink(string pnpDeviceId)
    {
        try
        {
            if (CM_Locate_DevNodeW(out var devInst, pnpDeviceId, 0) != 0) return null;
            int? Read(uint pid)
            {
                var key = new DEVPROPKEY { fmtid = PciDeviceProps, pid = pid };
                var buf = new byte[4];
                uint size = 4;
                if (CM_Get_DevNode_PropertyW(devInst, ref key, out _, buf, ref size, 0) != 0 || size < 4) return null;
                return BitConverter.ToInt32(buf, 0);
            }
            // pciprop.h: 9 CurrentLinkSpeed, 10 CurrentLinkWidth, 11 MaxLinkSpeed, 12 MaxLinkWidth
            var cs = Read(9);
            var cw = Read(10);
            var ms = Read(11);
            var mw = Read(12);
            if (cs is null || ms is null || cw is null || mw is null) return null;
            return new PcieLink(cs.Value, ms.Value, cw.Value, mw.Value);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "PCIe-egenskaper kunde inte läsas");
            return null;
        }
    }

    private static readonly Guid PciDeviceProps = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");

    [StructLayout(LayoutKind.Sequential)]
    internal struct DEVPROPKEY { public Guid fmtid; public uint pid; }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    internal static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    internal static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY propertyKey, out uint propertyType, byte[] buffer, ref uint bufferSize, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NvmlUtilization { public uint gpu; public uint memory; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NvmlBar1 { public ulong bar1Total; public ulong bar1Free; public ulong bar1Used; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NvmlMargin { public uint version; public int margin; }

    /// <summary>Så nära kortets egen temperaturgräns räknas drivrutinens värmesignal som verklig.</summary>
    private const int NearLimitC = 3;

    /// <summary>
    /// Bromsas kortet av värme? Drivrutinens signal (soft) kan vara aktiv även på ett svalt kort och räknas därför bara nära
    /// kortets gräns. Det är strax innan hårdvarans nödbroms (hard) slår till, som alltid räknas.
    /// </summary>
    internal static bool SlowedByHeat(bool soft, bool hard, int? marginC, int? tempC) =>
        hard || (soft && (marginC is { } m ? m <= NearLimitC : tempC >= 80));

    internal static bool SlowedByHeat(IntPtr device, ulong reasons, int? tempC)
    {
        bool soft = (reasons & 0x20UL) != 0, hard = (reasons & 0x40UL) != 0;
        return SlowedByHeat(soft, hard, soft && !hard ? MarginC(device) : null, tempC);
    }

    /// <summary>Grader kvar till kortets högsta arbetstemperatur, eller null om kortet inte anger någon.</summary>
    internal static int? MarginC(IntPtr device)
    {
        try
        {
            var m = new NvmlMargin { version = 8 | (1u << 24) };
            return nvmlDeviceGetMarginTemperature(device, ref m) == 0 ? m.margin : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null; // äldre drivrutin
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NvmlMemory { public ulong total; public ulong free; public ulong used; }

    private const string Dll = "nvml.dll";

    [DllImport(Dll)] internal static extern int nvmlInit_v2();
    [DllImport(Dll)] internal static extern int nvmlShutdown();
    [DllImport(Dll)] internal static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr device, out uint width);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetMaxPcieLinkWidth(IntPtr device, out uint width);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization util);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetBAR1MemoryInfo(IntPtr device, out NvmlBar1 bar1);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory mem);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetMarginTemperature(IntPtr device, ref NvmlMargin margin);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, int type, out uint mhz);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetGpcClkVfOffset(IntPtr device, out int offset);
    [DllImport(Dll)] internal static extern int nvmlDeviceGetMemClkVfOffset(IntPtr device, out int offset);
    [DllImport(Dll)] internal static extern int nvmlSystemGetDriverVersion(byte[] version, uint length);
}

public static class WindowsSystem
{
    /// <summary>Skapar en SystemContext med riktiga Windows-implementationer.</summary>
    public static SystemContext Create()
    {
        var wmi = new WmiQuery();
        return new SystemContext
        {
            Wmi = wmi,
            Registry = new RegistryAccess(),
            EventLog = new WindowsEventLogReader(),
            Displays = new DisplayApi(),
            Power = new PowerApi(),
            Processes = new ProcessApi(),
            Drives = new DriveApi(),
            Files = new FileSystemApi(),
            Network = new NetworkApi(wmi, new RegistryAccess()),
            Gpu = new NvmlGpuApi(),
            Clock = new SystemClock(),
            Inspector = new ProcessInspector(),
            Ssd = new SsdApi(),
            Router = new RouterProbe(),
        };
    }
}
