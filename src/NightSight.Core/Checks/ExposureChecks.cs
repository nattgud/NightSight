using System.Net;
using System.Net.Sockets;
using NightSight.Core.Models;
using NightSight.Core.Platform;

namespace NightSight.Core.Checks;

/// <summary>Regler för "Är datorn öppen utåt?". Läser bara. Osäkra fall blir "granska", aldrig "problem".</summary>
public static class ExposureRules
{
    /// <summary>Program som låter någon annan styra datorn. (VPN för spel, t.ex. Hamachi och Radmin VPN, räknas inte.)</summary>
    private static readonly (string Token, string Name)[] RemoteTools =
    [
        ("anydesk", "AnyDesk"), ("teamviewer", "TeamViewer"), ("rustdesk", "RustDesk"), ("chromoting", "Chrome Remote Desktop"), ("remoting_host", "Chrome Remote Desktop"),
        ("screenconnect", "ScreenConnect"), ("splashtop", "Splashtop"), ("logmein", "LogMeIn"), ("gotomypc", "GoToMyPC"), ("gotoassist", "GoToAssist"),
        ("ultraviewer", "UltraViewer"), ("supremo", "Supremo"), ("tvnserver", "TightVNC"), ("winvnc", "VNC"), ("uvnc_service", "UltraVNC"), ("vncserver", "VNC"),
        ("aa_v3", "Ammyy Admin"), ("ateraagent", "Atera"), ("dwagent", "DWAgent"), ("rserver3", "Radmin Server"), ("netsupport", "NetSupport"),
        ("rutserv", "Remote Utilities"), ("aeroadmin", "AeroAdmin"), ("hoptodesk", "HopToDesk"), ("zohoassist", "Zoho Assist"), ("zoho assist", "Zoho Assist"),
    ];

    public static string? RemoteTool(string text) =>
        text.Contains("hamachi", StringComparison.OrdinalIgnoreCase) ? null
            : RemoteTools.FirstOrDefault(t => text.Contains(t.Token, StringComparison.OrdinalIgnoreCase)).Name;

    private static readonly Dictionary<string, string> KnownDns = new()
    {
        ["1.1.1.1"] = "Cloudflare", ["1.0.0.1"] = "Cloudflare", ["1.1.1.2"] = "Cloudflare", ["1.0.0.2"] = "Cloudflare", ["1.1.1.3"] = "Cloudflare", ["1.0.0.3"] = "Cloudflare",
        ["8.8.8.8"] = "Google", ["8.8.4.4"] = "Google",
        ["9.9.9.9"] = "Quad9", ["149.112.112.112"] = "Quad9", ["9.9.9.10"] = "Quad9", ["149.112.112.10"] = "Quad9", ["9.9.9.11"] = "Quad9", ["149.112.112.11"] = "Quad9",
        ["208.67.222.222"] = "OpenDNS", ["208.67.220.220"] = "OpenDNS", ["208.67.222.123"] = "OpenDNS", ["208.67.220.123"] = "OpenDNS",
        ["94.140.14.14"] = "AdGuard", ["94.140.15.15"] = "AdGuard", ["94.140.14.15"] = "AdGuard", ["94.140.15.16"] = "AdGuard", ["94.140.14.140"] = "AdGuard", ["94.140.14.141"] = "AdGuard",
        ["185.228.168.9"] = "CleanBrowsing", ["185.228.169.9"] = "CleanBrowsing", ["185.228.168.168"] = "CleanBrowsing", ["185.228.169.168"] = "CleanBrowsing",
        ["76.76.2.0"] = "Control D", ["76.76.10.0"] = "Control D", ["194.242.2.2"] = "Mullvad",
    };

    // NextDNS och IPv6-adresserna känns igen på nätet de ligger i.
    private static readonly (string Prefix, string Name)[] KnownPrefixes =
    [
        ("45.90.28.", "NextDNS"), ("45.90.30.", "NextDNS"), ("2a07:a8c", "NextDNS"), ("2606:4700:4700:", "Cloudflare"), ("2001:4860:4860:", "Google"),
        ("2620:fe:", "Quad9"), ("2620:119:", "OpenDNS"), ("2a10:50c0:", "AdGuard"), ("2a07:e340:", "Mullvad"), ("2606:1a40:", "Control D"),
    ];

    public static string? DnsName(IPAddress a)
    {
        var s = a.ToString();
        return KnownDns.GetValueOrDefault(s) ?? KnownPrefixes.FirstOrDefault(p => s.StartsWith(p.Prefix, StringComparison.OrdinalIgnoreCase)).Name;
    }

    /// <summary>Adresser i hemnätet, på datorn själv eller hos operatören (inte ute på internet).</summary>
    public static bool IsLocal(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        var b = a.GetAddressBytes();
        if (a.AddressFamily == AddressFamily.InterNetworkV6) return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6Multicast || (b[0] & 0xFE) == 0xFC || a.Equals(IPAddress.IPv6Any);
        return b[0] is 0 or 10 or >= 224 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
               || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    // Windows-program som skadlig kod lånar. De har normalt ingen anledning att själva vara anslutna till internet.
    private static readonly HashSet<string> NeverOnline = new(StringComparer.OrdinalIgnoreCase) { "mshta", "regsvr32", "wscript", "cscript", "notepad", "calc" };
    private static readonly HashSet<string> RarelyOnline = new(StringComparer.OrdinalIgnoreCase) { "powershell", "pwsh", "cmd", "rundll32", "certutil", "bitsadmin", "msbuild", "installutil" };
    private static readonly HashSet<int> MiningPorts = [3333, 4444, 5555, 14433, 14444, 45560, 45700];
    private static readonly Dictionary<int, string> AttackPorts = new() { [23] = "Telnet", [445] = "SMB", [3389] = "RDP" };
    private const int SpreadLimit = 10;

    public static IReadOnlyList<ThreatFinding> Traffic(IReadOnlyList<TcpConnection> connections, IReadOnlyList<ProcDetail> procs,
        IReadOnlyList<string> userFolders, string? ownDir, Func<string, SignatureState> signature)
    {
        var found = new List<ThreatFinding>();
        var byPid = procs.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        static bool Under(string path, string? dir) => !string.IsNullOrEmpty(dir) && path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        foreach (var g in connections.Where(c => !IsLocal(c.Remote)).GroupBy(c => c.Pid))
        {
            if (!byPid.TryGetValue(g.Key, out var p) || (p.Path is not null && Under(p.Path, ownDir))) continue;
            var name = Path.GetFileNameWithoutExtension(p.Name);
            var first = g.First();
            var to = $"{first.Remote} (port {first.RemotePort})";
            foreach (var (port, what) in AttackPorts)
            {
                var targets = g.Where(c => c.RemotePort == port).Select(c => c.Remote).Distinct().Count();
                if (targets >= SpreadLimit)
                {
                    found.Add(new(true, L.T($"{name} ansluter till {targets} främmande datorer samtidigt via {what}. Så beter sig en mask som sprider sig.", $"{name} connects to {targets} unknown computers at once via {what}. That is how a spreading worm behaves.")));
                }
            }
            if (NeverOnline.Contains(name)) found.Add(new(true, L.T($"{name} är ansluten till {to}. Det Windows-programmet ska normalt inte prata med internet.", $"{name} is connected to {to}. That Windows program should not normally talk to the internet.")));
            else if (RarelyOnline.Contains(name)) found.Add(new(false, L.T($"{name} är ansluten till {to}. Normalt om du själv kör ett skript eller en installation.", $"{name} is connected to {to}. Normal if you are running a script or an installation yourself.")));
            else if (p.Path is { } path)
            {
                var mining = g.FirstOrDefault(c => MiningPorts.Contains(c.RemotePort));
                var fromUserFolder = userFolders.Any(f => Under(path, f));
                if ((mining is null && !fromUserFolder) || signature(path) is not (SignatureState.Unsigned or SignatureState.Invalid) || Under(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) continue;
                found.Add(mining is not null
                    ? new(false, L.T($"{path} saknar signatur och är ansluten till {mining.Remote} på port {mining.RemotePort}, som ofta används för kryptominering.", $"{path} is unsigned and connected to {mining.Remote} on port {mining.RemotePort}, which is often used for crypto mining."))
                    : new(false, L.T($"{path} saknar signatur, ligger i en ovanlig mapp och är ansluten till {to}.", $"{path} is unsigned, sits in an unusual folder and is connected to {to}.")));
            }
        }
        return found.DistinctBy(f => f.Text).OrderByDescending(f => f.Strong).ToList();
    }

    /// <summary>Portar som aldrig bör vara öppna mot internet hemma.</summary>
    public static string? RiskyPort(int port) => port switch
    {
        21 => "FTP",
        22 => "SSH",
        23 => "Telnet",
        135 or 139 or 445 => L.T("Windows fildelning", "Windows file sharing"),
        1433 or 3306 or 5432 or 6379 or 27017 => L.T("databas", "database"),
        3389 => L.T("Fjärrskrivbord", "Remote Desktop"),
        5900 or 5901 => "VNC",
        _ => null,
    };
}

public sealed class RemoteAccessCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public RemoteAccessCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "remote-access";
    public override string Category => Categories.Exposure;
    public override string Title => L.T("Kvarglömd fjärråtkomst", "Forgotten remote access");

    private static string Explanation => L.T(
        "Program för fjärrhjälp låter någon annan se och styra datorn. De är bra när du själv bett om hjälp, men blir ofta kvar efteråt. Bedragare som ringer och utger sig för att vara support installerar gärna samma program.",
        "Remote help programs let someone else see and control the PC. They are fine when you asked for help yourself, but are often left behind. Scammers who call and pretend to be support like to install the same programs.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var auto = new SortedSet<string>();
        var running = new SortedSet<string>();
        void Add(SortedSet<string> set, string text) { if (ExposureRules.RemoteTool(text) is { } n) set.Add(n); }
        foreach (var s in _ctx.Wmi.Query("SELECT Name, DisplayName, StartMode, State FROM Win32_Service"))
        {
            var text = s.Str("Name") + " " + s.Str("DisplayName");
            if (s.Str("StartMode") == "Auto") Add(auto, text);
            else if (s.Str("State") == "Running") Add(running, text);
        }
        foreach (var e in StartupReader.Read(_ctx).Where(e => e.Enabled)) Add(auto, e.Name + " " + e.Command);
        foreach (var p in _ctx.Processes.GetProcesses()) Add(running, p.Name);
        running.ExceptWith(auto);
        if (_ctx.Registry.GetValue(RegHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections") is 0) auto.Add(L.T("Fjärrskrivbord i Windows", "Windows Remote Desktop"));

        if (auto.Count + running.Count == 0) return Task.FromResult(Ok(L.T("Inga kända program för fjärrstyrning hittades.", "No known remote control programs were found."), Explanation));
        var measured = string.Join("\n", auto.Select(n => n + L.T(": startar med datorn", ": starts with the PC")).Concat(running.Select(n => n + L.T(": körs just nu", ": running right now"))));
        var names = string.Join(", ", auto.Concat(running));
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, auto.Count > 0 ? Severity.Medium : Severity.Low,
            auto.Count > 0 ? L.T($"Datorn kan fjärrstyras och det startar automatiskt: {names}.", $"The PC can be remote controlled, and this starts automatically: {names}.") : L.T($"Program för fjärrstyrning körs: {names}.", $"Remote control programs are running: {names}."),
            Explanation, measured, null,
            [
                L.T("Använder du programmet själv behöver du inte göra något. Kontrollera gärna att det har ett starkt lösenord och tvåstegsinloggning.", "If you use the program yourself you don't need to do anything. Do check that it has a strong password and two-step sign-in."),
                L.T("Annars: öppna Installerade appar och avinstallera det. Fjärrskrivbord stängs av under Inställningar → System → Fjärrskrivbord.", "Otherwise: open Installed apps and uninstall it. Remote Desktop is turned off under Settings → System → Remote Desktop."),
                L.T("Installerades det när någon ringde dig: koppla från internet, avinstallera, och byt lösenord till bank och e-post från en annan enhet.", "If it was installed when someone called you: disconnect from the internet, uninstall it, and change your bank and email passwords from another device."),
            ]));
    }
}

public sealed class DnsServersCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public DnsServersCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "dns-servers";
    public override string Category => Categories.Exposure;
    public override string Title => L.T("Vem svarar på dina adresser? (DNS)", "Who answers your addresses? (DNS)");

    private static string Explanation => L.T(
        "DNS är internets telefonbok: den talar om vart en webbadress leder. Har någon bytt DNS kan du skickas till falska sidor utan att något virus finns på datorn. Testet \"Är datorn öppen utåt?\" under Nätverkstest kontrollerar dessutom att svaren är äkta.",
        "DNS is the phone book of the internet: it tells where a web address leads. If someone has changed your DNS, you can be sent to fake sites without any virus on the PC. The test \"Is the PC exposed?\" under Network test also checks that the answers are genuine.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct) => Task.FromResult(Evaluate(_ctx.Network.GetDnsServers()));

    internal CheckResult Evaluate(IReadOnlyList<DnsServer> servers)
    {
        if (servers.Count == 0) return Unknown(L.T("Ingen DNS-server kunde läsas.", "No DNS server could be read."));
        static string Who(DnsServer s) => ExposureRules.IsLocal(s.Address) ? L.T("i ditt hemnätverk, oftast routern", "in your home network, usually the router")
            : ExposureRules.DnsName(s.Address) ?? (s.Manual ? L.T("okänd, inskriven på datorn", "unknown, entered on the PC") : L.T("utdelad av routern, troligen din internetleverantör", "handed out by the router, probably your internet provider"));
        var measured = string.Join("\n", servers.Select(s => $"{s.Address}: {Who(s)}").Distinct());
        var odd = servers.Where(s => s.Manual && !ExposureRules.IsLocal(s.Address) && ExposureRules.DnsName(s.Address) is null).ToList();
        if (odd.Count == 0) return Ok(L.T("Inga okända DNS-servrar är inskrivna på datorn.", "No unknown DNS servers are entered on the PC."), Explanation, measured);
        return Result(CheckStatus.ImprovementPossible, Severity.Medium,
            L.T($"En okänd DNS-server är inskriven på datorn: {odd[0].Address}.", $"An unknown DNS server is entered on the PC: {odd[0].Address}."), Explanation, measured, L.T("Automatisk, eller en känd tjänst", "Automatic, or a known service"),
            [
                L.T("Har du själv, en VPN eller din arbetsgivare ställt in den är allt som det ska.", "If you, a VPN or your employer set it, all is well."),
                L.T("Annars: öppna Inställningar → Nätverk och internet → din anslutning → DNS-servertilldelning → Redigera → Automatisk.", "Otherwise: open Settings → Network & internet → your connection → DNS server assignment → Edit → Automatic."),
                L.T("Kör sedan en genomsökning i Windows-säkerhet.", "Then run a scan in Windows Security."),
            ]);
    }
}

public sealed class WifiSecurityCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public WifiSecurityCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "wifi-security";
    public override string Category => Categories.Exposure;
    public override string Title => L.T("Wi-Fi-kryptering", "Wi-Fi encryption");

    private static string Explanation => L.T(
        "Krypteringen hindrar grannar och förbipasserande från att avlyssna eller använda ditt nätverk. WEP går att knäcka på några minuter och gamla WPA/TKIP är också osäkert. WPA2 med AES eller WPA3 är bra.",
        "The encryption keeps neighbours and passers-by from listening in on or using your network. WEP can be cracked in minutes and old WPA/TKIP is also unsafe. WPA2 with AES or WPA3 is good.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct) => Task.FromResult(Evaluate(_ctx.Network.GetWifiSecurity()));

    internal CheckResult Evaluate(WifiSecurityInfo w)
    {
        if (w.Current is null && w.Saved.Count == 0) return NotApplicable(L.T("Wi-Fi används inte.", "Wi-Fi is not used."));
        static string Kind(WifiEncryption e) => e switch
        {
            WifiEncryption.Open => L.T("ingen kryptering", "no encryption"),
            WifiEncryption.Wep => L.T("WEP (osäker)", "WEP (unsafe)"),
            WifiEncryption.OldWpa => L.T("gammal WPA/TKIP (osäker)", "old WPA/TKIP (unsafe)"),
            WifiEncryption.Good => L.T("bra kryptering", "good encryption"),
            _ => L.T("okänd kryptering", "unknown encryption"),
        };
        static bool Weak(WifiNetwork n) => n.Encryption is WifiEncryption.Open or WifiEncryption.Wep or WifiEncryption.OldWpa;
        var expected = L.T("WPA2 (AES) eller WPA3", "WPA2 (AES) or WPA3");
        var saved = w.Saved.Where(n => Weak(n) && n.AutoConnect && n.Name != w.Current?.Name).ToList();
        var rows = new List<string>();
        if (w.Current is { } c) rows.Add(L.T($"{c.Name} (ansluten): {Kind(c.Encryption)}", $"{c.Name} (connected): {Kind(c.Encryption)}"));
        rows.AddRange(saved.Take(10).Select(n => L.T($"{n.Name} (ansluts automatiskt): {Kind(n.Encryption)}", $"{n.Name} (connects automatically): {Kind(n.Encryption)}")));
        var measured = rows.Count > 0 ? string.Join("\n", rows) : null;

        if (w.Current is { Encryption: WifiEncryption.Wep or WifiEncryption.OldWpa } bad)
        {
            return Result(CheckStatus.Problem, Severity.High, L.T($"{bad.Name} har dålig kryptering: {Kind(bad.Encryption)}.", $"{bad.Name} has poor encryption: {Kind(bad.Encryption)}."), Explanation, measured, expected,
            [
                L.T("Är det ditt eget nätverk: logga in på routern (adressen står ofta på en etikett) och öppna inställningarna för Wi-Fi.", "If it is your own network: sign in to the router (the address is often on a label) and open the Wi-Fi settings."),
                L.T("Välj WPA3 eller WPA2 (AES) som säkerhet och sätt ett nytt, långt lösenord.", "Choose WPA3 or WPA2 (AES) as security and set a new, long password."),
                L.T("Finns inte valet: uppdatera routern, eller byt den. Din internetleverantör kan ofta hjälpa till.", "If that choice is missing: update the router, or replace it. Your internet provider can often help."),
            ]);
        }
        if (w.Current is { Encryption: WifiEncryption.Open } open)
        {
            return Result(CheckStatus.ImprovementPossible, Severity.Medium, L.T($"{open.Name} är helt utan kryptering.", $"{open.Name} has no encryption at all."), Explanation, measured, expected,
            [
                L.T("Är det ditt eget nätverk: slå på WPA2 eller WPA3 med ett långt lösenord i routern.", "If it is your own network: turn on WPA2 or WPA3 with a long password in the router."),
                L.T("Är det ett kafé, hotell eller liknande: undvik känsliga saker, eller använd mobilens internetdelning.", "If it is a café, hotel or similar: avoid sensitive things, or use your phone's hotspot."),
            ]);
        }
        if (saved.Count > 0)
        {
            return Result(CheckStatus.ImprovementPossible, Severity.Low, L.T($"Datorn ansluter automatiskt till {saved.Count} sparade nätverk med dålig eller ingen kryptering.", $"The PC connects automatically to {saved.Count} saved networks with poor or no encryption."),
                Explanation + L.T(" Vem som helst kan sätta upp ett nätverk med samma namn, och då ansluter datorn utan att fråga.", " Anyone can set up a network with the same name, and the PC then connects without asking."), measured, expected,
            [
                L.T("Öppna Inställningar → Nätverk och internet → Wi-Fi → Hantera kända nätverk.", "Open Settings → Network & internet → Wi-Fi → Manage known networks."),
                L.T("Välj \"Glöm\" på nätverken du inte använder längre.", "Choose \"Forget\" for the networks you no longer use."),
            ]);
        }
        if (w.Current is { Encryption: WifiEncryption.Good }) return Ok(L.T("Nätverket har bra kryptering.", "The network has good encryption."), Explanation, measured, expected);
        return w.Current is null
            ? Ok(L.T("Inga sparade nätverk med dålig kryptering ansluts automatiskt.", "No saved networks with poor encryption connect automatically."), Explanation, measured, expected)
            : Unknown(L.T("Krypteringen på nätverket kunde inte avgöras.", "The network's encryption could not be determined."));
    }
}

/// <summary>Frågar routern om öppna portar och kontrollerar att välkända sajter är äkta. Startas av användaren.</summary>
public sealed class ExposureTestCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public ExposureTestCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "exposure-test";
    public override string Category => Categories.Exposure;
    public override string Title => L.T("Är datorn öppen utåt?", "Is the PC exposed?");
    public override bool RequiresUserStart => true;

    public static readonly string[] Sites = ["www.google.com", "login.microsoftonline.com", "www.paypal.com", "store.steampowered.com"];

    private static string Explanation => L.T(
        "Program och prylar kan be routern öppna portar mot internet utan att du märker det (UPnP). Testet frågar routern vilka som är öppna, och kontrollerar att fyra välkända sajter visar äkta certifikat – annars kan någon ha ändrat DNS i routern. Inget ändras. Portar som öppnats för hand i routern syns inte här.",
        "Programs and gadgets can ask the router to open ports to the internet without you noticing (UPnP). The test asks the router which ones are open, and checks that four well-known sites show genuine certificates – otherwise someone may have changed the DNS in the router. Nothing is changed. Ports opened by hand in the router are not shown here.");

    protected override async Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        if (_ctx.Router is not { } router) return Unknown(L.T("Testet kunde inte köras.", "The test could not be run."));
        var ports = router.GetOpenPortsAsync(ct);
        var trust = await Task.WhenAll(Sites.Select(s => router.CheckSiteAsync(s, ct))).ConfigureAwait(false);
        return Evaluate(await ports.ConfigureAwait(false), Sites.Zip(trust).ToList());
    }

    internal CheckResult Evaluate(RouterPorts ports, IReadOnlyList<(string Site, SiteTrust Trust)> sites)
    {
        var fake = sites.Where(s => s.Trust == SiteTrust.Fake).Select(s => s.Site).ToList();
        var answered = sites.Count(s => s.Trust != SiteTrust.NoAnswer);
        string Row(PortMapping p) => L.T($"Port {p.ExternalPort} ({p.Protocol}) → ", $"Port {p.ExternalPort} ({p.Protocol}) → ")
            + (p.Client == ports.LocalAddress?.ToString() ? L.T("den här datorn", "this PC") : p.Client) + (p.Description.Length > 0 ? $" · {p.Description}" : "");
        string? Risk(PortMapping p) => ExposureRules.RiskyPort(p.InternalPort) ?? ExposureRules.RiskyPort(p.ExternalPort);

        var rows = new List<string>
        {
            answered == 0 ? L.T("Webbplatser: inget svar", "Websites: no answer")
                : fake.Count > 0 ? L.T("Falskt certifikat: ", "Fake certificate: ") + string.Join(", ", fake)
                : L.T($"Webbplatser: {answered} av {sites.Count} äkta", $"Websites: {answered} of {sites.Count} genuine"),
            !ports.Answered ? L.T("Routern svarade inte på UPnP", "The router did not answer UPnP") : L.T($"Öppna portar via UPnP: {ports.Open.Count}", $"Ports opened via UPnP: {ports.Open.Count}"),
        };
        rows.AddRange(ports.Open.Take(20).Select(Row));
        var measured = string.Join("\n", rows);

        if (fake.Count > 0)
        {
            return Result(CheckStatus.Problem, Severity.High, L.T($"{fake[0]} visar ett falskt certifikat. Logga inte in någonstans på det här nätverket.", $"{fake[0]} shows a fake certificate. Do not sign in anywhere on this network."), Explanation, measured, null,
            [
                L.T("På hotell, kaféer och liknande: öppna webbläsaren och godkänn nätverkets inloggningssida, och kör testet igen. Kontrollera också att datorns klocka går rätt.", "At hotels, cafés and similar: open the browser, accept the network's sign-in page and run the test again. Also check that the PC's clock is right."),
                L.T("Hemma: logga in på routern, byt dess lösenord och ställ DNS på automatisk. Är du osäker, återställ routern eller ring din internetleverantör.", "At home: sign in to the router, change its password and set DNS to automatic. If you are unsure, reset the router or call your internet provider."),
                L.T("Kör sedan en genomsökning i Windows-säkerhet.", "Then run a scan in Windows Security."),
            ]);
        }
        string[] portSteps =
        [
            L.T("Känner du igen programmet eller enheten och använder det, t.ex. ett spel eller en spelkonsol, är det oftast som det ska.", "If you recognise the program or device and use it, e.g. a game or a console, it is usually fine."),
            L.T("Annars: logga in på routern och ta bort porten, eller stäng av UPnP. Vissa spel kan då få sämre röstchatt eller svårare att hitta motspelare.", "Otherwise: sign in to the router and remove the port, or turn off UPnP. Some games may then get worse voice chat or find it harder to match players."),
        ];
        if (ports.Open.FirstOrDefault(p => Risk(p) is not null) is { } risky)
        {
            return Result(CheckStatus.Problem, Severity.High, L.T($"{Risk(risky)} är öppet mot internet (port {risky.ExternalPort}).", $"{Risk(risky)} is open to the internet (port {risky.ExternalPort})."), Explanation, measured, null, portSteps);
        }
        if (ports.Open.Count > 0)
        {
            return Result(CheckStatus.ImprovementPossible, Severity.Low, L.T($"{ports.Open.Count} portar är öppna i routern. Känner du igen dem?", $"{ports.Open.Count} ports are open in the router. Do you recognise them?"), Explanation, measured, null, portSteps);
        }
        if (answered == 0) return Unknown(L.T("Inget svar från internet, så testet kunde inte slutföras.", "No answer from the internet, so the test could not be completed."));
        return Ok(ports.Answered ? L.T("Inga portar är öppna via UPnP, och sajterna är äkta.", "No ports are open via UPnP, and the sites are genuine.")
            : L.T("Sajterna är äkta. Routern svarar inte på UPnP, vilket oftast betyder att det är avstängt.", "The sites are genuine. The router does not answer UPnP, which usually means it is turned off."), Explanation, measured);
    }
}

public sealed class TrafficCheck : ThreatCheckBase
{
    public TrafficCheck(SystemContext ctx) : base(ctx) { }

    public override string Id => "threat-traffic";
    public override string Title => L.T("Misstänkt datatrafik", "Suspicious traffic");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var procs = Ctx.Inspector.Snapshot();
        if (procs.Count == 0) return Task.FromResult(NotApplicable(L.T("Processerna kunde inte läsas.", "The processes could not be read.")));
        var folders = new[] { Ctx.Env("TEMP"), Ctx.Env("APPDATA"), Ctx.Env("PUBLIC"), Ctx.Env("USERPROFILE") is { } u ? Path.Combine(u, "Downloads") : null, Path.Combine(WindowsDir, "Temp") }
            .OfType<string>().Where(f => f.Length > 0).ToList();
        var found = ExposureRules.Traffic(Ctx.Network.GetConnections(), procs, folders, AppContext.BaseDirectory, Ctx.Inspector.Signature);
        return Task.FromResult(FromFindings(found,
            L.T("Inget program har misstänkta anslutningar just nu.", "No program has suspicious connections right now."),
            L.T("Skadlig kod behöver oftast prata med någon på internet. Kontrollen tittar på vilka program som är anslutna just nu, inte på vad som skickas. Vilket land en server ligger i säger sällan något, så det larmas det inte om.",
                "Malware usually needs to talk to someone on the internet. The check looks at which programs are connected right now, not at what is sent. Which country a server is in rarely means anything, so that does not raise an alarm."),
            L.T("Ett program har en anslutning som det normalt inte ska ha.", "A program has a connection it should not normally have."),
            L.T("Ett program har en ovanlig anslutning. Känner du igen det är allt som det ska.", "A program has an unusual connection. If you recognise it, all is well.")));
    }
}
