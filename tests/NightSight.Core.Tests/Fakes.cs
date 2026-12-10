using NightSight.Core;
using NightSight.Core.Platform;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace NightSight.Core.Tests;

public sealed class FakeWmi : IWmi
{
    public Dictionary<string, List<WmiObject>> Results { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Svaret väljs på klassnamnet efter FROM.</summary>
    public IReadOnlyList<WmiObject> Query(string wql, string scope = @"root\cimv2")
    {
        var from = wql.Split(" FROM ", StringSplitOptions.TrimEntries)[1].Split(' ')[0];
        return Results.TryGetValue(from, out var r) ? r : new List<WmiObject>();
    }

    public FakeWmi Add(string cls, params Dictionary<string, object?>[] rows)
    {
        Results[cls] = rows.Select(r => new WmiObject(r)).ToList();
        return this;
    }
}

public sealed class FakeEventLog : IEventLogReader
{
    public List<(string Log, EventEntry Entry)> Events { get; } = new();
    public string? LastXPath { get; private set; }

    /// <summary>Filtrerar på logg och på EventID/Provider i frågan, ungefär som Windows.</summary>
    public IReadOnlyList<EventEntry> Read(string logName, string xpath, int max = 500)
    {
        LastXPath = xpath;
        return Events.Where(e => e.Log == logName
                                 && xpath.Contains($"Provider[@Name='{e.Entry.Provider}']", StringComparison.OrdinalIgnoreCase)
                                 && xpath.Contains($"EventID={e.Entry.Id}"))
            .Select(e => e.Entry).Take(max).ToList();
    }

    public FakeEventLog Add(string provider, int id, string? message = null, string log = "System")
    {
        Events.Add((log, new EventEntry(provider, id, DateTime.Now.AddDays(-1), message)));
        return this;
    }
}

public sealed class FakeGpu : IGpuApi
{
    public List<NvGpu> Gpus { get; } = new();
    public IReadOnlyList<NvGpu> GetNvidiaGpus() => Gpus;
    public PcieLink? GetPcieLink(string pnpDeviceId) => null;
}

public sealed class FakeProcesses : IProcessApi
{
    public List<ProcInfo> List { get; } = new();
    public IReadOnlyList<ProcInfo> GetProcesses() => List;
}

file sealed class NullRegistry : IRegistry
{
    public object? GetValue(RegHive hive, string key, string name) => null;
    public IReadOnlyList<string> GetSubKeyNames(RegHive hive, string key) => [];
    public IReadOnlyList<string> GetValueNames(RegHive hive, string key) => [];
    public bool KeyExists(RegHive hive, string key) => false;
    public void SetUserDword(string key, string name, int value) { }
    public void SetUserString(string key, string name, string value) { }
    public void DeleteUserValue(string key, string name) { }
}

file sealed class NullDisplays : IDisplayApi
{
    public List<DisplayInfo> Displays { get; } = new();
    public IReadOnlyList<DisplayInfo> GetDisplays() => Displays;
    public DisplayChangeResult TestMode(string deviceName, DisplayMode mode) => DisplayChangeResult.NotSupported;
    public DisplayChangeResult ApplyMode(string deviceName, DisplayMode mode) => DisplayChangeResult.NotSupported;
}

file sealed class NullPower : IPowerApi
{
    public Guid? GetActiveScheme() => null;
    public IReadOnlyList<PowerScheme> GetSchemes() => [];
    public bool SetActiveScheme(Guid scheme) => false;
    public PowerStatus GetStatus() => new(true, false, false, null, null);
}

file sealed class NullDrives : IDriveApi
{
    public IReadOnlyList<DriveData> GetFixedDrives() => [];
}

file sealed class NullFiles : IFileSystem
{
    public bool FileExists(string path) => false;
    public bool DirectoryExists(string path) => false;
    public string? ReadAllText(string path) => null;
    public byte[]? ReadAllBytes(string path) => null;
    public IReadOnlyList<string> GetFiles(string dir, string pattern) => [];
    public (long Bytes, bool Partial) GetDirectorySize(string dir, CancellationToken ct = default) => (0, false);
}

file sealed class NullNetwork : INetworkApi
{
    public IReadOnlyList<NetAdapter> GetActiveAdapters() => [];
    public WifiInfo? GetWifiInfo() => null;
    public bool? IsGigabitCapable(NetAdapter adapter) => null;
    public Task<PingStats> PingAsync(string host, int count, TimeSpan interval, CancellationToken ct) => Task.FromResult(new PingStats(0, 0, 0, 0, 0, 0));
    public Task GenerateLoadAsync(bool upload, CancellationToken ct) => Task.CompletedTask;
}

public static class Fake
{
    public static SystemContext Context(FakeWmi? wmi = null, FakeEventLog? events = null, FakeGpu? gpu = null, FakeProcesses? procs = null) => new()
    {
        Wmi = wmi ?? new FakeWmi(),
        Registry = new NullRegistry(),
        EventLog = events ?? new FakeEventLog(),
        Displays = new NullDisplays(),
        Power = new NullPower(),
        Processes = procs ?? new FakeProcesses(),
        Drives = new NullDrives(),
        Files = new NullFiles(),
        Network = new NullNetwork(),
        Gpu = gpu ?? new FakeGpu(),
        Clock = new SystemClock(),
    };

    public static Dictionary<string, object?> Row(params (string Key, object? Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value);
}

/// <summary>Alla tester körs på svenska om inget annat sägs.</summary>
public abstract class SwedishTest
{
    protected SwedishTest() => L.Set(L.Swedish);
}
