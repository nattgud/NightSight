using NightSight.Core.Models;
using NightSight.Core.Platform;

namespace NightSight.Core.Checks;

/// <summary>Händelsetyper i System-loggen som NightSight sammanfattar (endast läsning).</summary>
public static class EventQueries
{
    /// <param name="Log">Vilken logg som läses.</param>
    /// <param name="OnlyProblems">Läs bara kritiska fel, fel och varningar.</param>
    public sealed record EventKind(string Key, string Name, (string Provider, int[] Ids)[] Sources, string Log = "System", bool OnlyProblems = true);

    public static readonly EventKind Whea = new("whea", L.T("Hårdvarufel (WHEA)", "Hardware errors (WHEA)"), new[] { ("Microsoft-Windows-WHEA-Logger", new[] { 1, 18, 19, 20, 46, 47 }) });
    public static readonly EventKind DisplayReset = new("display-reset", L.T("Grafikdrivrutinen återställdes", "The graphics driver was reset"), new[] { ("Display", new[] { 4101 }) });
    public static readonly EventKind BugCheck = new("bugcheck", L.T("Blåskärm", "Blue screen"), new[] { ("Microsoft-Windows-WER-SystemErrorReporting", new[] { 1001 }), ("BugCheck", new[] { 1001 }) });
    public static readonly EventKind DiskErrors = new("disk", L.T("Diskfel", "Disk errors"), new[]
    {
        ("disk", new[] { 7, 11, 51, 153 }),
        ("Ntfs", new[] { 55, 98, 137 }),
        ("Microsoft-Windows-Ntfs", new[] { 55, 98, 137 }),
        ("stornvme", new[] { 11, 129 }),
        ("storahci", new[] { 129 }),
    });

    /// <summary>
    /// Microsoft Defender: 1116/1006 hot hittat, 1117/1007 åtgärd vidtagen, 1118/1119/1008 åtgärden misslyckades,
    /// 1015 misstänkt beteende, 1009 återställt från karantän, 1011 borttaget från karantän. Åtgärd vidtagen loggas som information, därför läses alla nivåer.
    /// </summary>
    public static readonly EventKind Defender = new("defender", L.T("Microsoft Defender hittade ett hot", "Microsoft Defender found a threat"),
        new[] { ("Microsoft-Windows-Windows Defender", new[] { 1006, 1007, 1008, 1009, 1011, 1015, 1116, 1117, 1118, 1119 }) },
        "Microsoft-Windows-Windows Defender/Operational", OnlyProblems: false);

    public static readonly EventKind[] All = { Whea, DisplayReset, BugCheck, DiskErrors, Defender };

    public static bool IsDefenderDetection(EventEntry e) => e.Id is 1006 or 1015 or 1116 or 1008 or 1118 or 1119;

    private static bool IsDefenderHandled(EventEntry e) => e.Id is 1007 or 1009 or 1011 or 1117;

    /// <summary>
    /// Fynd som ingen har tagit hand om. Ett fynd är hanterat när Defender senare har åtgärdat samma hot i samma fil,
    /// eller när användaren har återställt eller tagit bort det från karantänen. Hittas hotet igen efteråt räknas det på nytt.
    /// Går det inte att avgöra räknas fyndet som ohanterat.
    /// </summary>
    public static IReadOnlyList<EventEntry> UnhandledDefenderThreats(IReadOnlyList<EventEntry> events)
    {
        var handled = events.Where(IsDefenderHandled).ToList();
        return events.Where(e => IsDefenderDetection(e) && !handled.Any(h => h.Time >= e.Time && SameThreat(e, h))).ToList();
    }

    private static bool SameThreat(EventEntry found, EventEntry handled)
    {
        if (DefenderThreatsCheck.ThreatName(found) is not { } name || DefenderThreatsCheck.ThreatName(handled) != name) return false;
        // Händelsen om återställning (1009) saknar ofta sökväg; då räcker det att hotet är detsamma.
        return DefenderThreatsCheck.ThreatPath(found) is not { } path || DefenderThreatsCheck.ThreatPath(handled) is null || handled.Message!.Contains(path, StringComparison.OrdinalIgnoreCase);
    }

    public static string XPath(EventKind kind, TimeSpan window)
    {
        var ms = (long)window.TotalMilliseconds;
        var providers = string.Join(" or ", kind.Sources.Select(s =>
            $"(Provider[@Name='{s.Provider}'] and ({string.Join(" or ", s.Ids.Select(i => $"EventID={i}"))}))"));
        // Bara kritiska fel, fel och varningar. Windows loggar t.ex. NTFS-händelse 98 även som ren
        // information ("volymen är felfri"), och sådant får aldrig räknas som ett fel.
        var level = kind.OnlyProblems ? " and (Level=1 or Level=2 or Level=3)" : "";
        return $"*[System[({providers}){level} and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
    }

    public static IReadOnlyList<EventEntry> Read(IEventLogReader reader, EventKind kind, TimeSpan window) =>
        reader.Read(kind.Log, XPath(kind, window), 1000);

    public static string Describe(IReadOnlyList<EventEntry> events)
    {
        if (events.Count == 0) return L.T("Inga händelser", "No events");
        var latest = events.Max(e => e.Time);
        var dates = events.Select(e => e.Time.Date).Distinct().OrderByDescending(d => d).Take(5).Select(d => d.ToString("yyyy-MM-dd"));
        return L.T($"{events.Count} gånger, senast {latest:yyyy-MM-dd HH:mm}\nDatum: {string.Join(", ", dates)}", $"{events.Count} times, latest {latest:yyyy-MM-dd HH:mm}\nDates: {string.Join(", ", dates)}");
    }
}

public abstract class EventLogCheckBase : CheckBase
{
    protected readonly SystemContext Ctx;
    protected static readonly TimeSpan Window = TimeSpan.FromDays(30);

    protected EventLogCheckBase(SystemContext ctx) => Ctx = ctx;

    public override string Category => Categories.EventLog;

    protected abstract EventQueries.EventKind Kind { get; }

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        IReadOnlyList<EventEntry> events;
        try
        {
            events = EventQueries.Read(Ctx.EventLog, Kind, Window);
        }
        catch
        {
            return Task.FromResult(Unknown(L.T("Händelseloggen kunde inte läsas.", "The event log could not be read.")));
        }
        return Task.FromResult(Evaluate(events));
    }

    protected abstract CheckResult Evaluate(IReadOnlyList<EventEntry> events);
}

public sealed class WheaCheck : EventLogCheckBase
{
    public WheaCheck(SystemContext ctx) : base(ctx) { }
    public override string Id => "events-whea";
    public override string Title => L.T("Hårdvarufel (WHEA)", "Hardware errors (WHEA)");
    protected override EventQueries.EventKind Kind => EventQueries.Whea;

    private static string Explanation =>
        L.T("WHEA-fel rapporteras av processorn, minnet eller moderkortet när något går fel i hårdvaran. Den vanligaste orsaken är ", "WHEA errors are reported by the processor, memory or motherboard when something goes wrong in the hardware. The most common cause is ") +
        L.T("överklockning eller XMP/EXPO-inställningar som inte är helt stabila, men det kan också vara värme eller en trasig komponent.", "overclocking or XMP/EXPO settings that are not fully stable, but it can also be heat or a broken component.");

    protected override CheckResult Evaluate(IReadOnlyList<EventEntry> events)
    {
        var fatal = events.Where(e => e.Id is 1 or 18 or 20 or 46).ToList();
        var corrected = events.Where(e => e.Id is 19 or 47).ToList();
        var measured = EventQueries.Describe(events);
        var steps = new[]
        {
            L.T("Om du har överklockat processorn, grafikkortet eller minnet: återställ till standard och se om felen försvinner.", "If you have overclocked the processor, graphics card or memory: reset to default and see whether the errors go away."),
            L.T("Om felen började efter att XMP/EXPO slogs på: prova nästa lägre minneshastighet i BIOS, eller uppdatera BIOS.", "If the errors started after XMP/EXPO was turned on: try the next lower memory speed in the BIOS, or update the BIOS."),
            L.T("Kontrollera temperaturerna: klicka på \"Temperaturer i NightSight\" nedan (eller Övervakning i menyn till vänster). Över cirka 90 °C under spel är för varmt.", "Check the temperatures: click \"Temperatures in NightSight\" below (or Monitoring in the menu on the left). Above about 90 °C while gaming is too hot."),
            L.T("Uppdatera BIOS och chipsetdrivrutinen: klicka på \"Moderkort och BIOS\" nedan för att se moderkortets modell och BIOS-version. Sök sedan på modellnamnet + \"support\" på tillverkarens webbplats och ladda ner den senaste BIOS-versionen och chipsetdrivrutinen.", "Update the BIOS and chipset driver: click \"Motherboard and BIOS\" below to see the motherboard model and BIOS version. Then search for the model name + \"support\" on the maker's website and download the latest BIOS and chipset driver."),
            L.T("Om felen fortsätter: testa minnet med \"Windows Minnesdiagnostik\" (knappen nedan). Datorn startar om och testar minnet i 15–30 minuter.", "If the errors continue: test the memory with \"Windows Memory Diagnostic\" (button below). The PC restarts and tests the memory for 15–30 minutes."),
        };
        if (fatal.Count > 0)
        {
            return Result(CheckStatus.Problem, Severity.High, L.T($"{fatal.Count} allvarliga hårdvarufel senaste 30 dagarna.", $"{fatal.Count} serious hardware errors in the last 30 days."), Explanation, measured, L.T("Inga", "None"), steps);
        }
        if (corrected.Count >= 3)
        {
            return Result(CheckStatus.ImprovementPossible, Severity.Medium, L.T($"{corrected.Count} korrigerade hårdvarufel senaste 30 dagarna.", $"{corrected.Count} corrected hardware errors in the last 30 days."),
                Explanation + L.T(" Korrigerade fel har inte kraschat datorn, men är ett tidigt tecken på instabilitet.", " Corrected errors have not crashed the PC, but are an early sign of instability."), measured, L.T("Inga", "None"), steps);
        }
        return Ok(events.Count == 0 ? L.T("Inga hårdvarufel senaste 30 dagarna.", "No hardware errors in the last 30 days.") : L.T($"Enstaka korrigerade fel ({events.Count}), inget att oroa sig för.", $"A few corrected errors ({events.Count}), nothing to worry about."), Explanation, measured);
    }
}

public sealed class DisplayResetCheck : EventLogCheckBase
{
    public DisplayResetCheck(SystemContext ctx) : base(ctx) { }
    public override string Id => "events-display-reset";
    public override string Title => L.T("Grafikdrivrutinen har återställts", "The graphics driver has been reset");
    protected override EventQueries.EventKind Kind => EventQueries.DisplayReset;

    private static string Explanation =>
        L.T("Händelse 4101 betyder att grafikdrivrutinen slutade svara och startades om. Du märker det som att skärmen blinkar svart ", "Event 4101 means the graphics driver stopped responding and was restarted. You notice it as the screen flashing black ") +
        L.T("eller att spelet kraschar. Orsaken är ofta en instabil överklockning, för hög temperatur, en gammal drivrutin eller ett nätaggregat som inte räcker till.", "or the game crashing. The cause is often an unstable overclock, too high a temperature, an old driver or a power supply that is not strong enough.");

    protected override CheckResult Evaluate(IReadOnlyList<EventEntry> events)
    {
        var measured = EventQueries.Describe(events);
        if (events.Count == 0) return Ok(L.T("Inga återställningar senaste 30 dagarna.", "No resets in the last 30 days."), Explanation, measured);
        var steps = new[]
        {
            L.T("Uppdatera grafikdrivrutinen: klicka på \"Fyndet Grafikdrivrutin\" nedan – där står hur och var du laddar ner den.", "Update the graphics driver: click \"The Graphics driver finding\" below – it explains how and where to download it."),
            L.T("Ta bort eventuell överklockning av grafikkortet (t.ex. i MSI Afterburner).", "Remove any overclock of the graphics card (e.g. in MSI Afterburner)."),
            L.T("Kontrollera grafikkortets temperatur: klicka på \"Temperaturer i NightSight\" nedan. Över cirka 85 °C under spel är för varmt.", "Check the graphics card temperature: click \"Temperatures in NightSight\" below. Above about 85 °C while gaming is too hot."),
            L.T("Se till att grafikkortets strömkablar sitter i ordentligt och att nätaggregatet är tillräckligt starkt.", "Make sure the graphics card's power cables are properly connected and that the power supply is strong enough."),
        };
        return events.Count >= 3
            ? Result(CheckStatus.Problem, Severity.High, L.T($"Grafikdrivrutinen har återställts {events.Count} gånger.", $"The graphics driver has been reset {events.Count} times."), Explanation, measured, L.T("Inga", "None"), steps)
            : Result(CheckStatus.ImprovementPossible, Severity.Low, L.T($"Grafikdrivrutinen har återställts {events.Count} gång(er).", $"The graphics driver has been reset {events.Count} time(s)."), Explanation, measured, L.T("Inga", "None"), steps);
    }
}

public sealed class BugCheckCheck : EventLogCheckBase
{
    public BugCheckCheck(SystemContext ctx) : base(ctx) { }
    public override string Id => "events-bugcheck";
    public override string Title => L.T("Blåskärmar", "Blue screens");
    protected override EventQueries.EventKind Kind => EventQueries.BugCheck;

    private static string Explanation =>
        L.T("En blåskärm (BSOD) betyder att Windows stoppades för att skydda sig mot ett allvarligt fel. Enstaka kan bero på en ", "A blue screen (BSOD) means Windows was stopped to protect itself from a serious error. A single one can be caused by a ") +
        L.T("drivrutin, men upprepade blåskärmar tyder på instabil hårdvara, överklockning eller trasigt minne.", "driver, but repeated blue screens point to unstable hardware, overclocking or faulty memory.");

    protected override CheckResult Evaluate(IReadOnlyList<EventEntry> events)
    {
        var measured = EventQueries.Describe(events);
        if (events.Count == 0) return Ok(L.T("Inga blåskärmar senaste 30 dagarna.", "No blue screens in the last 30 days."), Explanation, measured);
        var steps = new[]
        {
            L.T("Uppdatera grafik- och chipsetdrivrutiner.", "Update graphics and chipset drivers."),
            L.T("Ta bort eventuell överklockning. Om XMP/EXPO är på, prova att stänga av det tillfälligt för att se om blåskärmarna slutar.", "Remove any overclocking. If XMP/EXPO is on, try turning it off temporarily to see whether the blue screens stop."),
            L.T("Testa minnet med \"Windows Minnesdiagnostik\" (knappen nedan). Datorn startar om och testar minnet i 15–30 minuter.", "Test the memory with \"Windows Memory Diagnostic\" (button below). The PC restarts and tests the memory for 15–30 minutes."),
            L.T("Kontrollera temperaturerna: klicka på \"Temperaturer i NightSight\" nedan (eller Övervakning i menyn till vänster). Över cirka 90 °C under spel är för varmt.", "Check the temperatures: click \"Temperatures in NightSight\" below (or Monitoring in the menu on the left). Above about 90 °C while gaming is too hot."),
        };
        return Result(CheckStatus.Problem, events.Count >= 3 ? Severity.High : Severity.Medium,
            L.T($"{events.Count} blåskärm(ar) senaste 30 dagarna.", $"{events.Count} blue screen(s) in the last 30 days."), Explanation, measured, L.T("Inga", "None"), steps);
    }
}

public sealed class DiskErrorCheck : EventLogCheckBase
{
    public DiskErrorCheck(SystemContext ctx) : base(ctx) { }
    public override string Id => "events-disk";
    public override string Title => L.T("Diskfel i händelseloggen", "Disk errors in the event log");
    protected override EventQueries.EventKind Kind => EventQueries.DiskErrors;

    private static string Explanation =>
        L.T("Windows loggar när en disk inte svarar, när läsningar misslyckas eller när filsystemet är skadat. Det kan bero på en ", "Windows logs when a disk does not respond, when reads fail or when the file system is damaged. It can be caused by a ") +
        L.T("disk som håller på att gå sönder, en dålig kabel eller en kontakt som glappar.", "disk that is failing, a bad cable or a loose connector.");

    protected override CheckResult Evaluate(IReadOnlyList<EventEntry> events)
    {
        var measured = EventQueries.Describe(events);
        if (events.Count == 0) return Ok(L.T("Inga diskfel senaste 30 dagarna.", "No disk errors in the last 30 days."), Explanation, measured);
        var serious = events.Where(e => (e.Provider.Equals("disk", StringComparison.OrdinalIgnoreCase) && e.Id == 7)
                                        || (e.Provider.Contains("Ntfs", StringComparison.OrdinalIgnoreCase) && e.Id == 55)).ToList();

        // Vad som loggades, i klartext.
        var kinds = events.GroupBy(e => Meaning(e)).OrderByDescending(g => g.Count())
            .Select(g => $"{g.Count()} × {g.Key}").ToList();
        var disks = WhichDisks(events);
        measured += "\n\n" + L.T("Vad som loggades:", "What was logged:") + "\n" + string.Join("\n", kinds);
        if (disks.Count > 0) measured += "\n\n" + L.T("Gäller: ", "Affects: ") + string.Join(", ", disks);

        var onlyRetries = events.All(e => e.Provider.Equals("storahci", StringComparison.OrdinalIgnoreCase)
                                          || (e.Provider.Equals("disk", StringComparison.OrdinalIgnoreCase) && e.Id == 153));
        var steps = new List<string>();
        steps.Add(disks.Count > 0
            ? L.T($"Felen gäller: {string.Join(", ", disks)}. Numret är samma som \"Disk N\" i Diskhantering (knappen nedan).",
                  $"The errors affect: {string.Join(", ", disks)}. The number is the same as \"Disk N\" in Disk Management (button below).")
            : L.T("Windows anger inte vilken disk det gäller. Klicka på \"Diskhantering\" nedan för att se vilka diskar datorn har.",
                  "Windows does not say which disk it is. Click \"Disk Management\" below to see which disks the PC has."));
        steps.Add(L.T("Säkerhetskopiera viktiga filer (bilder, dokument, sparfiler) till en annan disk eller en molntjänst, t.ex. OneDrive.",
                      "Back up important files (pictures, documents, save files) to another disk or a cloud service, e.g. OneDrive."));
        steps.Add(L.T("Kontrollera diskens egen hälsostatus: klicka på knappen \"Fyndet Diskarnas hälsa\" nedan. Står det \"Varning\" eller \"Skadad\" där ska disken bytas snarast.",
                      "Check the disk's own health status: click the \"The Disk health finding\" button below. If it says \"Warning\" or \"Damaged\" there, replace the disk as soon as possible."));
        steps.Add(L.T("Kör Windows diskkontroll: klicka på \"Den här datorn\" nedan → högerklicka på disken (t.ex. C:) → Egenskaper → fliken Verktyg → Kontrollera → Genomsök enhet.",
                      "Run Windows' disk check: click \"This PC\" below → right-click the drive (e.g. C:) → Properties → Tools tab → Check → Scan drive."));
        if (onlyRetries)
        {
            steps.Add(L.T("Felen är av typen \"försökte igen\", som ofta beror på en glappande kabel eller en USB-disk. Är det en extern disk: prova en annan USB-port och kabel. Är det en intern SATA-disk: byt SATA-kabeln.",
                          "The errors are of the \"retried\" type, which is often caused by a loose cable or a USB drive. If it is an external drive: try another USB port and cable. If it is an internal SATA disk: replace the SATA cable."));
        }
        else
        {
            steps.Add(L.T("Är det en intern SATA-disk (2,5\" eller 3,5\"): stäng av datorn och byt SATA-kabeln och porten på moderkortet. Är det en extern disk: prova en annan USB-port och kabel.",
                          "If it is an internal SATA disk (2.5\" or 3.5\"): shut down the PC and replace the SATA cable and the port on the motherboard. If it is an external drive: try another USB port and cable."));
        }
        steps.Add(L.T("Vill du se varje händelse: klicka på \"Loggboken\" nedan → Windows-loggar → System, och leta efter källan \"disk\", \"Ntfs\" eller \"storahci\".",
                      "To see each event: click \"Event Viewer\" below → Windows Logs → System, and look for the source \"disk\", \"Ntfs\" or \"storahci\"."));

        if (serious.Count > 0)
        {
            return Result(CheckStatus.Problem, Severity.High, L.T($"{serious.Count} allvarliga diskfel (trasiga block eller skadat filsystem).", $"{serious.Count} serious disk errors (bad blocks or damaged file system)."), Explanation, measured, L.T("Inga", "None"), steps);
        }
        if (events.Count >= 5)
        {
            return Result(CheckStatus.ImprovementPossible, Severity.Medium, L.T($"{events.Count} diskvarningar senaste 30 dagarna.", $"{events.Count} disk warnings in the last 30 days."), Explanation, measured, L.T("Inga", "None"), steps);
        }
        return Ok(L.T($"Enstaka diskvarningar ({events.Count}), inget att oroa sig för just nu.", $"A few disk warnings ({events.Count}), nothing to worry about right now."), Explanation, measured);
    }

    /// <summary>Vad en diskhändelse betyder, på vanlig svenska/engelska.</summary>
    public static string Meaning(EventEntry e) => (e.Provider.ToLowerInvariant(), e.Id) switch
    {
        ("disk", 7) => L.T("trasigt block på disken (händelse 7)", "bad block on the disk (event 7)"),
        ("disk", 11) => L.T("styrkretsfel – ofta kabel eller kontakt (händelse 11)", "controller error – often cable or connector (event 11)"),
        ("disk", 51) => L.T("fel vid läsning/skrivning av växlingsfil (händelse 51)", "error while reading/writing paging data (event 51)"),
        ("disk", 153) => L.T("disken svarade inte direkt, Windows försökte igen (händelse 153)", "the disk did not respond at once, Windows retried (event 153)"),
        ("storahci", 129) => L.T("diskkontrollern återställdes efter att disken slutat svara (händelse 129)", "the disk controller was reset after the disk stopped responding (event 129)"),
        ("ntfs", 55) or ("microsoft-windows-ntfs", 55) => L.T("filsystemet är skadat (händelse 55)", "the file system is damaged (event 55)"),
        ("ntfs", 98) or ("microsoft-windows-ntfs", 98) => L.T("filsystemet har fel och behöver kontrolleras (händelse 98)", "the file system has errors and needs to be checked (event 98)"),
        (_, var id) when e.Provider.Contains("ntfs", StringComparison.OrdinalIgnoreCase) => L.T($"filsystemsvarning (händelse {id})", $"file system warning (event {id})"),
        (_, var id) => L.T($"diskhändelse {id} från {e.Provider}", $"disk event {id} from {e.Provider}"),
    };

    private static readonly System.Text.RegularExpressions.Regex HarddiskRx = new(@"Harddisk(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex VolumeRx = new(@"\b([A-Z]):(?=[\s.\\]|$)", System.Text.RegularExpressions.RegexOptions.None);

    /// <summary>Vilka diskar händelserna gäller, med modellnamn när det går att läsa.</summary>
    private List<string> WhichDisks(IReadOnlyList<EventEntry> events)
    {
        var result = new List<string>();
        var indexes = events.Select(e => e.Message is null ? null : HarddiskRx.Match(e.Message))
            .Where(m => m is { Success: true }).Select(m => int.Parse(m!.Groups[1].Value)).Distinct().OrderBy(i => i).ToList();
        Dictionary<long, string> models = new();
        try
        {
            foreach (var d in Ctx.Wmi.Query("SELECT Index, Model FROM Win32_DiskDrive"))
            {
                if (d.Long("Index") is { } i) models[i] = d.Str("Model")?.Trim() ?? "";
            }
        }
        catch
        {
            // Modellnamnet är bara en bonus.
        }
        foreach (var i in indexes)
        {
            var count = events.Count(e => e.Message is not null && HarddiskRx.Match(e.Message) is { Success: true } m && int.Parse(m.Groups[1].Value) == i);
            var name = models.TryGetValue(i, out var model) && model.Length > 0 ? $"Disk {i} ({model})" : $"Disk {i}";
            result.Add(L.T($"{name} – {count} st", $"{name} – {count}"));
        }
        var volumes = events.Where(e => e.Provider.Contains("ntfs", StringComparison.OrdinalIgnoreCase) && e.Message is not null)
            .Select(e => VolumeRx.Match(e.Message!)).Where(m => m.Success).Select(m => m.Groups[1].Value + ":").Distinct().ToList();
        if (volumes.Count > 0) result.Add(L.T("enhet ", "drive ") + string.Join(", ", volumes));
        return result;
    }
}


/// <summary>Har Microsoft Defender hittat något de senaste 30 dagarna? (endast läsning av Defenders logg)</summary>
public sealed class DefenderThreatsCheck : EventLogCheckBase
{
    public DefenderThreatsCheck(SystemContext ctx) : base(ctx) { }
    public override string Id => "defender-threats";
    public override string Title => L.T("Hot som Microsoft Defender hittat", "Threats found by Microsoft Defender");
    protected override EventQueries.EventKind Kind => EventQueries.Defender;

    private static string Explanation =>
        L.T("Microsoft Defender är antivirusprogrammet som följer med Windows. När det hittar något skadligt loggar det namnet på hotet, var filen låg och vad som gjordes. ",
            "Microsoft Defender is the antivirus that comes with Windows. When it finds something harmful it logs the name of the threat, where the file was and what was done. ") +
        L.T("NightSight läser bara loggen – det är Defender själv som skyddar datorn.", "NightSight only reads the log – Defender itself protects the PC.");

    private static readonly System.Text.RegularExpressions.Regex NameRx = new(@"[?&]name=([^&\s%]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex PathRx = new(@"file:_?([A-Za-z]:\\[^%\r\n;]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static string? ThreatName(EventEntry e) => e.Message is null ? null : NameRx.Match(e.Message) is { Success: true } m ? Uri.UnescapeDataString(m.Groups[1].Value) : null;
    public static string? ThreatPath(EventEntry e) => e.Message is null ? null : PathRx.Match(e.Message) is { Success: true } m ? m.Groups[1].Value.Trim() : null;

    protected override CheckResult Evaluate(IReadOnlyList<EventEntry> events)
    {
        var detections = events.Where(EventQueries.IsDefenderDetection).ToList();
        if (detections.Count == 0)
        {
            return Ok(L.T("Defender har inte hittat några hot senaste 30 dagarna.", "Defender has not found any threats in the last 30 days."), Explanation,
                L.T("Inga hot", "No threats"));
        }
        var unhandled = EventQueries.UnhandledDefenderThreats(events);
        var listed = unhandled.Count > 0 ? unhandled : detections;
        var threats = listed.Select(e => (Name: ThreatName(e), Path: ThreatPath(e)))
            .Where(t => t.Name is not null).GroupBy(t => t.Name!).Take(5)
            .Select(g => g.Key + (g.Select(x => x.Path).FirstOrDefault(p => p is not null) is { } path ? $"\n   {path}" : "")).ToList();
        var measured = EventQueries.Describe(listed);
        if (threats.Count > 0) measured += "\n\n" + L.T("Hot:", "Threats:") + "\n" + string.Join("\n", threats);

        if (unhandled.Count == 0)
        {
            return Ok(L.T("Alla hot som Defender hittat senaste 30 dagarna är hanterade.", "All threats Defender has found in the last 30 days have been handled."), Explanation, measured);
        }

        var steps = new List<string>
        {
            L.T("Klicka på \"Skydd mot virus och hot\" nedan → \"Skyddshistorik\". Där ser du varje hot, var filen låg och om den sattes i karantän eller togs bort.",
                "Click \"Virus & threat protection\" below → \"Protection history\". There you see each threat, where the file was and whether it was quarantined or removed."),
            L.T("Står det \"Karantän\" eller \"Borttaget\" är hotet redan hanterat och du behöver inte göra något mer.",
                "If it says \"Quarantined\" or \"Removed\" the threat has already been handled and you do not need to do anything else."),
            L.T("Står det \"Åtgärd krävs\": klicka på hotet och välj \"Ta bort\". Kör sedan en \"Fullständig genomsökning\" under Genomsökningsalternativ.",
                "If it says \"Action needed\": click the threat and choose \"Remove\". Then run a \"Full scan\" under Scan options."),
            L.T("Känner du igen filen (t.ex. ett modd- eller fuskverktyg du laddat ner själv) och litar på källan, kan du låta den vara i karantän – det är det säkra valet.",
                "If you recognise the file (e.g. a mod or cheat tool you downloaded yourself) and trust the source, you can leave it in quarantine – that is the safe choice."),
        };

        // Samma hot loggas ofta flera gånger (hittat + misslyckad åtgärd), så hoten räknas, inte händelserna.
        var count = unhandled.Select(e => (ThreatName(e), ThreatPath(e))).Distinct().Count();
        return Result(CheckStatus.Problem, Severity.High,
            L.T($"Defender har hittat {count} hot som inte är {(count == 1 ? "hanterat" : "hanterade")}.", $"Defender has found {count} {(count == 1 ? "threat that has" : "threats that have")} not been handled."),
            Explanation, measured, L.T("Alla hot hanterade", "All threats handled"), steps);
    }
}
