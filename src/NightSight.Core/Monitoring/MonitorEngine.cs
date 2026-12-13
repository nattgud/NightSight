using NightSight.Core.Checks;
using NightSight.Core.Platform;
using NightSight.Core.Storage;

namespace NightSight.Core.Monitoring;

/// <summary>
/// Beslutslogiken för övervakningen. Tar emot mätvärden och avgör när en avisering ska visas.
/// Ingen I/O här, så allt kan testas med påhittade värden.
/// </summary>
public sealed class MonitorEngine
{
    private readonly Func<MonitorSettings> _settings;
    private readonly SustainedDetector _cpu = new();
    private readonly SustainedDetector _gpu = new();
    private readonly SustainedDetector _temp = new();
    private readonly LeakDetector _leak = new();
    private readonly AlertThrottle _throttle = new();

    public MonitorEngine(Func<MonitorSettings> settings) => _settings = settings;

    /// <summary>Processer som ofta arbetar när datorn är i vila och som inte är något att oroa sig för.</summary>
    public static readonly HashSet<string> CpuIgnore = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "Secure System",
        "MsMpEng", "MpDefenderCoreService", "NisSrv", "MRT", "smartscreen",
        "TiWorker", "TrustedInstaller", "MoUsoCoreWorker", "usocoreworker", "wuauclt", "UsoClient",
        "SearchIndexer", "SearchProtocolHost", "SearchFilterHost",
        "CompatTelRunner", "DeviceCensus", "sppsvc", "WmiPrvSE", "svchost", "dllhost",
        "NightSight", "NightSight.App", "NightSight.Elevated", "Update", "Setup",
    };

    /// <summary>Kända program som använder grafikkortet utan att det är konstigt.</summary>
    public static readonly HashSet<string> GpuAllow = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "csrss", "explorer", "System", "Idle",
        "chrome", "msedge", "msedgewebview2", "firefox", "opera", "opera_gx", "brave", "vivaldi",
        "vlc", "mpc-hc64", "mpc-hc", "mpc-be64", "PotPlayerMini64", "Video.UI", "Microsoft.Media.Player", "mpv", "Plex", "PlexMediaPlayer",
        "obs64", "obs32", "Streamlabs OBS", "wallpaper32", "wallpaper64", "webwallpaper32", "Lively", "Livelywpf",
        "Spotify", "Discord", "steamwebhelper", "steam", "EpicGamesLauncher", "EADesktop", "GalaxyClient",
        "NVIDIA Broadcast", "nvcontainer", "nvsphelper64", "NVIDIA Share", "NVIDIA app", "NVIDIA Overlay",
        "RadeonSoftware", "AMDRSServ", "AMDRSSrcExt", "amdow", "atieclxx",
        "ms-teams", "Teams", "Zoom", "slack", "Photoshop", "blender", "Resolve", "Premiere Pro",
        "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost", "Widgets", "WidgetService", "PhoneExperienceHost",
        "LockApp", "ApplicationFrameHost", "SystemSettings", "NightSight", "NightSight.App",
    };

    private static readonly HashSet<string> MemoryIgnore = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "Secure System", "vmmem", "vmmemWSL", "MsMpEng",
    };

    private static readonly TimeSpan ProcessCooldown = TimeSpan.FromHours(6);
    private static readonly TimeSpan TempCooldown = TimeSpan.FromHours(1);
    private static readonly TimeSpan LeakCooldown = TimeSpan.FromHours(12);
    private static readonly long TrackLeakFromBytes = 300L * 1024 * 1024;

    /// <summary>Process som drar mycket processorkraft länge när ingen använder datorn.</summary>
    public IReadOnlyList<MonitorAlert> EvaluateCpu(DateTimeOffset now, bool computerIdle, IReadOnlyList<ProcessCpu> processes)
    {
        var s = _settings();
        var alerts = new List<MonitorAlert>();
        if (!computerIdle)
        {
            _cpu.RetainOnly(Array.Empty<string>());
            return alerts;
        }

        var keys = new List<string>();
        foreach (var p in processes)
        {
            if (CpuIgnore.Contains(p.Name)) continue;
            var key = $"{p.Name.ToLowerInvariant()}:{p.Pid}";
            keys.Add(key);
            var sustained = _cpu.Update(key, p.Percent >= s.CpuThresholdPercent, now, TimeSpan.FromMinutes(s.CpuDurationMinutes));
            if (!sustained) continue;
            if (!_throttle.ShouldAlert("cpu:" + p.Name.ToLowerInvariant(), now, ProcessCooldown)) continue;
            alerts.Add(new MonitorAlert(
                "cpu:" + p.Name, AlertKind.HighCpu,
                L.T($"{p.Name} belastar processorn", $"{p.Name} is loading the processor"),
                L.T($"{p.Name}.exe har använt omkring {p.Percent:0} % av processorn i mer än {s.CpuDurationMinutes} minuter medan datorn varit i vila.", $"{p.Name}.exe has used about {p.Percent:0} % of the processor for more than {s.CpuDurationMinutes} minutes while the PC has been idle."),
                new[]
                {
                    L.T("Om du vet vad programmet gör (t.ex. en uppdatering, rendering eller nedladdning) kan du bortse från detta.", "If you know what the program does (e.g. an update, rendering or download) you can ignore this."),
                    L.T("Annars: öppna Aktivitetshanteraren (Ctrl + Skift + Esc), leta upp programmet och avsluta det.", "Otherwise: open Task Manager (Ctrl + Shift + Esc), find the program and end it."),
                    L.T("Om programmet är okänt eller kommer tillbaka: kör en genomsökning i Windows-säkerhet → Virus- och hotskydd.", "If the program is unknown or comes back: run a scan in Windows Security → Virus & threat protection."),
                },
                now));
        }
        _cpu.RetainOnly(keys);
        return alerts;
    }

    /// <summary>Process som använder mycket RAM och stadigt ökar (minnesläcka).</summary>
    public IReadOnlyList<MonitorAlert> EvaluateMemory(DateTimeOffset now, double memoryLoadPercent, IReadOnlyList<ProcessMemory> processes)
    {
        var s = _settings();
        var alerts = new List<MonitorAlert>();
        var keys = new List<string>();
        foreach (var p in processes)
        {
            if (MemoryIgnore.Contains(p.Name) || p.PrivateBytes < TrackLeakFromBytes) continue;
            var key = $"{p.Name.ToLowerInvariant()}:{p.Pid}";
            keys.Add(key);
            var mb = p.PrivateBytes / 1024d / 1024d;
            _leak.Add(key, now, mb);
            var r = _leak.Evaluate(key, TimeSpan.FromMinutes(30));
            if (r is null || !LeakDetector.IsLeak(r, s.LeakGrowthMbPerHour)) continue;
            var high = mb >= s.RamHighGb * 1024 || memoryLoadPercent >= 85;
            if (!high) continue;
            if (!_throttle.ShouldAlert("mem:" + p.Name.ToLowerInvariant(), now, LeakCooldown)) continue;
            alerts.Add(new MonitorAlert(
                "mem:" + p.Name, AlertKind.MemoryLeak,
                L.T($"{p.Name} använder allt mer minne", $"{p.Name} is using more and more memory"),
                L.T($"{p.Name}.exe har ökat från {r.FirstMb / 1024:0.0} GB till {r.LastMb / 1024:0.0} GB på {FormatSpan(r.Span)} (cirka {r.SlopeMbPerHour:0} MB per timme). ", $"{p.Name}.exe has grown from {r.FirstMb / 1024:0.0} GB to {r.LastMb / 1024:0.0} GB in {FormatSpan(r.Span)} (about {r.SlopeMbPerHour:0} MB per hour). ") +
                L.T("Det kan vara en minnesläcka, vilket gör datorn långsam och kan ge hack i spel.", "It may be a memory leak, which makes the PC slow and can cause stutter in games."),
                new[]
                {
                    L.T($"Spara det du arbetar med i {p.Name} och starta om programmet.", $"Save your work in {p.Name} and restart the program."),
                    L.T("Uppdatera programmet till senaste versionen – minnesläckor rättas ofta i uppdateringar.", "Update the program to the latest version – memory leaks are often fixed in updates."),
                    L.T("Om det händer igen: sök på programmets namn och \"memory leak\" för kända lösningar.", "If it happens again: search for the program's name and \"memory leak\" for known solutions."),
                },
                now));
        }
        _leak.RetainOnly(keys);
        return alerts;
    }

    /// <summary>Gränser för skrivningar: en vanlig SSD tål omkring 150 GB om dagen i fem år.</summary>
    public const long DailyWriteLimit = 150L * 1000 * 1000 * 1000;
    private const long BusyHour = 5L * 1000 * 1000 * 1000;
    private const int MinBusyHours = 6;

    /// <summary>Program som skriver mycket när de laddar ner spel eller uppdateringar.</summary>
    private static readonly HashSet<string> WriteIgnore = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Memory Compression", "MsMpEng", "TiWorker", "TrustedInstaller",
        "steam", "EpicGamesLauncher", "EADesktop", "EABackgroundService", "Battle.net", "Agent", "GalaxyClient", "upc", "GamingServices",
    };

    private sealed record WriteHour(DateTimeOffset Start, Dictionary<string, long> Programs) { public long Ssd { get; set; } }

    private readonly List<WriteHour> _writeHours = new();
    private Dictionary<(int, long), long>? _lastWrites;
    private long? _lastSsd;

    /// <summary>
    /// Program som skriver onormalt mycket till en SSD under ett dygn. Kräver att skrivandet pågår under många timmar
    /// (en stor installation räknas inte) och att SSD-diskarna själva har tagit emot minst lika mycket.
    /// </summary>
    public IReadOnlyList<MonitorAlert> EvaluateWrites(DateTimeOffset now, IReadOnlyList<ProcessWrites> processes, long? ssdWritten)
    {
        if (ssdWritten is not { } ssd || processes.Count == 0) return [];
        var last = _lastWrites;
        var lastSsd = _lastSsd;
        _lastWrites = processes.ToDictionary(p => (p.Pid, p.Created), p => p.Bytes);
        _lastSsd = ssd;
        if (last is null || lastSsd is null) return [];

        _writeHours.RemoveAll(h => now - h.Start >= TimeSpan.FromHours(24) || h.Start > now);
        if (_writeHours.Count == 0 || now - _writeHours[^1].Start >= TimeSpan.FromHours(1)) _writeHours.Add(new WriteHour(now, new(StringComparer.OrdinalIgnoreCase)));
        var hour = _writeHours[^1];
        hour.Ssd += Math.Max(0, ssd - lastSsd.Value);
        foreach (var p in processes)
        {
            var delta = p.Bytes - last.GetValueOrDefault((p.Pid, p.Created));
            if (delta > 0 && !WriteIgnore.Contains(p.Name)) hour.Programs[p.Name] = hour.Programs.GetValueOrDefault(p.Name) + delta;
        }

        var alerts = new List<MonitorAlert>();
        var ssdTotal = _writeHours.Sum(h => h.Ssd);
        foreach (var name in hour.Programs.Keys)
        {
            var perHour = _writeHours.Select(h => h.Programs.GetValueOrDefault(name)).ToList();
            var total = perHour.Sum();
            if (total < DailyWriteLimit || perHour.Count(b => b >= BusyHour) < MinBusyHours || ssdTotal < total) continue;
            if (!_throttle.ShouldAlert("write:" + name.ToLowerInvariant(), now, TimeSpan.FromDays(7))) continue;
            var gb = total / 1e9;
            alerts.Add(new MonitorAlert("write:" + name, AlertKind.DiskWrites,
                L.T($"{name} skriver mycket till disken", $"{name} writes a lot to the disk"),
                L.T($"{name}.exe har skrivit omkring {gb:0} GB det senaste dygnet. Fortsätter det varje dag slits en SSD ut i förtid.",
                    $"{name}.exe has written about {gb:0} GB in the last 24 hours. If that continues every day, an SSD wears out early."),
                new[]
                {
                    L.T("Om du vet varför (t.ex. videoredigering, inspelning eller en stor nedladdning) och det är tillfälligt kan du bortse från detta.", "If you know why (e.g. video editing, recording or a large download) and it is temporary, you can ignore this."),
                    L.T("Annars: leta i programmets inställningar efter loggning, cache eller ständig inspelning och stäng av det.", "Otherwise: look in the program's settings for logging, cache or constant recording and turn it off."),
                    L.T("Uppdatera programmet – onormalt skrivande är ofta ett fel som rättas.", "Update the program – abnormal writing is often a bug that gets fixed."),
                }, now));
        }
        return alerts;
    }

    /// <summary>Grafikkortet arbetar i vila på grund av ett okänt program utan fönster (t.ex. kryptominering).</summary>
    public IReadOnlyList<MonitorAlert> EvaluateGpu(DateTimeOffset now, bool computerIdle, IReadOnlyList<ProcessGpu> processes, Func<int, bool> hasVisibleWindow)
    {
        var s = _settings();
        var alerts = new List<MonitorAlert>();
        if (!computerIdle)
        {
            _gpu.RetainOnly(Array.Empty<string>());
            return alerts;
        }

        var keys = new List<string>();
        foreach (var p in processes)
        {
            if (GpuAllow.Contains(p.Name)) continue;
            var key = $"{p.Name.ToLowerInvariant()}:{p.Pid}";
            keys.Add(key);
            var sustained = _gpu.Update(key, p.Percent >= s.GpuIdleThresholdPercent, now, TimeSpan.FromMinutes(s.GpuIdleDurationMinutes));
            if (!sustained) continue;
            // Ett spel eller program med fönster som står öppet räknas inte som okänt.
            if (hasVisibleWindow(p.Pid)) continue;
            if (!_throttle.ShouldAlert("gpu:" + p.Name.ToLowerInvariant(), now, ProcessCooldown)) continue;
            alerts.Add(new MonitorAlert(
                "gpu:" + p.Name, AlertKind.GpuWhenIdle,
                L.T("Okänt program använder grafikkortet", "Unknown program is using the graphics card"),
                L.T($"{p.Name}.exe har använt omkring {p.Percent:0} % av grafikkortet i mer än {s.GpuIdleDurationMinutes} minuter medan datorn varit i vila, utan att visa något fönster. ", $"{p.Name}.exe has used about {p.Percent:0} % of the graphics card for more than {s.GpuIdleDurationMinutes} minutes while the PC has been idle, without showing any window. ") +
                L.T("Det kan vara helt ofarligt, men det är också ett vanligt tecken på dold kryptominering.", "It may be completely harmless, but it is also a common sign of hidden crypto mining."),
                new[]
                {
                    L.T("Öppna Windows-säkerhet → Virus- och hotskydd → Genomsökningsalternativ.", "Open Windows Security → Virus & threat protection → Scan options."),
                    L.T("Välj \"Microsoft Defender Antivirus (offlinegenomsökning)\" och klicka på Genomsök nu. Datorn startar om och söker igenom allt.", "Choose \"Microsoft Defender Antivirus (offline scan)\" and click Scan now. The PC restarts and scans everything."),
                    L.T("Om du känner igen programmet och vet varför det arbetar kan du bortse från detta.", "If you recognize the program and know why it is working, you can ignore this."),
                },
                now));
        }
        _gpu.RetainOnly(keys);
        return alerts;
    }

    /// <summary>Höga temperaturer eller strypning på grund av värme.</summary>
    public IReadOnlyList<MonitorAlert> EvaluateTemperatures(DateTimeOffset now, SensorSnapshot sensors)
    {
        var s = _settings();
        var alerts = new List<MonitorAlert>();
        var steps = new[]
        {
            L.T("Se till att luftintag och utblås inte är blockerade (lägg inte en bärbar dator på sängen eller en filt).", "Make sure air intakes and exhausts are not blocked (do not put a laptop on a bed or a blanket)."),
            L.T("Rengör fläktar och kylflänsar från damm med tryckluft. Håll emot fläktbladen så att de inte snurrar för fort.", "Clean fans and heatsinks of dust with compressed air. Hold the fan blades so they do not spin too fast."),
            L.T("Är datorn några år gammal kan kylpastan ha torkat. Byte av kylpasta görs av en datorbutik eller någon van.", "If the PC is a few years old, the thermal paste may have dried out. Replacing it is done by a computer shop or someone experienced."),
            L.T("Kontrollera i fläktprogrammet (eller BIOS) att fläktarna inte är inställda på tyst läge.", "Check in the fan software (or BIOS) that the fans are not set to quiet mode."),
        };

        var cpuWarn = sensors.CpuWarnAboveC(s);
        if (_temp.Update("cpu", sensors.CpuTempC > cpuWarn, now, TimeSpan.FromMinutes(2))
            && _throttle.ShouldAlert("temp:cpu", now, TempCooldown))
        {
            alerts.Add(new MonitorAlert("temp:cpu", AlertKind.CpuTemperature,
                L.T("Processorn är mycket varm", "The processor is very hot"),
                L.T($"Processorn har legat över {cpuWarn:0} °C i mer än två minuter (senast {sensors.CpuTempC:0} °C). ", $"The processor has been above {cpuWarn:0} °C for more than two minutes (latest {sensors.CpuTempC:0} °C). ") +
                (sensors.CpuLimitC is { } max ? L.T($"Vid {max:0} °C sänker den farten för att skydda sig", $"At {max:0} °C it slows down to protect itself") : L.T("Då kan den sänka farten för att skydda sig", "Then it may slow down to protect itself")) +
                L.T(", vilket ger sämre prestanda i spel. Vanliga orsaker är damm eller torkad kylpasta.", ", which gives lower performance in games. Common causes are dust or dried-out thermal paste."),
                steps, now));
        }

        var gpuHot = sensors.GpuTempC >= s.GpuTempWarningC;
        var gpuThrottle = sensors.GpuThermalThrottling == true;
        if (_temp.Update("gpu", gpuHot || gpuThrottle, now, TimeSpan.FromMinutes(2))
            && _throttle.ShouldAlert("temp:gpu", now, TempCooldown))
        {
            var why = gpuThrottle
                ? L.T("Grafikkortet rapporterar att det sänker farten på grund av värme", "The graphics card reports that it is slowing down because of heat")
                : L.T($"Grafikkortet har legat på {s.GpuTempWarningC} °C eller mer", $"The graphics card has been at {s.GpuTempWarningC} °C or more");
            alerts.Add(new MonitorAlert("temp:gpu", AlertKind.GpuTemperature,
                L.T("Grafikkortet är mycket varmt", "The graphics card is very hot"),
                L.T($"{why} i mer än två minuter (senast {(sensors.GpuTempC is { } t ? $"{t:0} °C" : "okänd temperatur")}). ", $"{why} for more than two minutes (latest {(sensors.GpuTempC is { } t2 ? $"{t2:0} °C" : "unknown temperature")}). ") +
                L.T("Det ger lägre bildfrekvens. Vanliga orsaker är damm, dåligt luftflöde i lådan eller torkad kylpasta.", "That gives a lower frame rate. Common causes are dust, poor airflow in the case or dried-out thermal paste."),
                steps, now));
        }
        return alerts;
    }

    /// <summary>Så länge får Defender på sig att ta hand om ett nytt fynd innan NightSight larmar.</summary>
    public static readonly TimeSpan DefenderGrace = TimeSpan.FromMinutes(3);

    /// <summary>Nya allvarliga händelser i händelseloggen sedan förra kontrollen.</summary>
    public IReadOnlyList<MonitorAlert> EvaluateEvents(DateTimeOffset now, IReadOnlyDictionary<EventQueries.EventKind, IReadOnlyList<EventEntry>> newEvents)
    {
        var alerts = new List<MonitorAlert>();
        if (!_settings().EventLogAlerts) return alerts;
        foreach (var (kind, events) in newEvents)
        {
            if (events.Count == 0) continue;
            if (kind == EventQueries.Defender)
            {
                // Bara hot som inte är hanterade. De allra senaste väntar till nästa kontroll, så att Defender hinner ta hand om dem.
                var found = EventQueries.UnhandledDefenderThreats(events).Where(e => e.Time <= now.LocalDateTime - DefenderGrace).ToList();
                if (found.Count == 0) continue;
                var name = found.Select(DefenderThreatsCheck.ThreatName).FirstOrDefault(n => n is not null);
                alerts.Add(new MonitorAlert("event:defender", AlertKind.Security,
                    kind.Name,
                    (name is null ? "" : name + ". ") +
                    L.T("Hotet är inte hanterat än. Öppna Windows-säkerhet → Skydd mot virus och hot → Skyddshistorik och välj vad som ska göras.",
                        "The threat has not been handled yet. Open Windows Security → Virus & threat protection → Protection history and choose what to do."),
                    Array.Empty<string>(), now));
                continue;
            }
            var latest = events.Max(e => e.Time);
            alerts.Add(new MonitorAlert("event:" + kind.Key, AlertKind.EventLog,
                kind.Name,
                L.T($"{kind.Name}: {events.Count} {(events.Count == 1 ? "ny händelse" : "nya händelser")}, senast {latest.ToLocalTime():yyyy-MM-dd HH:mm}. ", $"{kind.Name}: {events.Count} {(events.Count == 1 ? "new event" : "new events")}, latest {latest.ToLocalTime():yyyy-MM-dd HH:mm}. ") +
                L.T("Öppna NightSight och kör analysen för förklaring och vad du kan göra.", "Open NightSight and run the analysis for an explanation and what you can do."),
                Array.Empty<string>(), now));
        }
        return alerts;
    }

    private static string FormatSpan(TimeSpan t) =>
        t.TotalHours >= 1 ? L.T($"{t.TotalHours:0.#} timmar", $"{t.TotalHours:0.#} hours") : L.T($"{t.TotalMinutes:0} minuter", $"{t.TotalMinutes:0} minutes");
}
