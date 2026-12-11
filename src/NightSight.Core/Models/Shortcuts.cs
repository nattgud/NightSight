namespace NightSight.Core.Models;

/// <summary>
/// En knapp som öppnar rätt ställe direkt. Target är alltid ett av de fasta formaten nedan –
/// programmet startar aldrig godtyckliga kommandon.
///   tool:&lt;id&gt;            ett inbyggt Windows-verktyg ur <see cref="WindowsTools"/>
///   ms-settings:&lt;sida&gt;   en sida i Windows Inställningar
///   windowsdefender:...  Windows-säkerhet
///   nightsight:&lt;kontroll&gt;  ett annat fynd i NightSight, nightsight:page:&lt;sida&gt; en sida i NightSight
///   steam:&lt;nummer&gt;, pcgw:&lt;sida&gt;  ett spels sida på Steam eller PCGamingWiki
///   app:&lt;id&gt;             ett installerat tillverkarprogram ur <see cref="VendorApps"/>
/// </summary>
public sealed record Shortcut(string Label, string Target)
{
    public static bool IsAllowedTarget(string target) =>
        (target.StartsWith("tool:", StringComparison.Ordinal) && WindowsTools.Find(target[5..]) is not null)
        || (target.StartsWith("ms-settings:", StringComparison.Ordinal) && target.Length > 12 && target[12..].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        || (target.StartsWith("windowsdefender:", StringComparison.Ordinal) && target.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '/'))
        || (target.StartsWith("nightsight:", StringComparison.Ordinal) && target.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-'))
        || (target.StartsWith("app:", StringComparison.Ordinal) && VendorApps.IsInstalled(target[4..]))
        || WebAddress(target) is not null;

    /// <summary>Ett spels sida på Steam eller PCGamingWiki. Adressen byggs alltid här, aldrig av hämtad text.</summary>
    public static string? WebAddress(string target)
    {
        if (target.StartsWith("steam:", StringComparison.Ordinal) && target.Length is > 6 and < 16 && target[6..].All(char.IsAsciiDigit))
            return "https://store.steampowered.com/app/" + target[6..] + "/";
        if (target.StartsWith("pcgw:", StringComparison.Ordinal) && target.Length is > 5 and < 200 && !target.Any(char.IsControl))
            return "https://www.pcgamingwiki.com/wiki/" + Uri.EscapeDataString(target[5..].Replace(' ', '_'));
        return null;
    }
}

/// <summary>Bra verktyg som redan finns i Windows. Bara de här kan startas från NightSight.</summary>
public static class WindowsTools
{
    public sealed record Tool(string Id, string Group, string Name, string Description, string File, string? Args = null);

    public static string GroupSystem => L.T("Felsökning och system", "Troubleshooting and system");
    public static string GroupPerformance => L.T("Prestanda", "Performance");
    public static string GroupStorage => L.T("Lagring", "Storage");
    public static string GroupSecurity => L.T("Säkerhet och uppdateringar", "Security and updates");
    public static string GroupGaming => L.T("Spel och skärm", "Gaming and display");
    public static string GroupNetwork => L.T("Nätverk", "Network");

    public static IReadOnlyList<Tool> All =>
    [
        new("taskmgr", GroupPerformance, L.T("Aktivitetshanteraren", "Task Manager"),
            L.T("Se vilka program som använder processor, minne, disk och grafikkort just nu, och avsluta program som hängt sig.",
                "See which programs use the processor, memory, disk and graphics card right now, and end programs that hang."), "taskmgr.exe"),
        new("resmon", GroupPerformance, L.T("Resursövervakaren", "Resource Monitor"),
            L.T("Detaljerad vy över vad som läser och skriver till disken och använder nätverket.",
                "Detailed view of what reads and writes to the disk and uses the network."), "resmon.exe"),
        new("startup", GroupPerformance, L.T("Autostartade appar", "Startup apps"),
            L.T("Stäng av program som startar med Windows och gör datorn långsam.",
                "Turn off programs that start with Windows and slow the PC down."), "ms-settings:startupapps"),
        new("powercfg", GroupPerformance, L.T("Energialternativ", "Power options"),
            L.T("Välj energischema (t.ex. Hög prestanda) och ändra vad strömknappen gör.",
                "Choose a power plan (e.g. High performance) and change what the power button does."), "control.exe", "powercfg.cpl"),
        new("sysperf", GroupPerformance, L.T("Prestandaalternativ och virtuellt minne", "Performance options and virtual memory"),
            L.T("Visuella effekter och växlingsfilens storlek.", "Visual effects and page file size."), "SystemPropertiesPerformance.exe"),

        new("reliability", GroupSystem, L.T("Tillförlitlighetsövervakaren", "Reliability Monitor"),
            L.T("En tidslinje över krascher, blåskärmar och programfel. Det enklaste sättet att se när problemen började.",
                "A timeline of crashes, blue screens and program errors. The easiest way to see when problems started."), "perfmon.exe", "/rel"),
        new("eventvwr", GroupSystem, L.T("Loggboken", "Event Viewer"),
            L.T("Windows fullständiga händelselogg. Under Windows-loggar → System finns hårdvaru- och diskfel.",
                "Windows' full event log. Hardware and disk errors are under Windows Logs → System."), "eventvwr.msc"),
        new("devmgmt", GroupSystem, L.T("Enhetshanteraren", "Device Manager"),
            L.T("Alla enheter i datorn. Ett gult utropstecken betyder att en drivrutin saknas eller inte fungerar.",
                "All devices in the PC. A yellow exclamation mark means a driver is missing or not working."), "devmgmt.msc"),
        new("msinfo32", GroupSystem, L.T("Systeminformation", "System Information"),
            L.T("Detaljerad information om datorn: moderkort, BIOS-version, processor och mycket mer.",
                "Detailed information about the PC: motherboard, BIOS version, processor and much more."), "msinfo32.exe"),
        new("dxdiag", GroupSystem, L.T("DirectX-diagnostik", "DirectX Diagnostic Tool"),
            L.T("Visar grafikkort, drivrutin och DirectX-version, och kan spara en rapport att skicka till support.",
                "Shows graphics card, driver and DirectX version, and can save a report to send to support."), "dxdiag.exe"),
        new("mdsched", GroupSystem, L.T("Windows Minnesdiagnostik", "Windows Memory Diagnostic"),
            L.T("Testar RAM-minnet efter fel. Datorn startar om och testet tar ungefär 15–30 minuter.",
                "Tests the RAM for errors. The PC restarts and the test takes about 15–30 minutes."), "mdsched.exe"),
        new("recovery", GroupSystem, L.T("Återställning", "Recovery"),
            L.T("Starta om till avancerade alternativ, t.ex. för att komma in i BIOS/UEFI.",
                "Restart into advanced options, e.g. to get into the BIOS/UEFI."), "ms-settings:recovery"),

        new("thispc", GroupStorage, L.T("Den här datorn", "This PC"),
            L.T("Alla diskar. Högerklicka på en disk → Egenskaper → Verktyg för att kontrollera den efter fel.",
                "All drives. Right-click a drive → Properties → Tools to check it for errors."), "explorer.exe", "shell:MyComputerFolder"),
        new("diskmgmt", GroupStorage, L.T("Diskhantering", "Disk Management"),
            L.T("Visar alla diskar och partitioner, även sådana som saknar enhetsbokstav.",
                "Shows all disks and partitions, including those without a drive letter."), "diskmgmt.msc"),
        new("storage", GroupStorage, L.T("Lagringsinställningar", "Storage settings"),
            L.T("Se vad som tar plats och rensa tillfälliga filer på ett säkert sätt.",
                "See what takes up space and clean temporary files safely."), "ms-settings:storagesense"),
        new("cleanmgr", GroupStorage, L.T("Diskrensning", "Disk Cleanup"),
            L.T("Det klassiska rensningsverktyget. \"Rensa systemfiler\" tar även bort gamla Windows-uppdateringar.",
                "The classic cleanup tool. \"Clean up system files\" also removes old Windows updates."), "cleanmgr.exe"),

        new("security", GroupSecurity, L.T("Windows-säkerhet", "Windows Security"),
            L.T("Antivirus, brandvägg och skyddshistorik. Här ser du om Microsoft Defender har hittat något.",
                "Antivirus, firewall and protection history. Here you see whether Microsoft Defender has found anything."), "windowsdefender:"),
        new("threats", GroupSecurity, L.T("Skydd mot virus och hot", "Virus & threat protection"),
            L.T("Kör en genomsökning och se skyddshistoriken.", "Run a scan and see the protection history."), "windowsdefender://threat"),
        new("winupdate", GroupSecurity, L.T("Windows Update", "Windows Update"),
            L.T("Sök efter uppdateringar. Under Avancerade alternativ → Valfria uppdateringar finns ibland drivrutiner.",
                "Check for updates. Under Advanced options → Optional updates there are sometimes drivers."), "ms-settings:windowsupdate"),

        new("graphics", GroupGaming, L.T("Grafikinställningar", "Graphics settings"),
            L.T("Välj vilket grafikkort varje spel ska använda och slå på variabel uppdateringsfrekvens.",
                "Choose which graphics card each game uses and turn on variable refresh rate."), "ms-settings:display-advancedgraphics"),
        new("display", GroupGaming, L.T("Avancerade bildskärmsinställningar", "Advanced display settings"),
            L.T("Uppdateringsfrekvens (Hz) och information om varje skärm.", "Refresh rate (Hz) and information about each display."), "ms-settings:display-advanced"),
        new("gamemode", GroupGaming, L.T("Spelläge", "Game Mode"),
            L.T("Låt Windows prioritera spelet du spelar.", "Let Windows prioritize the game you are playing."), "ms-settings:gaming-gamemode"),
        new("gamebar", GroupGaming, L.T("Xbox Game Bar", "Xbox Game Bar"),
            L.T("Överlägget som öppnas med Windows + G.", "The overlay that opens with Windows + G."), "ms-settings:gaming-gamebar"),
        new("captures", GroupGaming, L.T("Inspelningar", "Captures"),
            L.T("Stäng av bakgrundsinspelning om du inte använder den.", "Turn off background recording if you do not use it."), "ms-settings:gaming-gamedvr"),

        new("network", GroupNetwork, L.T("Nätverksstatus", "Network status"),
            L.T("Se hur datorn är ansluten och felsök anslutningen.", "See how the PC is connected and troubleshoot the connection."), "ms-settings:network-status"),
        new("adapters", GroupNetwork, L.T("Nätverksanslutningar", "Network connections"),
            L.T("Alla nätverkskort. Dubbelklicka på ett kort för att se hastighet och status.",
                "All network adapters. Double-click an adapter to see speed and status."), "control.exe", "ncpa.cpl"),
        new("wifi", GroupNetwork, L.T("Wi-Fi-inställningar", "Wi-Fi settings"),
            L.T("Kända nätverk och Wi-Fi-egenskaper.", "Known networks and Wi-Fi properties."), "ms-settings:network-wifi"),
    ];

    public static Tool? Find(string id) => All.FirstOrDefault(t => t.Id == id);

    public static Shortcut Open(string id) => new(Find(id)?.Name ?? id, "tool:" + id);
}

/// <summary>Vilka genvägar som visas under varje fynd.</summary>
public static class ShortcutCatalog
{
    private static Shortcut Finding(string checkId, string sv, string en) => new(L.T(sv, en), "nightsight:" + checkId);
    private static Shortcut Page(string page, string sv, string en) => new(L.T(sv, en), "nightsight:page:" + page);
    private static Shortcut T(string id) => WindowsTools.Open(id);

    public static IReadOnlyList<Shortcut> For(string checkId) => [.. Builtin(checkId), .. Vendor(checkId)];

    /// <summary>Tillverkarprogram som passar fyndet – bara de som är installerade.</summary>
    private static IReadOnlyList<Shortcut> Vendor(string checkId)
    {
        VendorApps.Use[] uses = checkId switch
        {
            "gpu-driver" or "events-display-reset" => [VendorApps.Use.GpuDriver],
            "gpu-overclock" => [VendorApps.Use.Overclock],
            "display-on-igpu" or "laptop-gpu-preference" or "vrr" or "display-connection" => [VendorApps.Use.GpuSettings],
            "laptop-power" => [VendorApps.Use.PowerMode],
            "chipset-driver" => [VendorApps.Use.Drivers],
            "disk-health" or "ssd-wear" or "events-disk" => [VendorApps.Use.DiskHealth],
            "events-whea" or "events-bugcheck" => [VendorApps.Use.Monitoring, VendorApps.Use.Fans],
            _ => [],
        };
        return uses.Length == 0 ? [] : VendorApps.For(uses);
    }

    private static IReadOnlyList<Shortcut> Builtin(string checkId) => checkId switch
    {
        "startup-programs" or "launchers-startup" => [T("startup"), T("taskmgr")],
        "rgb-software" => [new(L.T("Installerade appar", "Installed apps"), "ms-settings:appsfeatures"), T("startup")],
        "overlays" => [T("gamebar"), T("taskmgr")],
        "antivirus" => [T("security"), new(L.T("Installerade appar", "Installed apps"), "ms-settings:appsfeatures")],
        "gamebar-recording" => [T("captures")],
        "events-whea" => [T("reliability"), T("mdsched"), Page("monitor", "Temperaturer i NightSight", "Temperatures in NightSight"), Page("hardware", "Moderkort och BIOS", "Motherboard and BIOS")],
        "events-display-reset" => [Finding("gpu-driver", "Fyndet Grafikdrivrutin", "The Graphics driver finding"), T("reliability"), Page("monitor", "Temperaturer i NightSight", "Temperatures in NightSight")],
        "events-bugcheck" => [T("reliability"), T("mdsched"), T("winupdate"), Page("monitor", "Temperaturer i NightSight", "Temperatures in NightSight")],
        "events-disk" => [Finding("disk-health", "Fyndet Diskarnas hälsa", "The Disk health finding"), T("thispc"), T("diskmgmt"), T("eventvwr")],
        "ram-speed" => [T("recovery"), Page("hardware", "Minnesmoduler", "Memory modules")],
        "ram-channels" => [Page("hardware", "Minnesmoduler", "Memory modules"), T("taskmgr")],
        "display-on-igpu" => [T("display"), Page("hardware", "Grafikkort och skärmar", "Graphics cards and displays")],
        "pcie-link" => [Page("monitor", "Övervakning", "Monitoring"), Page("hardware", "Moderkort", "Motherboard")],
        "resizable-bar" => [T("recovery"), T("msinfo32")],
        "display-connection" or "refresh-rate" => [T("display")],
        "vrr" => [T("graphics"), T("display")],
        "laptop-gpu-preference" => [T("graphics")],
        "laptop-power" => [new(L.T("Ström och batteri", "Power & battery"), "ms-settings:batterysaver")],
        "connection-type" => [T("network"), T("adapters")],
        "wifi-quality" => [T("wifi"), new(L.T("Platsinställningar", "Location settings"), "ms-settings:privacy-location"), T("devmgmt")],
        "ethernet-speed" => [T("adapters"), T("devmgmt")],
        "ping-test" or "bufferbloat" => [Page("network", "Nätverkstest i NightSight", "Network test in NightSight"), T("network")],
        "games-on-hdd" => [T("storage"), T("diskmgmt")],
        "disk-space" or "cleanable-space" => [T("storage"), T("cleanmgr"), T("thispc")],
        "disk-health" => [T("thispc"), T("diskmgmt"), Page("hardware", "Diskar i NightSight", "Drives in NightSight")],
        "gpu-driver" => [T("devmgmt"), T("dxdiag")],
        "chipset-driver" => [T("devmgmt"), new(L.T("Valfria uppdateringar", "Optional updates"), "ms-settings:windowsupdate-optionalupdates"), Page("hardware", "Moderkortets modell", "Motherboard model")],
        "pending-reboot" => [T("winupdate")],
        "uptime" => [T("powercfg")],
        "pagefile" => [T("sysperf")],
        "memory-integrity" => [new(L.T("Kärnisolering", "Core isolation"), "windowsdefender://coreisolation")],
        "game-mode" => [T("gamemode")],
        "power-plan" => [T("powercfg")],
        "temp-files" => [T("storage")],
        "defender-threats" => [T("threats"), T("security")],
        "threat-masquerade" or "threat-unsigned" => [T("threats"), T("taskmgr")],
        "threat-autostart" => [T("threats"), T("startup")],
        "remote-access" => [new(L.T("Installerade appar", "Installed apps"), "ms-settings:appsfeatures"), T("startup")],
        "dns-servers" or "wifi-security" => [T("wifi"), T("adapters")],
        "threat-traffic" => [T("threats"), T("taskmgr")],
        "ssd-wear" => [T("taskmgr"), Page("hardware", "Diskar i NightSight", "Drives in NightSight")],
        "threat-redirect" => [new(L.T("Proxyinställningar", "Proxy settings"), "ms-settings:network-proxy"), T("threats")],
        "gpu-overclock" => [Page("monitor", "Klockfrekvenser i Övervakning", "Clock speeds in Monitoring")],
        _ => [],
    };
}
