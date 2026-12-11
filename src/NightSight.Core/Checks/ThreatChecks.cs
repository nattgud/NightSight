using NightSight.Core.Models;
using NightSight.Core.Platform;

namespace NightSight.Core.Checks;

/// <summary>
/// Ett fynd. Strong = tydligt tecken på skadlig kod (visas som problem).
/// Strong = false = värt att granska, men har ofta en vanlig förklaring (visas aldrig som larm).
/// </summary>
public sealed record ThreatFinding(bool Strong, string Text);

/// <summary>
/// Vanliga sätt som skadlig kod gömmer sig på. Allt här läser bara – NightSight stoppar, flyttar eller tar aldrig bort något.
/// Reglerna är medvetet snäva för att inte ge falsklarm: osäkra fall blir "granska", aldrig "problem".
/// </summary>
public static class ThreatRules
{
    private sealed record SysProc(string Name, string[] Dirs, bool Single = false, string? Parent = null);

    // Dirs är relativa till Windows-mappen ("" = själva Windows-mappen).
    private static readonly SysProc[] SystemProcesses =
    {
        new("svchost", ["System32", "SysWOW64"], Parent: "services.exe"),
        new("lsass", ["System32"], Single: true, Parent: "wininit.exe"),
        new("services", ["System32"], Single: true, Parent: "wininit.exe"),
        new("wininit", ["System32"], Single: true),
        new("csrss", ["System32"]),
        new("smss", ["System32"]),
        new("winlogon", ["System32"]),
        new("explorer", ["", "SysWOW64"]),
        new("spoolsv", ["System32"]),
        new("taskhostw", ["System32"]),
        new("dwm", ["System32"]),
        new("conhost", ["System32"]),
        new("sihost", ["System32"]),
        new("ctfmon", ["System32", "SysWOW64"]),
        new("runtimebroker", ["System32"]),
        new("dllhost", ["System32", "SysWOW64"]),
        new("rundll32", ["System32", "SysWOW64"]),
        new("lsaiso", ["System32"]),
        new("fontdrvhost", ["System32"]),
        new("wmiprvse", [@"System32\wbem", @"SysWOW64\wbem"]),
        new("searchindexer", ["System32"]),
        new("taskmgr", ["System32", "SysWOW64"]),
        new("smartscreen", ["System32"]),
        new("audiodg", ["System32"]),
        new("userinit", ["System32"]),
    };

    private static string Base(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        return n.EndsWith(".exe", StringComparison.Ordinal) ? n[..^4] : n;
    }

    private static bool InDir(string? path, string dir) =>
        path is not null && string.Equals(Path.GetDirectoryName(path)?.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static bool Under(string? path, string? dir) =>
        path is not null && !string.IsNullOrEmpty(dir) && path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Program som utger sig för att vara en del av Windows.</summary>
    public static IReadOnlyList<ThreatFinding> Processes(IReadOnlyList<ProcDetail> procs, string windowsDir, IReadOnlyList<string> programDirs, Func<string, SignatureState> signature)
    {
        var found = new List<ThreatFinding>();
        var byPid = procs.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        var sys = SystemProcesses.ToDictionary(s => s.Name);

        foreach (var p in procs)
        {
            var name = Base(p.Name);
            if (sys.TryGetValue(name, out var rule))
            {
                // 1. Ett Windows-namn som körs från fel mapp.
                if (p.Path is { } path && !rule.Dirs.Any(d => InDir(path, d.Length == 0 ? windowsDir : Path.Combine(windowsDir, d))))
                {
                    var sig = signature(path);
                    var strong = sig is SignatureState.Unsigned or SignatureState.Invalid;
                    found.Add(new ThreatFinding(strong, L.T(
                        $"{p.Name} (process {p.Pid}) heter som en del av Windows men körs från {path}." + (strong ? " Den saknar giltig signatur." : ""),
                        $"{p.Name} (process {p.Pid}) has the name of a Windows component but runs from {path}." + (strong ? " It has no valid signature." : ""))));
                }

                // 2. Fel förälder. Bara om föräldern fortfarande finns, startade före och själv ligger utanför Windows-mappen
                //    (processnummer återanvänds, så en avslutad förälder säger inget).
                if (rule.Parent is { } parentName && byPid.TryGetValue(p.ParentPid, out var parent)
                    && !string.Equals(parent.Name, parentName, StringComparison.OrdinalIgnoreCase)
                    && parent.Path is { } parentPath && !Under(parentPath, windowsDir)
                    && p.Started is { } cs && parent.Started is { } ps && ps <= cs)
                {
                    found.Add(new ThreatFinding(true, L.T(
                        $"{p.Name} (process {p.Pid}) startades av {parentPath}. Windows startar den alltid själv via {parentName}.",
                        $"{p.Name} (process {p.Pid}) was started by {parentPath}. Windows always starts it itself via {parentName}.")));
                }
                continue;
            }

            // 3. Förväxlingsbara namn (t.ex. svch0st, scvhost) utanför Windows- och programmapparna och utan giltig signatur.
            if (p.Path is { } lp && !Under(lp, windowsDir) && !programDirs.Any(d => Under(lp, d)) && Lookalike(name) is { } original)
            {
                var sig = signature(lp);
                if (sig is SignatureState.Unsigned or SignatureState.Invalid)
                {
                    found.Add(new ThreatFinding(true, L.T(
                        $"{p.Name} (process {p.Pid}) har ett namn som liknar Windows {original}.exe och saknar giltig signatur: {lp}",
                        $"{p.Name} (process {p.Pid}) has a name similar to Windows {original}.exe and no valid signature: {lp}")));
                }
            }
        }

        // 4. Processer som bara ska finnas en gång.
        foreach (var rule in SystemProcesses.Where(r => r.Single))
        {
            var same = procs.Where(p => Base(p.Name) == rule.Name).ToList();
            if (same.Count > 1)
            {
                found.Add(new ThreatFinding(true, L.T(
                    $"{rule.Name}.exe körs {same.Count} gånger (process {string.Join(", ", same.Select(x => x.Pid))}). Den ska bara finnas en gång.",
                    $"{rule.Name}.exe runs {same.Count} times (process {string.Join(", ", same.Select(x => x.Pid))}). There should only be one.")));
            }
        }
        return Distinct(found);
    }

    /// <summary>Namnet på Windows-processen som namnet liknar (ett tecken fel, omkastat eller utbytt mot en lik siffra), annars null.</summary>
    internal static string? Lookalike(string name)
    {
        var n = Base(name);
        if (SystemProcesses.Any(s => s.Name == n)) return null;
        var swapped = n.Replace('0', 'o').Replace('1', 'l').Replace('3', 'e').Replace('5', 's').Replace("rn", "m").Replace("vv", "w");
        foreach (var s in SystemProcesses)
        {
            if (swapped == s.Name) return s.Name;
            if (TypoTargets.Contains(s.Name) && Distance(n, s.Name) == 1) return s.Name;
        }
        return null;
    }

    // Namn som skadlig kod ofta härmar med ett tecken fel. Vanliga ord som "services" är med flit inte med (t.ex. ett program som heter service.exe).
    private static readonly HashSet<string> TypoTargets = ["svchost", "winlogon", "wininit", "spoolsv", "dllhost", "rundll32", "explorer", "conhost", "taskhostw", "smartscreen", "csrss", "lsass"];

    /// <summary>Damerau–Levenshtein (med omkastade grannar), avbryts tidigt över 2.</summary>
    internal static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 2) return 3;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[a.Length, b.Length];
    }

    private static readonly string[] ScriptExtensions = [".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".bat", ".cmd", ".ps1", ".scr", ".pif"];

    /// <summary>Autostarter som pekar på tillfälliga mappar, skriptmotorer eller dolda PowerShell-kommandon.</summary>
    public static IReadOnlyList<ThreatFinding> Autostarts(IEnumerable<(string Name, string Command, string Where)> entries, IEnumerable<string> startupFolderFiles)
    {
        var found = new List<ThreatFinding>();
        foreach (var (name, command, where) in entries)
        {
            if (string.IsNullOrWhiteSpace(command)) continue;
            var c = command.ToLowerInvariant();
            var exe = Base(Path.GetFileName(FirstToken(command)));
            string? strong = null, weak = null;

            if (exe is "wscript" or "cscript" or "mshta")
            {
                strong = L.T("startar ett skript via " + exe, "starts a script via " + exe);
            }
            else if (exe is "powershell" or "pwsh")
            {
                if (c.Contains(" -enc") || c.Contains(" -e ") || c.Contains("frombase64string")
                    || c.Contains("downloadstring") || c.Contains("invoke-webrequest") || System.Text.RegularExpressions.Regex.IsMatch(c, @"\b(iex|irm|invoke-expression)\b"))
                {
                    strong = L.T("kör ett dolt eller nedladdat PowerShell-kommando", "runs a hidden or downloaded PowerShell command");
                }
                else if (c.Contains("hidden"))
                {
                    weak = L.T("kör PowerShell i ett dolt fönster", "runs PowerShell in a hidden window");
                }
            }
            else if (exe is "cmd" && (c.Contains("powershell") || c.Contains("mshta") || c.Contains("wscript")))
            {
                strong = L.T("startar ett skript via kommandotolken", "starts a script via the command prompt");
            }
            else if (exe is "rundll32" && (c.Contains(@"\appdata\") || c.Contains(@"\temp\") || c.Contains(@"\programdata\") || c.Contains(@"\users\public\")))
            {
                weak = L.T("laddar en programfil från en användarmapp via rundll32", "loads a program file from a user folder via rundll32");
            }

            if (strong is null && (c.Contains(@"\appdata\local\temp\") || c.Contains(@"\windows\temp\") || c.Contains("%temp%") || c.Contains("%tmp%")))
            {
                strong = L.T("startar något från en mapp för tillfälliga filer", "starts something from a temporary files folder");
            }

            if (strong is not null) found.Add(new ThreatFinding(true, $"\"{name}\" ({where}) {strong}: {Short(command)}"));
            else if (weak is not null) found.Add(new ThreatFinding(false, $"\"{name}\" ({where}) {weak}: {Short(command)}"));
        }

        foreach (var file in startupFolderFiles)
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ScriptExtensions.Contains(ext))
            {
                found.Add(new ThreatFinding(true, L.T($"Ett skript ligger direkt i Autostart-mappen: {file}", $"A script sits directly in the Startup folder: {file}")));
            }
            else if (ext == ".exe")
            {
                found.Add(new ThreatFinding(false, L.T($"Ett program ligger direkt i Autostart-mappen (vanligtvis ligger där bara genvägar): {file}", $"A program sits directly in the Startup folder (usually there are only shortcuts): {file}")));
            }
        }
        return Distinct(found);
    }

    /// <summary>Kapade inloggnings- och hjälpmedelsinställningar.</summary>
    public static IReadOnlyList<ThreatFinding> Hijacks(string? shell, string? userShell, string? userinit, IReadOnlyDictionary<string, string> debuggers)
    {
        var found = new List<ThreatFinding>();
        if (shell is { Length: > 0 } && !string.Equals(shell.Trim(), "explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            found.Add(new ThreatFinding(true, L.T($"Windows skrivbordsskal är ändrat till \"{Short(shell)}\" (ska vara explorer.exe).", $"The Windows desktop shell is changed to \"{Short(shell)}\" (should be explorer.exe).")));
        }
        if (userShell is { Length: > 0 } && !string.Equals(userShell.Trim(), "explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            found.Add(new ThreatFinding(true, L.T($"Ditt konto startar \"{Short(userShell)}\" i stället för skrivbordet.", $"Your account starts \"{Short(userShell)}\" instead of the desktop.")));
        }
        if (userinit is { Length: > 0 })
        {
            var parts = userinit.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Any(p => !p.EndsWith(@"\system32\userinit.exe", StringComparison.OrdinalIgnoreCase) && !p.Equals("userinit.exe", StringComparison.OrdinalIgnoreCase)))
            {
                found.Add(new ThreatFinding(true, L.T($"Något extra startas vid varje inloggning: \"{Short(userinit)}\".", $"Something extra starts at every sign-in: \"{Short(userinit)}\".")));
            }
        }
        foreach (var (exe, debugger) in debuggers)
        {
            var accessibility = exe.ToLowerInvariant() is "sethc.exe" or "utilman.exe" or "osk.exe" or "magnify.exe" or "narrator.exe" or "displayswitch.exe" or "atbroker.exe";
            found.Add(accessibility
                ? new ThreatFinding(true, L.T($"Hjälpmedlet {exe} är omdirigerat till \"{Short(debugger)}\" – ett känt sätt att ta sig förbi inloggningen.", $"The accessibility tool {exe} is redirected to \"{Short(debugger)}\" – a known way to bypass sign-in."))
                : new ThreatFinding(false, L.T($"{exe} startar \"{Short(debugger)}\" i stället (vanligt med t.ex. Process Explorer).", $"{exe} starts \"{Short(debugger)}\" instead (common with e.g. Process Explorer).")));
        }
        return found;
    }

    private static readonly string[] ImportantDomains =
    [
        "microsoft.com", "windowsupdate.com", "windows.com", "live.com", "office.com", "google.", "bing.com", "youtube.com", "facebook.com",
        "steampowered.com", "steamcommunity.com", "epicgames.com", "paypal.", "klarna.", "swedbank.", "seb.se", "handelsbanken.", "nordea.", "bankid", "discord.",
    ];

    /// <summary>Omdirigeringar i hosts-filen och proxyinställningar.</summary>
    public static IReadOnlyList<ThreatFinding> Redirects(string? hosts, bool proxyEnabled, string? proxyServer, string? autoConfigUrl)
    {
        var found = new List<ThreatFinding>();
        foreach (var raw in (hosts ?? "").Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var ip = parts[0];
            foreach (var host in parts.Skip(1))
            {
                if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) continue;
                if (ip is "0.0.0.0" or "127.0.0.1" or "::1" or "::" || ip.StartsWith("127.", StringComparison.Ordinal))
                {
                    continue; // blockering (reklam- och spårningsfilter) är ofarligt
                }
                var important = ImportantDomains.Any(d => host.Contains(d, StringComparison.OrdinalIgnoreCase));
                var local = ip.StartsWith("192.168.", StringComparison.Ordinal) || ip.StartsWith("10.", StringComparison.Ordinal) || ip.StartsWith("172.", StringComparison.Ordinal)
                            || ip.StartsWith("169.254.", StringComparison.Ordinal) || ip.StartsWith("fe80:", StringComparison.OrdinalIgnoreCase) || ip.StartsWith("fd", StringComparison.OrdinalIgnoreCase);
                // Namn i det egna nätverket (t.ex. Docker, NAS, skrivare) är vanliga och ofarliga.
                if (!important && (local || !host.Contains('.'))) continue;
                found.Add(important && !local
                    ? new ThreatFinding(true, L.T($"hosts-filen skickar {host} till {ip} i stället för den riktiga sidan.", $"The hosts file sends {host} to {ip} instead of the real site."))
                    : new ThreatFinding(false, L.T($"hosts-filen skickar {host} till {ip}.", $"The hosts file sends {host} to {ip}.")));
            }
        }
        if (proxyEnabled && !string.IsNullOrWhiteSpace(proxyServer))
        {
            found.Add(new ThreatFinding(false, L.T($"All webbtrafik går via proxyn {Short(proxyServer)}.", $"All web traffic goes through the proxy {Short(proxyServer)}.")));
        }
        if (!string.IsNullOrWhiteSpace(autoConfigUrl))
        {
            found.Add(new ThreatFinding(false, L.T($"Ett proxyskript styr webbtrafiken: {Short(autoConfigUrl)}", $"A proxy script controls web traffic: {Short(autoConfigUrl)}")));
        }
        return Distinct(found);
    }

    /// <summary>Osignerade program som körs från mappar där nedladdade och tillfälliga filer hamnar.</summary>
    public static IReadOnlyList<ThreatFinding> Unsigned(IReadOnlyList<ProcDetail> procs, IReadOnlyList<string> userFolders, string? ownDir, Func<string, SignatureState> signature)
    {
        var found = new List<ThreatFinding>();
        foreach (var path in procs.Select(p => p.Path).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Under(path, ownDir) || !userFolders.Any(f => Under(path, f))) continue;
            var sig = signature(path);
            if (sig == SignatureState.Invalid)
            {
                found.Add(new ThreatFinding(true, L.T($"{path} har en ogiltig eller förfalskad signatur.", $"{path} has an invalid or forged signature.")));
            }
            else if (sig == SignatureState.Unsigned)
            {
                found.Add(new ThreatFinding(false, path));
            }
        }
        return found;
    }

    private static string FirstToken(string command)
    {
        var t = command.Trim();
        if (t.StartsWith('"'))
        {
            var end = t.IndexOf('"', 1);
            return end > 1 ? t[1..end] : t.Trim('"');
        }
        var exe = t.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return t[..(exe + 4)];
        var space = t.IndexOf(' ');
        return space > 0 ? t[..space] : t;
    }

    private static string Short(string s) => s.Length <= 160 ? s : s[..157] + "…";

    private static List<ThreatFinding> Distinct(List<ThreatFinding> list) =>
        list.GroupBy(f => f.Text).Select(g => g.First()).OrderByDescending(f => f.Strong).ToList();
}

/// <summary>Gemensamt för hot-kontrollerna: text och råd.</summary>
public abstract class ThreatCheckBase : CheckBase
{
    protected readonly SystemContext Ctx;
    protected ThreatCheckBase(SystemContext ctx) => Ctx = ctx;

    public override string Category => Categories.Threats;

    protected string WindowsDir => Ctx.Env("SystemRoot") ?? Ctx.Env("windir") ?? @"C:\Windows";

    protected static string NotAntivirus => L.T(
        " NightSight ändrar, stoppar eller tar aldrig bort något här och ersätter inte ett antivirusprogram – det letar efter vanliga tecken på att något gömmer sig.",
        " NightSight never changes, stops or removes anything here and does not replace an antivirus program – it looks for common signs that something is hiding.");

    protected static IReadOnlyList<string> ScanSteps =>
    [
        L.T("Öppna Windows-säkerhet → Skydd mot virus och hot → Genomsökningsalternativ.", "Open Windows Security → Virus & threat protection → Scan options."),
        L.T("Välj \"Microsoft Defender Offline-genomsökning\" och klicka \"Genomsök nu\". Datorn startar om och söker i cirka 15 minuter – spara ditt arbete först.", "Choose \"Microsoft Defender Offline scan\" and click \"Scan now\". The PC restarts and scans for about 15 minutes – save your work first."),
        L.T("Hittar Defender något: låt det åtgärdas och följ råden i Skyddshistoriken.", "If Defender finds something: let it be handled and follow the advice in Protection history."),
        L.T("Ta inte bort filer i C:\\Windows själv. Är du osäker – be någon kunnig om hjälp innan du ändrar något.", "Do not delete files in C:\\Windows yourself. If you are unsure – ask someone knowledgeable for help before changing anything."),
    ];

    protected CheckResult FromFindings(IReadOnlyList<ThreatFinding> found, string okSummary, string explanation, string strongSummary, string weakSummary,
        IReadOnlyList<string>? weakSteps = null)
    {
        if (found.Count == 0) return Ok(okSummary, explanation + NotAntivirus);
        var measured = string.Join("\n", found.Take(12).Select(f => (f.Strong ? "⚠ " : "› ") + f.Text)) + (found.Count > 12 ? L.T($"\n… och {found.Count - 12} till", $"\n… and {found.Count - 12} more") : "");
        if (found.Any(f => f.Strong))
        {
            return Result(CheckStatus.Problem, Severity.High, strongSummary, explanation + NotAntivirus, measured, null, ScanSteps);
        }
        return Result(CheckStatus.ImprovementPossible, Severity.Low, weakSummary, explanation + NotAntivirus, measured, null, weakSteps ?? ScanSteps);
    }
}

public sealed class MasqueradeCheck : ThreatCheckBase
{
    public MasqueradeCheck(SystemContext ctx) : base(ctx) { }

    public override string Id => "threat-masquerade";
    public override string Title => L.T("Program som utger sig för att vara Windows", "Programs posing as Windows");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var procs = Ctx.Inspector.Snapshot();
        if (procs.Count == 0) return Task.FromResult(NotApplicable(L.T("Processerna kunde inte läsas.", "The processes could not be read.")));
        var programDirs = new[] { Ctx.Env("ProgramFiles"), Ctx.Env("ProgramFiles(x86)"), Ctx.Env("ProgramW6432") }.OfType<string>().ToList();
        var found = ThreatRules.Processes(procs, WindowsDir, programDirs, Ctx.Inspector.Signature);
        return Task.FromResult(FromFindings(found,
            L.T($"Alla Windows-processer körs från rätt plats ({procs.Count} processer kontrollerade).", $"All Windows processes run from the right place ({procs.Count} processes checked)."),
            L.T("Skadlig kod döljer sig ofta genom att heta som en del av Windows, t.ex. svchost.exe, men ligga i en annan mapp, ha ett nästan likadant namn eller startas av fel program.",
                "Malware often hides by having the name of a Windows component, e.g. svchost.exe, but living in another folder, having an almost identical name or being started by the wrong program."),
            L.T("Ett program utger sig för att vara en del av Windows.", "A program is posing as part of Windows."),
            L.T("Ett program med ett Windows-namn körs från en ovanlig plats – men det är signerat. Värt att granska.", "A program with a Windows name runs from an unusual place – but it is signed. Worth a look.")));
    }
}

public sealed class SuspiciousAutostartCheck : ThreatCheckBase
{
    public SuspiciousAutostartCheck(SystemContext ctx) : base(ctx) { }

    public override string Id => "threat-autostart";
    public override string Title => L.T("Misstänkta autostarter", "Suspicious startup entries");

    private const string WinlogonKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
    private const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var entries = new List<(string, string, string)>();
        foreach (var (hive, key, where) in new[]
                 {
                     (RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", L.T("autostart, ditt konto", "startup, your account")),
                     (RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", L.T("körs en gång, ditt konto", "runs once, your account")),
                     (RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", L.T("autostart, alla", "startup, everyone")),
                     (RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", L.T("körs en gång, alla", "runs once, everyone")),
                     (RegHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", L.T("autostart, alla", "startup, everyone")),
                 })
        {
            foreach (var name in Ctx.Registry.GetValueNames(hive, key))
            {
                if (Ctx.Registry.GetValue(hive, key, name) is string cmd) entries.Add((string.IsNullOrEmpty(name) ? L.T("(standard)", "(default)") : name, cmd, where));
            }
        }

        var files = new List<string>();
        foreach (var dir in new[]
                 {
                     Ctx.Env("APPDATA") is { } a ? Path.Combine(a, @"Microsoft\Windows\Start Menu\Programs\Startup") : null,
                     Ctx.Env("ProgramData") is { } pd ? Path.Combine(pd, @"Microsoft\Windows\Start Menu\Programs\StartUp") : null,
                 })
        {
            if (dir is not null) files.AddRange(Ctx.Files.GetFiles(dir, "*.*"));
        }

        var debuggers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var exe in Ctx.Registry.GetSubKeyNames(RegHive.LocalMachine, Ifeo))
        {
            if (Ctx.Registry.GetValue(RegHive.LocalMachine, $@"{Ifeo}\{exe}", "Debugger") is string { Length: > 0 } dbg
                && !dbg.Contains("vsjitdebugger", StringComparison.OrdinalIgnoreCase))
            {
                debuggers[exe] = dbg;
            }
        }

        var found = ThreatRules.Autostarts(entries, files)
            .Concat(ThreatRules.Hijacks(
                Ctx.Registry.GetValue(RegHive.LocalMachine, WinlogonKey, "Shell") as string,
                Ctx.Registry.GetValue(RegHive.CurrentUser, WinlogonKey, "Shell") as string,
                Ctx.Registry.GetValue(RegHive.LocalMachine, WinlogonKey, "Userinit") as string,
                debuggers))
            .OrderByDescending(f => f.Strong).ToList();

        return Task.FromResult(FromFindings(found,
            L.T($"Inga misstänkta autostarter ({entries.Count + files.Count} kontrollerade).", $"No suspicious startup entries ({entries.Count + files.Count} checked)."),
            L.T("Skadlig kod vill starta igen efter omstart. Den lägger sig ofta i autostart som ett skript, ett dolt PowerShell-kommando eller ett program i en mapp för tillfälliga filer, eller kapar inloggningen.",
                "Malware wants to start again after a restart. It often adds itself to startup as a script, a hidden PowerShell command or a program in a temporary files folder, or hijacks sign-in."),
            L.T("En autostart ser ut som ett sätt skadlig kod brukar starta på.", "A startup entry looks like a way malware usually starts."),
            L.T("En autostart är ovanlig och värd att granska – den har ofta en vanlig förklaring.", "A startup entry is unusual and worth a look – there is often an ordinary explanation."),
            [
                L.T("Känner du igen programmet behöver du inte göra något.", "If you recognise the program you don't need to do anything."),
                L.T("Känner du inte igen det: tryck Ctrl + Skift + Esc → Autostartade appar och inaktivera det, och kör en genomsökning i Windows-säkerhet.", "If you don't recognise it: press Ctrl + Shift + Esc → Startup apps, disable it and run a scan in Windows Security."),
            ]));
    }
}

public sealed class NetworkRedirectCheck : ThreatCheckBase
{
    public NetworkRedirectCheck(SystemContext ctx) : base(ctx) { }

    public override string Id => "threat-redirect";
    public override string Title => L.T("Omdirigerad webbtrafik", "Redirected web traffic");

    private const string InternetSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var hosts = Ctx.Files.ReadAllText(Path.Combine(WindowsDir, @"System32\drivers\etc\hosts"));
        var proxyOn = Ctx.Registry.GetValue(RegHive.CurrentUser, InternetSettings, "ProxyEnable") is int p && p != 0;
        var found = ThreatRules.Redirects(hosts, proxyOn,
            Ctx.Registry.GetValue(RegHive.CurrentUser, InternetSettings, "ProxyServer") as string,
            Ctx.Registry.GetValue(RegHive.CurrentUser, InternetSettings, "AutoConfigURL") as string);
        return Task.FromResult(FromFindings(found,
            L.T("Webbtrafiken går direkt – ingen omdirigering i hosts-filen eller via proxy.", "Web traffic goes directly – no redirection in the hosts file or via a proxy."),
            L.T("Skadlig kod kan skicka dig till falska sidor (t.ex. banker eller inloggningar) genom att ändra hosts-filen, eller läsa trafiken genom att lägga in en proxy.",
                "Malware can send you to fake sites (e.g. banks or sign-ins) by changing the hosts file, or read traffic by adding a proxy."),
            L.T("Trafiken till en viktig webbplats skickas någon annanstans.", "Traffic to an important website is sent somewhere else."),
            L.T("Webbtrafiken omdirigeras. Det är vanligt med VPN, jobbdatorer och vissa program – men värt att granska om du inte känner igen det.", "Web traffic is redirected. That is common with VPNs, work PCs and some programs – but worth a look if you don't recognise it."),
            [
                L.T("Använder du VPN, en jobbdator eller ett program som filtrerar trafik är det troligen förklaringen.", "If you use a VPN, a work PC or a program that filters traffic, that is probably the explanation."),
                L.T("Annars: öppna Inställningar → Nätverk och internet → Proxy och stäng av proxyn, och kör en genomsökning i Windows-säkerhet.", "Otherwise: open Settings → Network & internet → Proxy, turn off the proxy and run a scan in Windows Security."),
            ]));
    }
}

public sealed class UnsignedProgramsCheck : ThreatCheckBase
{
    public UnsignedProgramsCheck(SystemContext ctx) : base(ctx) { }

    public override string Id => "threat-unsigned";
    public override string Title => L.T("Osignerade program från nedladdningar och tillfälliga mappar", "Unsigned programs from downloads and temporary folders");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var procs = Ctx.Inspector.Snapshot();
        if (procs.Count == 0) return Task.FromResult(NotApplicable(L.T("Processerna kunde inte läsas.", "The processes could not be read.")));
        var folders = new List<string>();
        void Add(string? p) { if (!string.IsNullOrEmpty(p)) folders.Add(p); }
        Add(Ctx.Env("TEMP"));
        Add(Ctx.Env("APPDATA"));
        Add(Ctx.Env("PUBLIC"));
        Add(Ctx.Env("USERPROFILE") is { } up ? Path.Combine(up, "Downloads") : null);
        Add(Path.Combine(WindowsDir, "Temp"));
        var found = ThreatRules.Unsigned(procs, folders, AppContext.BaseDirectory, Ctx.Inspector.Signature);
        return Task.FromResult(FromFindings(found,
            L.T("Inga osignerade program körs från nedladdningar eller tillfälliga mappar.", "No unsigned programs run from downloads or temporary folders."),
            L.T("Seriösa program är oftast digitalt signerade av tillverkaren. Ett osignerat program som körs från Hämtade filer, Temp eller AppData\\Roaming är inte farligt i sig – många små verktyg och spelmoddar saknar signatur – men skadlig kod ligger ofta just där.",
                "Reputable programs are usually digitally signed by the maker. An unsigned program running from Downloads, Temp or AppData\\Roaming is not dangerous in itself – many small tools and game mods lack a signature – but malware often lives exactly there."),
            L.T("Ett program med förfalskad eller ogiltig signatur körs.", "A program with a forged or invalid signature is running."),
            L.T($"{found.Count} osignerade program körs från nedladdningar eller tillfälliga mappar. Känner du igen dem är allt som det ska.", $"{found.Count} unsigned programs run from downloads or temporary folders. If you recognise them, all is well."),
            [
                L.T("Gå igenom listan. Känner du igen programmen behöver du inte göra något.", "Go through the list. If you recognise the programs you don't need to do anything."),
                L.T("Känner du inte igen ett program: kör en genomsökning i Windows-säkerhet innan du gör något annat.", "If you don't recognise a program: run a scan in Windows Security before doing anything else."),
            ]));
    }
}
