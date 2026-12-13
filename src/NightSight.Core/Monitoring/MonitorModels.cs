namespace NightSight.Core.Monitoring;

/// <summary>Ett mätvärde för graferna (sparas var 10:e sekund, senaste timmen).</summary>
public sealed record MonitorSample(
    DateTimeOffset Time,
    double CpuPercent,
    double MemoryPercent,
    double? GpuPercent,
    double? CpuTempC,
    double? GpuTempC);

public enum AlertKind
{
    HighCpu,
    MemoryLeak,
    GpuWhenIdle,
    CpuTemperature,
    GpuTemperature,
    EventLog,
    GameSession,
    Security,
    DailyCheck,
    DiskWrites,
}

public sealed record MonitorAlert(
    string Key,
    AlertKind Kind,
    string Title,
    string Message,
    IReadOnlyList<string> Steps,
    DateTimeOffset Time)
{
    /// <summary>Hårdvaran är i fara (ljusslingan blinkar).</summary>
    public bool HardwareDanger { get; init; }
}

/// <summary>Processorbelastning per process, i procent av hela datorns kapacitet.</summary>
public sealed record ProcessCpu(int Pid, string Name, double Percent);

public sealed record ProcessMemory(int Pid, string Name, long PrivateBytes);

/// <summary>Hur mycket processen har skrivit sedan den startade.</summary>
public sealed record ProcessWrites(int Pid, long Created, string Name, long Bytes);

public sealed record ProcessGpu(int Pid, string Name, double Percent);

/// <summary>
/// Spelprocessen för sig. <see cref="CpuCores"/> är hur många kärnors arbete spelet gjorde (1,0 = en kärna för fullt),
/// null vid första mätningen.
/// </summary>
public sealed record GameProcessStats(double? CpuCores, long PrivateBytes, IReadOnlyList<ProcessMemory> TopOthers);

public sealed record SensorSnapshot(
    double? CpuTempC,
    double? GpuTempC,
    double? GpuLoadPercent,
    bool? GpuThermalThrottling,
    double? VramUsedMb = null,
    double? VramTotalMb = null,
    double? CpuLimitC = null)
{
    /// <summary>
    /// Över den här temperaturen varnar NightSight: strax under processorns egen gräns när den går att läsa,
    /// annars (eller om användaren har valt ett eget värde) värdet i Inställningar.
    /// </summary>
    public double CpuWarnAboveC(NightSight.Core.Storage.MonitorSettings s) =>
        CpuLimitC is { } limit && s.CpuTempWarningC == NightSight.Core.Storage.MonitorSettings.DefaultCpuTempWarningC ? limit - 4 : s.CpuTempWarningC;

    public static readonly SensorSnapshot Empty = new(null, null, null, null);
}

/// <summary>Systemdata för övervakningen. Separat gränssnitt så att logiken kan testas.</summary>
public interface IMonitorProbe
{
    /// <summary>Total processorbelastning sedan förra anropet (0–100).</summary>
    double TotalCpuPercent();

    /// <summary>Den hårdast belastade kärnan sedan förra anropet (0–100), null om okänt.</summary>
    double? MaxCoreCpuPercent();

    /// <summary>Andel använt RAM (0–100).</summary>
    double MemoryLoadPercent();

    /// <summary>Processorbelastning per process sedan förra anropet.</summary>
    IReadOnlyList<ProcessCpu> ProcessCpu();

    IReadOnlyList<ProcessMemory> ProcessMemory();

    IReadOnlyList<ProcessWrites> ProcessWrites() => [];

    /// <summary>Hur mycket som skrivits till alla SSD-diskar sedan datorn startade, null om okänt.</summary>
    long? SsdWritten() => null;

    /// <summary>Grafikkortsbelastning per process sedan förra anropet. Tom om räknarna saknas.</summary>
    IReadOnlyList<ProcessGpu> ProcessGpu();

    /// <summary>Sant om processen har ett synligt fönster.</summary>
    bool HasVisibleWindow(int pid);

    /// <summary>Spelprocessens egen belastning sedan förra anropet, plus de program som använder mest minne utöver spelet.</summary>
    GameProcessStats? GameProcess(int pid) => null;

    /// <summary>Grafikminne (MB) som processen använder, null om okänt.</summary>
    double? ProcessVramMb(int pid) => null;
}

public interface ISensorReader : IDisposable
{
    SensorSnapshot Read();

    /// <summary>
    /// Fläktar och pumpar. Läses bara när användaren tittar på dem (det kostar lite mer än vanliga läsningen).
    /// Tom lista om datorn inte rapporterar några fläktar.
    /// </summary>
    IReadOnlyList<NightSight.Core.Platform.FanReading> ReadFans() => Array.Empty<NightSight.Core.Platform.FanReading>();

    /// <summary>Alla värden från den utökade hårdvaruläsningen. Null om den är avstängd eller inte svarar.</summary>
    SensorReport? ReadExtended() => null;

    /// <summary>Klockfrekvenser per processor/grafikkort (MHz) från LibreHardwareMonitor, för icke-NVIDIA-kort.</summary>
    IReadOnlyList<(string Device, string Name, double Mhz)> ReadClocks() => Array.Empty<(string, string, double)>();
}
