using System.Text.Json.Nodes;
using NightSight.Core.Models;

namespace NightSight.Core.Storage;

public sealed class MonitorSettings
{
    public bool Enabled { get; set; } = true;
    public bool NotificationsEnabled { get; set; } = true;

    /// <summary>Typer av notiser som är avstängda (se NotificationTypes).</summary>
    public List<string> MutedNotifications { get; set; } = new();
    public double CpuThresholdPercent { get; set; } = 25;
    public int CpuDurationMinutes { get; set; } = 2;
    public double RamHighGb { get; set; } = 4;
    public double LeakGrowthMbPerHour { get; set; } = 300;
    public double GpuIdleThresholdPercent { get; set; } = 20;
    public int GpuIdleDurationMinutes { get; set; } = 2;
    public int IdleMinutes { get; set; } = 5;
    public const int DefaultCpuTempWarningC = 95;
    public int CpuTempWarningC { get; set; } = DefaultCpuTempWarningC;
    public int GpuTempWarningC { get; set; } = 85;
    public bool EventLogAlerts { get; set; } = true;
    public bool GameSessionReports { get; set; } = true;

    /// <summary>Använd FPS-mätaren under spel (om den är godkänd).</summary>
    public bool FpsMeasurement { get; set; } = true;

    /// <summary>En lätt kontroll en gång per dygn som aviserar om nya allvarliga problem.</summary>
    public bool DailyCheck { get; set; } = true;

    /// <summary>Blinka rött med en inkopplad Nanoleaf-ljusslinga när hårdvaran är i fara.</summary>
    public bool NanoleafWarning { get; set; } = true;
}

public sealed class AppSettings
{
    public MonitorSettings Monitor { get; set; } = new();

    /// <summary>"sv", "en" eller null (följer Windows språk).</summary>
    public string? Language { get; set; }
    public bool StartWithWindows { get; set; }
    public bool LaptopHighPerformanceOnAc { get; set; }
    /// <summary>Användaren har valt att behålla Chromes lokala AI-modell.</summary>
    public bool KeepChromeAi { get; set; }
    public int DriverAgeWarningDays { get; set; } = 183;
    public int UptimeWarningDays { get; set; } = 7;
    public double DiskWarningPercent { get; set; } = 85;
    public double DiskProblemPercent { get; set; } = 90;
    public List<string> SkippedVersions { get; set; } = new();
    public DateTimeOffset? RemindUpdateAfter { get; set; }

    /// <summary>Räkna den här installationen i antalet användare (se UsageCounter).</summary>
    public bool ShareUsageCount { get; set; } = true;
}

/// <summary>Notiser som visats, nyaste först. Target säger var mer information finns.</summary>
public sealed class NotificationLog
{
    public const int Max = 200;
    public List<NotificationEntry> Items { get; set; } = new();

    /// <summary>Notiser efter denna tid är olästa.</summary>
    public DateTimeOffset SeenUntil { get; set; }
}

public sealed class NotificationEntry
{
    public DateTimeOffset Time { get; set; }
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public string Target { get; set; } = "";
    public List<string> Steps { get; set; } = new();
}

public sealed class ChangeHistory
{
    public List<ChangeRecord> Changes { get; set; } = new();
}

/// <summary>Senaste analysen, så att den finns kvar efter en omstart eller uppdatering.</summary>
public sealed class SavedAnalysis
{
    public DateTimeOffset? Time { get; set; }

    /// <summary>Versionen och språket analysen gjordes med.</summary>
    public string Version { get; set; } = "";
    public string Language { get; set; } = "";
    public List<CheckResult> Results { get; set; } = new();

    public static SavedAnalysis From(IEnumerable<CheckResult> results, DateTimeOffset time, string version) => new()
    {
        Time = time,
        Version = version,
        Language = L.Current,
        // Genvägarna sparas inte: de byggs alltid från programmets egen fasta lista.
        Results = results.Select(r => r with { Shortcuts = Array.Empty<Shortcut>() }).ToList(),
    };

    /// <summary>Resultaten klara att visa. Kontroller som inte längre finns tas bort och genvägarna byggs om.</summary>
    public IReadOnlyList<CheckResult> Restore(IEnumerable<string> knownChecks)
    {
        var known = knownChecks.ToHashSet();
        return Results.Where(r => known.Contains(r.CheckId))
            .Select(r => r with
            {
                Shortcuts = r.Status is CheckStatus.Problem or CheckStatus.ImprovementPossible || r.FixSteps.Count > 0
                    ? ShortcutCatalog.For(r.CheckId)
                    : Array.Empty<Shortcut>(),
            })
            .ToList();
    }
}

/// <summary>Programmets interna tillstånd (t.ex. senaste observationer och uppdateringsstatus).</summary>
public sealed class AppState
{
    public PcieObservation? PcieUnderLoad { get; set; }
    public DateTimeOffset? LastEventLogCheck { get; set; }
    public PendingUpdate? PendingUpdate { get; set; }
    public string? LastRunVersion { get; set; }

    /// <summary>Dagen (UTC, yyyy-MM-dd) då installationen senast räknades.</summary>
    public string? LastUsageCount { get; set; }
    public List<Monitoring.GameSessionReport> GameSessions { get; set; } = new();

    /// <summary>Senaste dygnskontrollen, och vilka problem som redan aviserats (kontroll → när).</summary>
    public DateTimeOffset? LastDailyCheck { get; set; }
    public Dictionary<string, DateTimeOffset> NotifiedProblems { get; set; } = new();
}

public sealed class PcieObservation
{
    public string GpuName { get; set; } = "";
    public int GenCurrent { get; set; }
    public int GenMax { get; set; }
    public int WidthCurrent { get; set; }
    public int WidthMax { get; set; }
    public int UtilizationPercent { get; set; }
    public DateTimeOffset Time { get; set; }
}

public sealed class PendingUpdate
{
    public string FromVersion { get; set; } = "";
    public string ToVersion { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
}

/// <summary>Samlar datafilerna i %APPDATA%\NightSight med deras schemaversioner och migreringar.</summary>
public static class Stores
{
    public const int SettingsVersion = 1;
    public const int HistoryVersion = 1;
    public const int StateVersion = 1;
    public const int AnalysisVersion = 1;

    /// <summary>
    /// Version 0 = filer från före schema_version infördes. De får fältet och saknade
    /// värden fylls i med standardvärden vid inläsning.
    /// </summary>
    public static readonly IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> SettingsMigrations =
        new Dictionary<int, Func<JsonObject, JsonObject>>
        {
            [0] = o =>
            {
                // Tidigt format hade tröskeln på toppnivå: "cpu_threshold": 30
                if (o["cpu_threshold"] is JsonValue v && v.TryGetValue<double>(out var cpu))
                {
                    var monitor = o["monitor"] as JsonObject ?? new JsonObject();
                    monitor["cpu_threshold_percent"] = cpu;
                    o["monitor"] = monitor;
                    o.Remove("cpu_threshold");
                }
                return o;
            },
        };

    public static readonly IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> HistoryMigrations =
        new Dictionary<int, Func<JsonObject, JsonObject>>
        {
            [0] = o =>
            {
                // Tidigt format: en ren lista med ändringar i fältet "items".
                if (o["items"] is JsonArray items && o["changes"] is null)
                {
                    o.Remove("items");
                    o["changes"] = items;
                }
                return o;
            },
        };

    public static readonly IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> StateMigrations =
        new Dictionary<int, Func<JsonObject, JsonObject>> { [0] = o => o };

    public static DataStore<AppSettings> Settings { get; private set; } = null!;
    public static DataStore<ChangeHistory> History { get; private set; } = null!;
    public static DataStore<AppState> State { get; private set; } = null!;
    public static DataStore<NotificationLog> Notifications { get; private set; } = null!;
    public static DataStore<SavedAnalysis> Analysis { get; private set; } = null!;

    public static void Initialize()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        Settings = new DataStore<AppSettings>(AppPaths.SettingsFile, SettingsVersion, SettingsMigrations);
        History = new DataStore<ChangeHistory>(AppPaths.HistoryFile, HistoryVersion, HistoryMigrations);
        State = new DataStore<AppState>(AppPaths.StateFile, StateVersion, StateMigrations);
        Analysis = new DataStore<SavedAnalysis>(AppPaths.AnalysisFile, AnalysisVersion, StateMigrations);
        Notifications = new DataStore<NotificationLog>(AppPaths.NotificationsFile, StateVersion, StateMigrations);

        // Kör migreringar direkt vid start genom att läsa in alla filer.
        Settings.Load();
        History.Load();
        State.Load();
    }
}
