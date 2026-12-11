using NightSight.Core.Models;
using NightSight.Core.Platform;

namespace NightSight.Core.Checks;

public enum Impact { Unknown, Low, Medium, High }

public sealed record KnownProgram(string Name, string Kind, Impact Impact, params string[] Patterns);

/// <summary>Kända program som påverkar spel. Matchas mot processnamn och autostartkommandon.</summary>
public static class KnownPrograms
{
    public const string Launcher = "launcher";
    public const string Rgb = "rgb";
    public const string Overlay = "overlay";
    public const string Other = "other";

    public static readonly KnownProgram[] All =
    {
        new("Steam", Launcher, Impact.High, "steam.exe", "steam"),
        new("Epic Games Launcher", Launcher, Impact.High, "EpicGamesLauncher"),
        new("EA app", Launcher, Impact.High, "EADesktop", "EABackgroundService", "Origin.exe"),
        new("Ubisoft Connect", Launcher, Impact.High, "UbisoftConnect", "upc.exe"),
        new("Battle.net", Launcher, Impact.High, "Battle.net"),
        new("GOG Galaxy", Launcher, Impact.Medium, "GalaxyClient"),
        new("Riot Client", Launcher, Impact.Medium, "RiotClientServices", "RiotClient"),
        new("Rockstar Games Launcher", Launcher, Impact.Medium, "LauncherPatcher", "Rockstar Games Launcher"),
        new(L.T("Xbox-appen", "Xbox app"), Launcher, Impact.Low, "XboxPcApp"),

        new("Corsair iCUE", Rgb, Impact.High, "iCUE", "Corsair.Service"),
        new("ASUS Armoury Crate", Rgb, Impact.High, "ArmouryCrate", "ArmouryCrateControlInterface", "LightingService", "AuraSync"),
        new("SignalRGB", Rgb, Impact.High, "SignalRgb"),
        new("OpenRGB", Rgb, Impact.Low, "OpenRGB"),
        new("Razer Synapse", Rgb, Impact.High, "RazerAppEngine", "Razer Synapse", "RzSynapse", "Razer Central"),
        new("Logitech G HUB", Rgb, Impact.Medium, "lghub", "lghub_agent", "lghub_updater"),
        new("MSI Center / Mystic Light", Rgb, Impact.High, "MSI.CentralServer", "MSI Center", "MysticLight", "LEDKeeper"),
        new("NZXT CAM", Rgb, Impact.High, "NZXT CAM"),
        new("SteelSeries GG", Rgb, Impact.Medium, "SteelSeriesGG", "SteelSeriesEngine"),
        new("Gigabyte RGB Fusion", Rgb, Impact.Medium, "RGBFusion", "GCC"),
        new("Roccat Swarm", Rgb, Impact.Medium, "ROCCAT_Swarm"),
        new("HyperX NGENUITY", Rgb, Impact.Medium, "NGenuity"),
        new("Lian Li L-Connect", Rgb, Impact.Medium, "L-Connect"),
        new("Thermaltake TT RGB Plus", Rgb, Impact.Medium, "TT RGB Plus"),

        new("Discord", Overlay, Impact.Medium, "Discord"),
        new(L.T("NVIDIA-överlägg", "NVIDIA overlay"), Overlay, Impact.Low, "NVIDIA Overlay", "NVIDIA Share"),
        new(L.T("AMD-överlägg", "AMD overlay"), Overlay, Impact.Low, "AMDRSServ", "RadeonSoftware", "amdow"),
        new("MSI Afterburner / RivaTuner", Overlay, Impact.Low, "RTSS", "MSIAfterburner"),
        new("Medal.tv", Overlay, Impact.Medium, "Medal"),
        new("Overwolf", Overlay, Impact.Medium, "Overwolf"),

        new("Microsoft Teams", Other, Impact.High, "ms-teams", "Teams.exe"),
        new("Adobe Creative Cloud", Other, Impact.High, "Creative Cloud", "CCXProcess", "AdobeIPCBroker"),
        new("OneDrive", Other, Impact.Medium, "OneDrive"),
        new("Spotify", Other, Impact.Medium, "Spotify"),
        new("Dropbox", Other, Impact.Medium, "Dropbox"),
        new("Google Drive", Other, Impact.Medium, "GoogleDriveFS"),
        new("Wallpaper Engine", Other, Impact.Medium, "wallpaper32", "wallpaper64", "wallpaperservice32"),
    };

    public static KnownProgram? Match(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var file = Path.GetFileNameWithoutExtension(text.Trim('"').Split('"', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? text);
        foreach (var p in All)
        {
            foreach (var pattern in p.Patterns)
            {
                var pat = pattern.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? pattern[..^4] : pattern;
                if (file.Equals(pat, StringComparison.OrdinalIgnoreCase)) return p;
                if (pat.Length >= 5 && text.Contains(pat, StringComparison.OrdinalIgnoreCase)) return p;
            }
        }
        return null;
    }
}

public sealed record StartupEntry(string Name, string Command, string Location, bool Enabled)
{
    public KnownProgram? Known => KnownPrograms.Match(Command) ?? KnownPrograms.Match(Name);
    public Impact Impact => Known?.Impact ?? Impact.Unknown;
}

public static class StartupReader
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public static IReadOnlyList<StartupEntry> Read(SystemContext ctx)
    {
        var list = new List<StartupEntry>();
        void FromRun(RegHive hive, string key, string approvedSub, string location)
        {
            foreach (var name in ctx.Registry.GetValueNames(hive, key))
            {
                if (string.IsNullOrEmpty(name)) continue;
                var cmd = ctx.Registry.GetValue(hive, key, name) as string ?? "";
                list.Add(new StartupEntry(name.Trim(), cmd, location, IsEnabled(ctx, hive, approvedSub, name)));
            }
        }
        FromRun(RegHive.CurrentUser, Run, "Run", L.T("Användare", "Current user"));
        FromRun(RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "Run", L.T("Alla användare", "All users"));
        FromRun(RegHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", L.T("Alla användare", "All users"));

        var appData = ctx.Env("APPDATA");
        var programData = ctx.Env("ProgramData");
        foreach (var (dir, hive) in new[]
                 {
                     (appData is null ? null : Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs\Startup"), RegHive.CurrentUser),
                     (programData is null ? null : Path.Combine(programData, @"Microsoft\Windows\Start Menu\Programs\StartUp"), RegHive.LocalMachine),
                 })
        {
            if (dir is null) continue;
            foreach (var f in ctx.Files.GetFiles(dir, "*.lnk"))
            {
                var name = Path.GetFileName(f);
                list.Add(new StartupEntry(Path.GetFileNameWithoutExtension(f), name, L.T("Autostart-mappen", "Startup folder"), IsEnabled(ctx, hive, "StartupFolder", name)));
            }
        }
        return list;
    }

    private static bool IsEnabled(SystemContext ctx, RegHive hive, string sub, string name)
    {
        // Aktivitetshanteraren sparar av/på i StartupApproved (udda första byte = avstängd).
        foreach (var h in new[] { hive, RegHive.CurrentUser })
        {
            if (ctx.Registry.GetValue(h, $@"{Approved}\{sub}", name) is byte[] b && b.Length > 0)
            {
                return (b[0] & 1) == 0;
            }
        }
        return true;
    }
}

public sealed class StartupProgramsCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public StartupProgramsCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "startup-programs";
    public override string Category => Categories.Background;
    public override string Title => L.T("Program som startar med Windows", "Programs that start with Windows");

    private static string Explanation =>
        L.T("Många program lägger sig i autostart och körs sedan i bakgrunden hela tiden. De tar minne och processorkraft och gör att ", "Many programs add themselves to startup and then run in the background all the time. They use memory and processor power and make ") +
        L.T("datorn startar långsammare. Att stänga av autostart avinstallerar inget – programmen går fortfarande att starta själv.", "the PC start slower. Turning off startup uninstalls nothing – the programs can still be started manually.");

    public static string ImpactText(Impact i) => i switch
    {
        Impact.High => L.T("hög", "high"),
        Impact.Medium => L.T("medel", "medium"),
        Impact.Low => L.T("låg", "low"),
        _ => L.T("okänd", "unknown"),
    };

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var entries = StartupReader.Read(_ctx).Where(e => e.Enabled).ToList();
        var measured = entries.Count == 0
            ? L.T("Inga", "None")
            : string.Join("\n", entries.OrderByDescending(e => e.Impact).Select(e => L.T($"{e.Known?.Name ?? e.Name} – uppskattad påverkan: {ImpactText(e.Impact)}", $"{e.Known?.Name ?? e.Name} – estimated impact: {ImpactText(e.Impact)}")));
        var high = entries.Count(e => e.Impact == Impact.High);
        if (entries.Count < 8 && high < 3)
        {
            return Task.FromResult(Ok(L.T($"{entries.Count} program startar med Windows.", $"{entries.Count} programs start with Windows."), Explanation, measured));
        }
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
            L.T($"{entries.Count} program startar med Windows, varav {high} med hög uppskattad påverkan.", $"{entries.Count} programs start with Windows, {high} of them with high estimated impact."), Explanation, measured, L.T("Färre än 8, högst 2 med hög påverkan", "Fewer than 8, at most 2 with high impact"),
            new[]
            {
                L.T("Tryck Ctrl + Skift + Esc för att öppna Aktivitetshanteraren.", "Press Ctrl + Shift + Esc to open Task Manager."),
                L.T("Välj \"Autostartade appar\" (\"Autostart\") i menyn till vänster.", "Choose \"Startup apps\" (\"Startup\") in the menu on the left."),
                L.T("Högerklicka på program du inte behöver direkt när datorn startar och välj \"Inaktivera\".", "Right-click programs you do not need right when the PC starts and choose \"Disable\"."),
                L.T("Låt drivrutiner och säkerhetsprogram (t.ex. ljud, pekplatta, antivirus) vara kvar.", "Leave drivers and security programs (e.g. audio, touchpad, antivirus) as they are."),
            }));
    }
}

public sealed class LaunchersInStartupCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public LaunchersInStartupCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "launchers-startup";
    public override string Category => Categories.Background;
    public override string Title => L.T("Spel-launchers i autostart", "Game launchers in startup");

    private static string Explanation =>
        L.T("Varje spel-launcher (Steam, Epic, EA, Ubisoft …) som startar med Windows ligger och uppdaterar och synkar i bakgrunden. ", "Every game launcher (Steam, Epic, EA, Ubisoft …) that starts with Windows sits updating and syncing in the background. ") +
        L.T("Med flera samtidigt kan det ta både nätverk, disk och minne när du spelar. Det räcker att starta dem när du ska spela.", "With several at once they can use network, disk and memory while you play. It is enough to start them when you are going to play.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var launchers = StartupReader.Read(_ctx).Where(e => e.Enabled && e.Known?.Kind == KnownPrograms.Launcher)
            .Select(e => e.Known!.Name).Distinct().ToList();
        if (launchers.Count <= 1)
        {
            return Task.FromResult(Ok(launchers.Count == 0 ? L.T("Inga launchers startar med Windows.", "No launchers start with Windows.") : L.T($"Bara {launchers[0]} startar med Windows.", $"Only {launchers[0]} starts with Windows."), Explanation));
        }
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
            L.T($"{launchers.Count} spel-launchers startar med Windows.", $"{launchers.Count} game launchers start with Windows."), Explanation, string.Join("\n", launchers), L.T("Högst en", "At most one"), new[]
            {
                L.T("Behåll den launcher du använder mest.", "Keep the launcher you use most."),
                L.T("Öppna Aktivitetshanteraren (Ctrl + Skift + Esc) → Autostartade appar.", "Open Task Manager (Ctrl + Shift + Esc) → Startup apps."),
                L.T("Högerklicka på övriga launchers och välj \"Inaktivera\".", "Right-click the other launchers and choose \"Disable\"."),
                L.T("Du kan även stänga av \"Starta med Windows\" i varje launchers egna inställningar.", "You can also turn off \"Start with Windows\" in each launcher's own settings."),
            }));
    }
}

public sealed class RgbSoftwareCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public RgbSoftwareCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "rgb-software";
    public override string Category => Categories.Background;
    public override string Title => L.T("RGB- och tillbehörsprogram", "RGB and accessory programs");

    private static string Explanation =>
        L.T("Program för RGB-belysning och tillbehör (iCUE, Armoury Crate, Synapse, G HUB m.fl.) kan ta mycket processorkraft. ", "Programs for RGB lighting and accessories (iCUE, Armoury Crate, Synapse, G HUB etc.) can use a lot of processor power. ") +
        L.T("Flera samtidigt kan dessutom slåss om samma hårdvara och orsaka hack, krascher eller fel på fläktstyrningen.", "Several at once can also fight over the same hardware and cause stutter, crashes or fan control problems.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var running = _ctx.Processes.GetProcesses()
            .Select(p => KnownPrograms.Match(p.Name))
            .Where(k => k?.Kind == KnownPrograms.Rgb)
            .Select(k => k!.Name).Distinct().ToList();
        if (running.Count <= 1)
        {
            return Task.FromResult(Ok(running.Count == 0 ? L.T("Inga RGB-program körs.", "No RGB programs are running.") : L.T($"Bara {running[0]} körs.", $"Only {running[0]} is running."), Explanation,
                running.Count == 0 ? L.T("Inga", "None") : running[0]));
        }
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Medium,
            L.T($"{running.Count} RGB-/tillbehörsprogram körs samtidigt.", $"{running.Count} RGB/accessory programs are running at the same time."), Explanation, string.Join("\n", running), L.T("Högst ett", "At most one"), new[]
            {
                L.T("Bestäm vilket program du behöver (oftast det som hör till mus/tangentbord eller fläktar).", "Decide which program you need (usually the one for your mouse/keyboard or fans)."),
                L.T("Avinstallera övriga via Inställningar → Appar → Installerade appar, eller stäng av deras autostart.", "Uninstall the others via Settings → Apps → Installed apps, or turn off their startup."),
                L.T("Många tillbehör kommer ihåg sina inställningar även när programmet inte körs.", "Many accessories remember their settings even when the program is not running."),
            }));
    }
}

public sealed class OverlaysCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public OverlaysCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "overlays";
    public override string Category => Categories.Background;
    public override string Title => L.T("Överlägg (overlays) i spel", "Overlays in games");

    private static string Explanation =>
        L.T("Överlägg ritar saker ovanpå spelet (chatt, FPS-mätare, inspelning). Varje överlägg kopplar in sig i spelet, och flera ", "Overlays draw things on top of the game (chat, FPS counters, recording). Every overlay hooks into the game, and several ") +
        L.T("samtidigt kan ge hack, sämre prestanda eller krascher. NightSight kan bara se vilka program som körs, inte om överlägget är påslaget i varje program.", "at once can cause stutter, lower performance or crashes. NightSight can only see which programs are running, not whether the overlay is turned on in each program.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var procs = _ctx.Processes.GetProcesses();
        var overlays = procs.Select(p => KnownPrograms.Match(p.Name)).Where(k => k?.Kind == KnownPrograms.Overlay).Select(k => k!.Name).Distinct().ToList();
        if (procs.Any(p => p.Name.Equals("steam", StringComparison.OrdinalIgnoreCase))) overlays.Add(L.T("Steam-överlägg", "Steam overlay"));
        var gameBarEnabled = _ctx.Registry.GetValue(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled") is not 0;
        if (gameBarEnabled) overlays.Add("Xbox Game Bar");
        overlays = overlays.Distinct().ToList();

        if (overlays.Count <= 2) return Task.FromResult(Ok(L.T($"{overlays.Count} möjliga överlägg är aktiva.", $"{overlays.Count} possible overlays are active."), Explanation, string.Join("\n", overlays)));
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
            L.T($"Upp till {overlays.Count} överlägg kan vara aktiva samtidigt.", $"Up to {overlays.Count} overlays may be active at the same time."), Explanation, string.Join("\n", overlays), L.T("Högst ett eller två", "At most one or two"), new[]
            {
                L.T("Välj ett överlägg att använda (t.ex. Discord för röstchatt).", "Choose one overlay to use (e.g. Discord for voice chat)."),
                L.T("Discord: Användarinställningar → Spelöverlägg → stäng av.", "Discord: User Settings → Game Overlay → turn off."),
                L.T("Steam: Inställningar → I spelet → stäng av \"Aktivera Steam-överlägget i spel\".", "Steam: Settings → In Game → turn off \"Enable the Steam Overlay while in-game\"."),
                L.T("NVIDIA App: Inställningar → stäng av \"NVIDIA Overlay\". AMD Software: Inställningar → Inställningar → stäng av \"In-Game Overlay\".", "NVIDIA App: Settings → turn off \"NVIDIA Overlay\". AMD Software: Settings → Preferences → turn off \"In-Game Overlay\"."),
                L.T("Xbox Game Bar: Inställningar → Spel → Game Bar → stäng av.", "Xbox Game Bar: Settings → Gaming → Game Bar → turn off."),
            }));
    }
}

public sealed class AntivirusCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public AntivirusCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "antivirus";
    public override string Category => Categories.Background;
    public override string Title => L.T("Antivirusprogram", "Antivirus programs");

    private static string Explanation =>
        L.T("Två antivirusprogram som är aktiva samtidigt skannar samma filer två gånger och kan krocka med varandra. ", "Two antivirus programs active at the same time scan the same files twice and can conflict with each other. ") +
        L.T("Det gör spel och laddningstider långsammare. Ett aktivt antivirus räcker – Microsoft Defender är inbyggt och bra.", "That makes games and loading times slower. One active antivirus is enough – Microsoft Defender is built in and good.");

    internal static bool IsEnabled(long productState) => ((productState >> 12) & 0xF) == 1;

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var products = _ctx.Wmi.Query("SELECT displayName, productState FROM AntiVirusProduct", @"root\SecurityCenter2");
        if (products.Count == 0) return Task.FromResult(Unknown(L.T("Säkerhetscenter kunde inte läsas.", "Security Center could not be read.")));
        var active = products.Where(p => p.Long("productState") is { } s && IsEnabled(s)).Select(p => p.Str("displayName") ?? L.T("Okänt", "Unknown")).Distinct().ToList();
        var measured = string.Join("\n", products.Select(p => $"{p.Str("displayName")}: {(p.Long("productState") is { } s && IsEnabled(s) ? L.T("aktivt", "active") : L.T("inaktivt", "inactive"))}"));
        if (active.Count == 0)
        {
            return Task.FromResult(Result(CheckStatus.Problem, Severity.High, L.T("Inget antivirusprogram är aktivt.", "No antivirus program is active."),
                L.T("Utan aktivt antivirus är datorn oskyddad. Slå på Microsoft Defender.", "Without an active antivirus the PC is unprotected. Turn on Microsoft Defender."), measured, L.T("Ett aktivt", "One active"), new[]
                {
                    L.T("Öppna Windows-säkerhet → Skydd mot virus och hot.", "Open Windows Security → Virus & threat protection."),
                    L.T("Slå på \"Realtidsskydd\".", "Turn on \"Real-time protection\"."),
                }));
        }
        if (active.Count == 1) return Task.FromResult(Ok(L.T($"Ett antivirusprogram är aktivt: {active[0]}.", $"One antivirus program is active: {active[0]}."), Explanation, measured));
        return Task.FromResult(Result(CheckStatus.Problem, Severity.Medium,
            L.T($"{active.Count} antivirusprogram är aktiva samtidigt.", $"{active.Count} antivirus programs are active at the same time."), Explanation, measured, L.T("Ett aktivt", "One active"), new[]
            {
                L.T("Bestäm vilket du vill behålla. Microsoft Defender är inbyggt och räcker för de flesta.", "Decide which one you want to keep. Microsoft Defender is built in and enough for most people."),
                L.T("Avinstallera det andra via Inställningar → Appar → Installerade appar.", "Uninstall the other one via Settings → Apps → Installed apps."),
                L.T("Starta om datorn. Defender slås på automatiskt om inget annat antivirus finns.", "Restart the PC. Defender turns on automatically if no other antivirus exists."),
            }));
    }
}

public sealed class GameBarRecordingCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public GameBarRecordingCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "gamebar-recording";
    public override string Category => Categories.Background;
    public override string Title => L.T("Bakgrundsinspelning (Game Bar)", "Background recording (Game Bar)");

    private static string Explanation =>
        L.T("\"Spela in vad som hände\" gör att Windows hela tiden spelar in de senaste minuterna av spelet i bakgrunden. ", "\"Record what happened\" makes Windows constantly record the last few minutes of the game in the background. ") +
        L.T("Det kostar prestanda, särskilt på svagare datorer. Stäng av det om du inte använder det.", "It costs performance, especially on weaker PCs. Turn it off if you do not use it.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var v = _ctx.Registry.GetValue(RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled");
        if (v is not 1) return Task.FromResult(Ok(L.T("Bakgrundsinspelning är avstängd.", "Background recording is off."), Explanation, L.T("Av", "Off"), L.T("Av", "Off")));
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low, L.T("Bakgrundsinspelning är påslagen.", "Background recording is on."), Explanation, L.T("På", "On"), L.T("Av", "Off"), new[]
        {
            L.T("Öppna Inställningar → Spel → Inspelningar.", "Open Settings → Gaming → Captures."),
            L.T("Stäng av \"Spela in vad som hände\".", "Turn off \"Record what happened\"."),
        }));
    }
}
