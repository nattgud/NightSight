using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Serilog;

namespace NightSight.Core.Platform.Windows;

/// <summary>
/// Läser processlistan (med förälder, sökväg och starttid) och kontrollerar inbäddade signaturer.
/// Öppnar processer bara med rätten "begränsad läsning" och ändrar aldrig något.
/// Signaturkontrollen går inte ut på nätet (ingen återkallningskontroll) och resultatet sparas per fil.
/// </summary>
public sealed class ProcessInspector : IProcessInspector
{
    private readonly ConcurrentDictionary<string, SignatureState> _signatures = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ProcDetail> Snapshot()
    {
        var list = new List<ProcDetail>();
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref e)) return list;
            do
            {
                var pid = (int)e.th32ProcessID;
                if (pid <= 4) continue; // Idle och System
                var (path, started) = Details(pid);
                list.Add(new ProcDetail(pid, (int)e.th32ParentProcessID, e.szExeFile ?? "", path, started));
            }
            while (Process32NextW(snap, ref e));
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Processlistan kunde inte läsas helt");
        }
        finally
        {
            CloseHandle(snap);
        }
        return list;
    }

    private static (string? Path, DateTime? Started) Details(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == IntPtr.Zero) return (null, null);
        try
        {
            string? path = null;
            var sb = new StringBuilder(1024);
            var size = (uint)sb.Capacity;
            if (QueryFullProcessImageNameW(h, 0, sb, ref size)) path = sb.ToString(0, (int)size);
            DateTime? started = GetProcessTimes(h, out var c, out _, out _, out _) && c > 0 ? DateTime.FromFileTimeUtc(c) : null;
            return (path, started);
        }
        finally
        {
            CloseHandle(h);
        }
    }

    public SignatureState Signature(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return SignatureState.Unknown;
            var key = $"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            return _signatures.GetOrAdd(key, _ => Verify(path));
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Signaturen för {Path} kunde inte kontrolleras", path);
            return SignatureState.Unknown;
        }
    }

    private static SignatureState Verify(string path)
    {
        var file = Marshal.StringToHGlobalUni(path);
        var info = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        var data = new WINTRUST_DATA
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
            dwUIChoice = WTD_UI_NONE,
            fdwRevocationChecks = WTD_REVOKE_NONE,
            dwUnionChoice = WTD_CHOICE_FILE,
            dwStateAction = WTD_STATEACTION_VERIFY,
            dwProvFlags = WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL,
        };
        try
        {
            Marshal.StructureToPtr(new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = file }, info, false);
            data.pFile = info;
            var action = WintrustActionGenericVerifyV2;
            var hr = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            return unchecked((uint)hr) switch
            {
                0 => SignatureState.Signed,
                TRUST_E_NOSIGNATURE or TRUST_E_SUBJECT_FORM_UNKNOWN or TRUST_E_PROVIDER_UNKNOWN => SignatureState.Unsigned,
                TRUST_E_BAD_DIGEST or TRUST_E_EXPLICIT_DISTRUST or CERT_E_UNTRUSTEDROOT or CERT_E_CHAINING or TRUST_E_CERT_SIGNATURE => SignatureState.Invalid,
                _ => SignatureState.Unknown, // t.ex. utgånget certifikat utan tidsstämpel – inte ett tydligt tecken
            };
        }
        finally
        {
            Marshal.FreeHGlobal(info);
            Marshal.FreeHGlobal(file);
        }
    }

    private const uint TH32CS_SNAPPROCESS = 0x2;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint WTD_UI_NONE = 2, WTD_REVOKE_NONE = 0, WTD_CHOICE_FILE = 1;
    private const uint WTD_STATEACTION_VERIFY = 1, WTD_STATEACTION_CLOSE = 2;
    private const uint WTD_REVOCATION_CHECK_NONE = 0x10, WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;
    private const uint TRUST_E_NOSIGNATURE = 0x800B0100, TRUST_E_SUBJECT_FORM_UNKNOWN = 0x800B0003, TRUST_E_PROVIDER_UNKNOWN = 0x800B0001;
    private const uint TRUST_E_BAD_DIGEST = 0x80096010, TRUST_E_EXPLICIT_DISTRUST = 0x800B0111, CERT_E_UNTRUSTEDROOT = 0x800B0109;
    private const uint CERT_E_CHAINING = 0x800B010A, TRUST_E_CERT_SIGNATURE = 0x80096004;
    private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public UIntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("wintrust.dll", SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
}
