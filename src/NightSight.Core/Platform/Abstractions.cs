using System.Globalization;
using System.Net;

namespace NightSight.Core.Platform;

/// <summary>Ett WMI/CIM-objekt som en ordbok med skiftlägesokänsliga nycklar.</summary>
public sealed class WmiObject : Dictionary<string, object?>
{
    public WmiObject() : base(StringComparer.OrdinalIgnoreCase) { }

    public WmiObject(IDictionary<string, object?> values) : base(values, StringComparer.OrdinalIgnoreCase) { }

    public string? Str(string key) => TryGetValue(key, out var v) && v is not null ? Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() : null;

    public long? Long(string key)
    {
        if (!TryGetValue(key, out var v) || v is null) return null;
        try
        {
            return v switch
            {
                string s => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null,
                _ => Convert.ToInt64(v, CultureInfo.InvariantCulture),
            };
        }
        catch
        {
            return null;
        }
    }

    public int? Int(string key) => Long(key) is { } l && l is >= int.MinValue and <= int.MaxValue ? (int)l : null;

    public bool? Bool(string key) => TryGetValue(key, out var v) && v is bool b ? b : null;

    public IReadOnlyList<long> LongArray(string key)
    {
        if (!TryGetValue(key, out var v) || v is null) return Array.Empty<long>();
        if (v is Array arr)
        {
            var list = new List<long>();
            foreach (var item in arr)
            {
                try { list.Add(Convert.ToInt64(item, CultureInfo.InvariantCulture)); } catch { /* ignorera konstiga värden */ }
            }
            return list;
        }
        return Long(key) is { } single ? new[] { single } : Array.Empty<long>();
    }

    public IReadOnlyList<string> StrArray(string key)
    {
        if (!TryGetValue(key, out var v) || v is null) return Array.Empty<string>();
        if (v is Array arr) return arr.Cast<object?>().Where(o => o is not null).Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)!).ToList();
        return new[] { Convert.ToString(v, CultureInfo.InvariantCulture)! };
    }
}

public interface IWmi
{
    /// <summary>Kör en WQL-fråga. Kastar aldrig; returnerar tom lista vid fel.</summary>
    IReadOnlyList<WmiObject> Query(string wql, string scope = @"root\cimv2");
}

public enum RegHive { CurrentUser, LocalMachine }

public interface IRegistry
{
    object? GetValue(RegHive hive, string key, string name);
    IReadOnlyList<string> GetSubKeyNames(RegHive hive, string key);
    IReadOnlyList<string> GetValueNames(RegHive hive, string key);
    bool KeyExists(RegHive hive, string key);

    /// <summary>Skriver endast under HKCU (godkända automatiska ändringar och autostart).</summary>
    void SetUserDword(string key, string name, int value);
    void SetUserString(string key, string name, string value);
    void DeleteUserValue(string key, string name);
}

public sealed record EventEntry(string Provider, int Id, DateTime Time, string? Message);

public interface IEventLogReader
{
    IReadOnlyList<EventEntry> Read(string logName, string xpath, int max = 500);
}

public sealed record DisplayMode(int Width, int Height, int BitsPerPixel, int RefreshHz, bool Interlaced = false)
{
    public override string ToString() => $"{Width}×{Height} @ {RefreshHz} Hz";
}

public sealed record DisplayInfo
{
    /// <summary>GDI-namn, t.ex. \\.\DISPLAY1.</summary>
    public required string DeviceName { get; init; }
    public string MonitorName { get; init; } = L.T("Skärm", "Display");
    public string AdapterName { get; init; } = "";
    public bool IsPrimary { get; init; }
    public required DisplayMode Current { get; init; }
    public IReadOnlyList<DisplayMode> Modes { get; init; } = Array.Empty<DisplayMode>();
    public string? MonitorDevicePath { get; init; }

    /// <summary>HDMI, DisplayPort, DVI, VGA, Inbyggd, USB-C eller null om okänt.</summary>
    public string? Connection { get; init; }
    public byte[]? Edid { get; init; }
}

public enum DisplayChangeResult { Success, RestartRequired, Failed, BadMode, NotSupported }

public interface IDisplayApi
{
    IReadOnlyList<DisplayInfo> GetDisplays();
    DisplayChangeResult TestMode(string deviceName, DisplayMode mode);
    DisplayChangeResult ApplyMode(string deviceName, DisplayMode mode);
}

public sealed record PowerScheme(Guid Id, string Name);

public sealed record PowerStatus(bool OnAc, bool HasBattery, bool BatterySaverOn, int? BatteryPercent, Guid? OverlayScheme);

public interface IPowerApi
{
    Guid? GetActiveScheme();
    IReadOnlyList<PowerScheme> GetSchemes();
    bool SetActiveScheme(Guid scheme);
    PowerStatus GetStatus();
}

public sealed record ProcInfo(int Pid, string Name, string? Path);

public interface IProcessApi
{
    IReadOnlyList<ProcInfo> GetProcesses();
}

/// <summary>En körande process med förälder och starttid (för kontrollen av förklädda program).</summary>
public sealed record ProcDetail(int Pid, int ParentPid, string Name, string? Path, DateTime? Started);

public enum SignatureState { Unknown, Signed, Unsigned, Invalid }

/// <summary>Läser processer och kontrollerar digitala signaturer. Läser bara – ändrar aldrig något.</summary>
public interface IProcessInspector
{
    IReadOnlyList<ProcDetail> Snapshot();

    /// <summary>Inbäddad Authenticode-signatur. Filer som bara är katalogsignerade (Windows egna) räknas som Unsigned.</summary>
    SignatureState Signature(string path);
}

public sealed class NullProcessInspector : IProcessInspector
{
    public static readonly NullProcessInspector Instance = new();
    public IReadOnlyList<ProcDetail> Snapshot() => Array.Empty<ProcDetail>();
    public SignatureState Signature(string path) => SignatureState.Unknown;
}

public sealed record DriveData(string Name, long TotalBytes, long FreeBytes, bool IsSystemDrive);

public interface IDriveApi
{
    IReadOnlyList<DriveData> GetFixedDrives();
}

public interface IFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string? ReadAllText(string path);
    byte[]? ReadAllBytes(string path);
    IReadOnlyList<string> GetFiles(string dir, string pattern);

    /// <summary>Storlek i byte. Partial = true om vissa delar inte gick att läsa.</summary>
    (long Bytes, bool Partial) GetDirectorySize(string dir, CancellationToken ct = default);
}

public sealed record NetAdapter(string Name, string Description, bool IsWireless, long SpeedBitsPerSecond, bool HasGateway);

public sealed record WifiInfo(string? Ssid, double? FrequencyGHz, int? SignalQuality, int? RssiDbm, double? RxMbps, double? TxMbps, string? PhyType)
{
    /// <summary>Windows nekade åtkomst (platsbehörighet saknas i Windows 11).</summary>
    public bool AccessDenied { get; init; }
    public static WifiInfo Denied => new(null, null, null, null, null, null, null) { AccessDenied = true };
}

public sealed record PingStats(int Sent, int Received, double AverageMs, double JitterMs, double MinMs, double MaxMs)
{
    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
}

public enum WifiEncryption { Unknown, Open, Wep, OldWpa, Good }

public sealed record WifiNetwork(string Name, WifiEncryption Encryption, bool AutoConnect);

/// <summary>Current är null om datorn inte använder Wi-Fi eller om Windows nekar läsning.</summary>
public sealed record WifiSecurityInfo(WifiNetwork? Current, IReadOnlyList<WifiNetwork> Saved);

/// <summary>Manual = inskriven på datorn, annars utdelad av routern.</summary>
public sealed record DnsServer(IPAddress Address, string Adapter, bool Manual);

public sealed record TcpConnection(int Pid, IPAddress Remote, int RemotePort);

public sealed record PortMapping(int ExternalPort, int InternalPort, string Protocol, string Client, string Description, bool Enabled = true);

/// <summary>Answered = routern svarade på UPnP.</summary>
public sealed record RouterPorts(bool Answered, IReadOnlyList<PortMapping> Open, IPAddress? LocalAddress);

public enum SiteTrust { Genuine, Fake, NoAnswer }

/// <summary>Test som går ut på nätverket. Får bara köras när användaren startar det.</summary>
public interface IRouterProbe
{
    Task<RouterPorts> GetOpenPortsAsync(CancellationToken ct);
    Task<SiteTrust> CheckSiteAsync(string host, CancellationToken ct);
}

/// <summary>WearPercent är diskens egen uppgift om hur stor del av livslängden som är förbrukad (null om okänt).</summary>
public sealed record SsdInfo(int Index, string Name, int? WearPercent, double? WrittenTb, long? WrittenSinceBoot);

public interface ISsdApi
{
    IReadOnlyList<SsdInfo> Read();
    long? TotalWrittenSinceBoot();
}

public interface INetworkApi
{
    WifiSecurityInfo GetWifiSecurity() => new(null, []);
    IReadOnlyList<DnsServer> GetDnsServers() => [];
    IReadOnlyList<TcpConnection> GetConnections() => [];

    IReadOnlyList<NetAdapter> GetActiveAdapters();
    WifiInfo? GetWifiInfo();

    /// <summary>Sant om nätverkskortet säkert klarar minst 1 Gbit/s, null om okänt.</summary>
    bool? IsGigabitCapable(NetAdapter adapter);

    Task<PingStats> PingAsync(string host, int count, TimeSpan interval, CancellationToken ct);

    /// <summary>Genererar trafik (nedladdning eller uppladdning) tills token avbryts.</summary>
    Task GenerateLoadAsync(bool upload, CancellationToken ct);
}

public sealed record NvGpu(
    string Name,
    int? PcieGenCurrent, int? PcieGenMax, int? PcieWidthCurrent, int? PcieWidthMax,
    long? Bar1TotalBytes, long? VramTotalBytes,
    int? TemperatureC, int? UtilizationPercent, bool? ThermalThrottling,
    NvGpuClocks? Clocks = null);

/// <summary>Klockfrekvenser, fläkt och effekt. Allt är null om drivrutinen inte rapporterar det.</summary>
public sealed record NvGpuClocks(
    int? CoreMhz, int? CoreMaxMhz, int? MemoryMhz, int? MemoryMaxMhz,
    int? FanPercent, double? PowerWatts, double? PowerLimitWatts,
    int? CoreOffsetMhz, int? MemoryOffsetMhz, string? DriverVersion)
{
    /// <summary>Sant när någon har lagt på en klockoffset (överklockning eller underklockning).</summary>
    public bool IsOffset => CoreOffsetMhz is not (null or 0) || MemoryOffsetMhz is not (null or 0);
}

public interface IGpuApi
{
    /// <summary>NVIDIA-kort via NVML. Tom lista om NVML saknas.</summary>
    IReadOnlyList<NvGpu> GetNvidiaGpus();

    /// <summary>PCIe-länk för en PCI-enhet (alla tillverkare) via enhetsegenskaper. Null om okänt.</summary>
    PcieLink? GetPcieLink(string pnpDeviceId);
}

/// <summary>En fläkt eller pump. Värden som inte går att läsa är null.</summary>
public sealed record FanReading(string Device, string Name, double? Rpm, double? Percent);

public sealed record PcieLink(int GenCurrent, int GenMax, int WidthCurrent, int WidthMax);

public interface IClock
{
    DateTimeOffset Now { get; }
    TimeSpan Uptime { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.Now;
    public TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);
}

/// <summary>Allt som kontrollerna läser systemdata genom. Byts mot attrapper i tester.</summary>
public sealed class SystemContext
{
    public required IWmi Wmi { get; init; }
    public required IRegistry Registry { get; init; }
    public required IEventLogReader EventLog { get; init; }
    public required IDisplayApi Displays { get; init; }
    public required IPowerApi Power { get; init; }
    public required IProcessApi Processes { get; init; }
    public required IDriveApi Drives { get; init; }
    public required IFileSystem Files { get; init; }
    public required INetworkApi Network { get; init; }
    public required IGpuApi Gpu { get; init; }
    public required IClock Clock { get; init; }
    public IProcessInspector Inspector { get; init; } = NullProcessInspector.Instance;

    public ISsdApi? Ssd { get; init; }
    public IRouterProbe? Router { get; init; }

    private MachineInfo? _machine;

    public MachineInfo Machine => _machine ??= MachineInfo.Detect(this);

    /// <summary>Sökvägar och miljövariabler (kan överskridas i tester).</summary>
    public Func<string, string?> Env { get; init; } = Environment.GetEnvironmentVariable;
}
