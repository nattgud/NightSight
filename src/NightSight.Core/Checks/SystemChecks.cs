using NightSight.Core.Models;
using NightSight.Core.Platform;
using NightSight.Core.Storage;

namespace NightSight.Core.Checks;

public sealed class GpuDriverCheck : CheckBase
{
    private readonly SystemContext _ctx;
    private readonly Func<AppSettings> _settings;

    public GpuDriverCheck(SystemContext ctx, Func<AppSettings> settings)
    {
        _ctx = ctx;
        _settings = settings;
    }

    public override string Id => "gpu-driver";
    public override string Category => Categories.DriversSystem;
    public override string Title => L.T("Grafikdrivrutin", "Graphics driver");

    private static string Explanation =>
        L.T("Grafikdrivrutinen är programvaran som styr grafikkortet. Nya drivrutiner innehåller ofta förbättringar och buggfixar för nya spel. ", "The graphics driver is the software that controls the graphics card. New drivers often contain improvements and bug fixes for new games. ") +
        L.T("Windows egen standarddrivrutin (\"Microsoft Basic Display Adapter\") saknar stöd för spel helt.", "Windows' own default driver (\"Microsoft Basic Display Adapter\") has no support for games at all.");

    public static (string Url, string Text) DownloadPage(GpuVendor v) => v switch
    {
        GpuVendor.Nvidia => (L.T("https://www.nvidia.com/sv-se/drivers/", "https://www.nvidia.com/en-us/drivers/"), L.T("NVIDIA:s drivrutiner", "NVIDIA drivers")),
        GpuVendor.Amd => ("https://www.amd.com/en/support/download/drivers.html", L.T("AMD:s drivrutiner", "AMD drivers")),
        GpuVendor.Intel => ("https://www.intel.com/content/www/us/en/support/detect.html", L.T("Intels drivrutiner", "Intel drivers")),
        _ => ("https://support.microsoft.com/windows", L.T("Microsofts support", "Microsoft support")),
    };

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var gpus = _ctx.Machine.Gpus;
        if (gpus.Count == 0) return Task.FromResult(Unknown(L.T("Grafikkortet kunde inte läsas.", "The graphics card could not be read.")));

        var basic = gpus.FirstOrDefault(g => g.IsMicrosoftBasicDriver);
        if (basic is not null)
        {
            var real = gpus.FirstOrDefault(g => !g.IsMicrosoftBasicDriver && g.Vendor is not GpuVendor.Microsoft and not GpuVendor.Unknown);
            var vendor = real?.Vendor ?? MachineInfo.ParseGpuVendor(basic.PnpDeviceId, "");
            var (url, text) = DownloadPage(vendor);
            return Task.FromResult(Result(CheckStatus.Problem, Severity.High,
                L.T("Windows standarddrivrutin används. Grafikkortet saknar riktig drivrutin.", "Windows' default driver is in use. The graphics card has no proper driver."), Explanation, basic.Name, L.T("Tillverkarens drivrutin", "The manufacturer's driver"),
                new[]
                {
                    L.T("Öppna tillverkarens officiella nedladdningssida (länken nedan).", "Open the manufacturer's official download page (the link below)."),
                    L.T("Välj ditt grafikkort och ladda ner den senaste drivrutinen. Ladda bara ner från tillverkarens egen webbplats.", "Choose your graphics card and download the latest driver. Only download from the manufacturer's own website."),
                    L.T("Kör installationsfilen och starta om datorn.", "Run the installer and restart the PC."),
                }, url, text));
        }

        var target = gpus.FirstOrDefault(g => !g.IsIntegrated) ?? gpus[0];
        var (link, linkText) = DownloadPage(target.Vendor);
        if (target.DriverDate is not { } date)
        {
            return Task.FromResult(Result(CheckStatus.Undetermined, Severity.Info, L.T("Drivrutinens datum kunde inte läsas.", "The driver date could not be read."), Explanation,
                $"{target.Name}, version {target.DriverVersion}", link: link, linkText: linkText));
        }

        var ageDays = (int)(_ctx.Clock.Now.Date - date.Date).TotalDays;
        var measured = L.T($"{target.Name}\nVersion {target.DriverVersion}, från {date:yyyy-MM-dd} ({ageDays} dagar)", $"{target.Name}\nVersion {target.DriverVersion}, from {date:yyyy-MM-dd} ({ageDays} days)");
        var limit = _settings().DriverAgeWarningDays;
        if (ageDays <= limit) return Task.FromResult(Ok(L.T($"Drivrutinen är {ageDays} dagar gammal.", $"The driver is {ageDays} days old."), Explanation, measured, L.T($"Yngre än {limit} dagar", $"Newer than {limit} days")));

        var steps = new List<string>();
        if (_ctx.Machine.IsLaptop)
        {
            steps.Add(L.T("På bärbara datorer fungerar oftast tillverkarens vanliga drivrutin. Om installationen vägrar, använd datortillverkarens supportsida.", "On laptops the manufacturer's regular driver usually works. If the installer refuses, use the PC maker's support page."));
        }
        steps.Add(target.Vendor switch
        {
            GpuVendor.Nvidia => L.T("Öppna NVIDIA App (eller GeForce Experience) → Drivrutiner → Sök efter uppdateringar. Eller använd länken nedan.", "Open the NVIDIA App (or GeForce Experience) → Drivers → Check for updates. Or use the link below."),
            GpuVendor.Amd => L.T("Öppna AMD Software → Drivrutiner och programvara → Sök efter uppdateringar. Eller använd länken nedan.", "Open AMD Software → Drivers & Software → Check for updates. Or use the link below."),
            _ => L.T("Öppna tillverkarens nedladdningssida (länken nedan) och ladda ner den senaste drivrutinen.", "Open the manufacturer's download page (the link below) and download the latest driver."),
        });
        steps.Add(L.T("Installera och starta om datorn.", "Install it and restart the PC."));
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
            L.T($"Grafikdrivrutinen är {ageDays / 30} månader gammal.", $"The graphics driver is {ageDays / 30} months old."), Explanation, measured, L.T($"Yngre än {limit / 30} månader", $"Newer than {limit / 30} months"), steps, link, linkText));
    }
}

public sealed class ChipsetDriverCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public ChipsetDriverCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "chipset-driver";
    public override string Category => Categories.DriversSystem;
    public override string Title => L.T("Chipset- och enhetsdrivrutiner", "Chipset and device drivers");

    private static string Explanation =>
        L.T("Chipsetdrivrutinen hjälper Windows att använda moderkortet och processorn på rätt sätt (t.ex. energihantering och schemaläggning). ", "The chipset driver helps Windows use the motherboard and processor correctly (e.g. power management and scheduling). ") +
        L.T("Enheter utan drivrutin kan ge sämre prestanda eller saknade funktioner.", "Devices without a driver can give lower performance or missing features.");

    private static readonly string[] GenericMissingNames =
    {
        "SM Bus Controller", "PCI Simple Communications Controller", "PCI Device", "Base System Device", "PCI Data Acquisition and Signal Processing Controller",
        "PCI Encryption/Decryption Controller", "PCI Memory Controller",
    };

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var devices = _ctx.Wmi.Query("SELECT Name, ConfigManagerErrorCode, PNPDeviceID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
        var all = _ctx.Wmi.Query("SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'PCI%'");
        if (all.Count == 0 && devices.Count == 0) return Task.FromResult(Unknown(L.T("Enhetslistan kunde inte läsas.", "The device list could not be read.")));

        var noDriver = devices.Where(d => d.Int("ConfigManagerErrorCode") is 28 or 1 && (d.Str("PNPDeviceID") ?? "").StartsWith("PCI", StringComparison.OrdinalIgnoreCase)).ToList();
        var generic = all.Where(d => GenericMissingNames.Any(n => string.Equals(d.Str("Name"), n, StringComparison.OrdinalIgnoreCase))).ToList();
        var names = noDriver.Concat(generic).Select(d => d.Str("Name") ?? L.T("Okänd enhet", "Unknown device")).Distinct().ToList();
        if (names.Count == 0) return Task.FromResult(Ok(L.T("Alla PCI-enheter har drivrutiner.", "All PCI devices have drivers."), Explanation));

        var board = _ctx.Machine;
        var cpu = _ctx.Wmi.Query("SELECT Manufacturer FROM Win32_Processor").FirstOrDefault()?.Str("Manufacturer") ?? "";
        var amd = cpu.Contains("AMD", StringComparison.OrdinalIgnoreCase);
        var steps = new List<string>
        {
            board.IsLaptop || board.Board is BoardVendor.Dell or BoardVendor.Hp or BoardVendor.Lenovo or BoardVendor.Acer
                ? L.T("Gå till datortillverkarens supportsida, sök på din modell och installera \"Chipset\"-drivrutinen. Datorns modell ser du genom att klicka på \"Moderkortets modell\" nedan.", "Go to the PC maker's support page, search for your model and install the \"Chipset\" driver. You can see the PC model by clicking \"Motherboard model\" below.")
                : L.T($"Gå till moderkortstillverkarens supportsida ({(board.BoardText.Length > 0 ? board.BoardText : "se moderkortets namn")}) och installera \"Chipset\"-drivrutinen. Sök på modellnamnet + \"support\" om du inte hittar sidan.", $"Go to the motherboard maker's support page ({(board.BoardText.Length > 0 ? board.BoardText : "see the motherboard name")}) and install the \"Chipset\" driver. Search for the model name + \"support\" if you cannot find the page."),
            amd
                ? L.T("Alternativt: AMD:s chipsetdrivrutin finns på amd.com/support under \"Chipsets\".", "Alternatively: AMD's chipset driver is at amd.com/support under \"Chipsets\".")
                : L.T("Alternativt: Intel Driver & Support Assistant (intel.com/support) hittar Intels chipset- och ME-drivrutiner.", "Alternatively: Intel Driver & Support Assistant (intel.com/support) finds Intel's chipset and ME drivers."),
            L.T("Starta om datorn och kör NightSight igen.", "Restart the PC and run NightSight again."),
        };
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Medium,
            L.T($"{names.Count} enheter saknar drivrutin.", $"{names.Count} device(s) have no driver."), Explanation, string.Join("\n", names), L.T("Alla enheter har drivrutin", "All devices have a driver"), steps,
            amd ? "https://www.amd.com/en/support/download/drivers.html" : "https://www.intel.com/content/www/us/en/support/detect.html",
            amd ? L.T("AMD:s drivrutiner", "AMD drivers") : "Intel Driver & Support Assistant"));
    }
}

public sealed class PendingRebootCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public PendingRebootCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "pending-reboot";
    public override string Category => Categories.DriversSystem;
    public override string Title => L.T("Väntande omstart", "Pending restart");

    private static string Explanation =>
        L.T("Windows Update har installerat uppdateringar som inte blir klara förrän datorn startas om. Fram till dess kan ", "Windows Update has installed updates that will not be finished until the PC is restarted. Until then ") +
        L.T("uppdateringen ta resurser i bakgrunden och starta om datorn vid ett olämpligt tillfälle.", "the update may use resources in the background and restart the PC at an inconvenient time.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var wu = _ctx.Registry.KeyExists(RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        var cbs = _ctx.Registry.KeyExists(RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        if (!wu && !cbs) return Task.FromResult(Ok(L.T("Ingen omstart väntar.", "No restart is pending."), Explanation));
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low, L.T("Windows väntar på en omstart efter uppdateringar.", "Windows is waiting for a restart after updates."), Explanation,
            L.T("Omstart väntar", "Restart pending"), L.T("Ingen omstart väntar", "No restart pending"), new[]
            {
                L.T("Spara det du arbetar med.", "Save what you are working on."),
                L.T("Klicka på Start → Strömbrytaren → \"Uppdatera och starta om\" (eller \"Starta om\").", "Click Start → Power → \"Update and restart\" (or \"Restart\")."),
            }));
    }
}

public sealed class UptimeCheck : CheckBase
{
    private readonly SystemContext _ctx;
    private readonly Func<AppSettings> _settings;

    public UptimeCheck(SystemContext ctx, Func<AppSettings> settings)
    {
        _ctx = ctx;
        _settings = settings;
    }

    public override string Id => "uptime";
    public override string Category => Categories.DriversSystem;
    public override string Title => L.T("Tid sedan senaste omstart", "Time since last restart");

    private static string Explanation =>
        L.T("När datorn har varit igång länge kan minnesläckor och hängda bakgrundsprocesser göra den långsammare. ", "When the PC has been running for a long time, memory leaks and hung background processes can make it slower. ") +
        L.T("Obs: med Snabbstart påslaget nollställs inte datorn när du väljer \"Stäng av\" – bara \"Starta om\" ger en riktig omstart.", "Note: with Fast Startup on, the PC is not reset when you choose \"Shut down\" – only \"Restart\" gives a real restart.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var up = _ctx.Clock.Uptime;
        var days = up.TotalDays;
        var measured = days >= 1 ? L.T($"{(int)days} dagar, {up.Hours} timmar", $"{(int)days} days, {up.Hours} hours") : L.T($"{up.Hours} timmar, {up.Minutes} minuter", $"{up.Hours} hours, {up.Minutes} minutes");
        var limit = _settings().UptimeWarningDays;
        var fastStartup = _ctx.Registry.GetValue(RegHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled") is 1;
        if (days < limit) return Task.FromResult(Ok(L.T($"Datorn startades om för {measured} sedan.", $"The PC was restarted {measured} ago."), Explanation, measured, L.T($"Under {limit} dagar", $"Under {limit} days")));
        var steps = new List<string> { L.T("Klicka på Start → Strömbrytaren → \"Starta om\" (inte \"Stäng av\").", "Click Start → Power → \"Restart\" (not \"Shut down\").") };
        if (fastStartup) steps.Add(L.T("Snabbstart är påslaget på din dator, därför räknas \"Stäng av\" inte som en omstart.", "Fast Startup is on on your PC, so \"Shut down\" does not count as a restart."));
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
            L.T($"Datorn har inte startats om på {(int)days} dagar.", $"The PC has not been restarted for {(int)days} days."), Explanation, measured, L.T($"Under {limit} dagar", $"Under {limit} days"), steps));
    }
}

public sealed class PagefileCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public PagefileCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "pagefile";
    public override string Category => Categories.DriversSystem;
    public override string Title => L.T("Växlingsfil (virtuellt minne)", "Page file (virtual memory)");

    private static string Explanation =>
        L.T("Växlingsfilen är en reserv när RAM-minnet tar slut. Utan den kan spel krascha eller ge felmeddelanden om att minnet är slut, ", "The page file is a reserve when RAM runs out. Without it games can crash or show out-of-memory errors, ") +
        L.T("även om du har mycket RAM. Råd på nätet att stänga av den är föråldrade.", "even if you have plenty of RAM. Advice online to turn it off is outdated.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var cs = _ctx.Wmi.Query("SELECT AutomaticManagedPagefile FROM Win32_ComputerSystem").FirstOrDefault();
        var usage = _ctx.Wmi.Query("SELECT Name, AllocatedBaseSize FROM Win32_PageFileUsage");
        if (cs is null) return Task.FromResult(Unknown(L.T("Inställningen kunde inte läsas.", "The setting could not be read.")));
        if (cs.Bool("AutomaticManagedPagefile") == true) return Task.FromResult(Ok(L.T("Windows hanterar växlingsfilen automatiskt.", "Windows manages the page file automatically."), Explanation, L.T("Automatisk", "Automatic")));
        if (usage.Count > 0)
        {
            return Task.FromResult(Ok(L.T("Växlingsfilen är på (manuell storlek).", "The page file is on (manual size)."), Explanation,
                string.Join("\n", usage.Select(u => $"{u.Str("Name")}: {u.Long("AllocatedBaseSize")} MB"))));
        }
        return Task.FromResult(Result(CheckStatus.Problem, Severity.Medium, L.T("Växlingsfilen är avstängd.", "The page file is turned off."), Explanation, L.T("Av", "Off"), L.T("Automatisk", "Automatic"), new[]
        {
            L.T("Tryck på Windows-tangenten, skriv \"Justera utseende och prestanda för Windows\" och öppna det.", "Press the Windows key, type \"Adjust the appearance and performance of Windows\" and open it."),
            L.T("Välj fliken \"Avancerat\" → \"Ändra…\" under Virtuellt minne.", "Choose the \"Advanced\" tab → \"Change…\" under Virtual memory."),
            L.T("Kryssa i \"Hantera växlingsfilens storlek automatiskt för alla enheter\".", "Tick \"Automatically manage paging file size for all drives\"."),
            L.T("Klicka OK och starta om datorn.", "Click OK and restart the PC."),
        }));
    }
}

public sealed class MemoryIntegrityCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public MemoryIntegrityCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "memory-integrity";
    public override string Category => Categories.Security;
    public override string Title => L.T("Minnesintegritet (HVCI/VBS)", "Memory integrity (HVCI/VBS)");

    private static string Explanation =>
        L.T("Minnesintegritet är en säkerhetsfunktion i Windows som skyddar mot att skadlig kod tar över datorns kärna. ", "Memory integrity is a Windows security feature that protects against malicious code taking over the core of the PC. ") +
        L.T("Den kan kosta några procent i prestanda i vissa spel. Vi rekommenderar att du BEHÅLLER DEN PÅ – skyddet är värt mer än de få procenten.", "It can cost a few percent of performance in some games. We recommend that you KEEP IT ON – the protection is worth more than those few percent.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var dg = _ctx.Wmi.Query("SELECT SecurityServicesRunning, VirtualizationBasedSecurityStatus FROM Win32_DeviceGuard", @"root\Microsoft\Windows\DeviceGuard").FirstOrDefault();
        if (dg is null) return Task.FromResult(Unknown(L.T("Status kunde inte läsas.", "Status could not be read.")));
        var hvci = dg.LongArray("SecurityServicesRunning").Contains(2);
        var vbs = dg.Long("VirtualizationBasedSecurityStatus") == 2;
        var measured = L.T($"Minnesintegritet: {(hvci ? "på" : "av")}\nVirtualiseringsbaserad säkerhet: {(vbs ? "igång" : "inte igång")}", $"Memory integrity: {(hvci ? "on" : "off")}\nVirtualization-based security: {(vbs ? "running" : "not running")}");
        return Task.FromResult(Result(CheckStatus.Ok, Severity.Info,
            hvci ? L.T("Minnesintegritet är på. Behåll den på.", "Memory integrity is on. Keep it on.") : L.T("Minnesintegritet är av. Det ger lite prestanda men sämre skydd.", "Memory integrity is off. That gives a little performance but weaker protection."),
            Explanation, measured));
    }
}
