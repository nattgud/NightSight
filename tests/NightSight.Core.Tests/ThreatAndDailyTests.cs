using NightSight.Core.Checks;
using NightSight.Core.Models;
using NightSight.Core.Monitoring;
using NightSight.Core.Platform;
using Xunit;

namespace NightSight.Core.Tests;

public class ThreatRuleTests : SwedishTest
{
    private const string Win = @"C:\Windows";
    private static readonly string[] ProgramDirs = [@"C:\Program Files", @"C:\Program Files (x86)"];
    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private static ProcDetail P(int pid, string name, string? path, int parent = 0, int startMin = 10) => new(pid, parent, name, path, T0.AddMinutes(startMin));

    private static List<ProcDetail> Normal() =>
    [
        P(500, "wininit.exe", @"C:\Windows\System32\wininit.exe", startMin: 0),
        P(600, "services.exe", @"C:\Windows\System32\services.exe", 500, 1),
        P(610, "lsass.exe", @"C:\Windows\System32\lsass.exe", 500, 1),
        P(700, "svchost.exe", @"C:\Windows\System32\svchost.exe", 600, 2),
        P(800, "explorer.exe", @"C:\Windows\explorer.exe", 9999, 3), // föräldern (userinit) har avslutats
        P(900, "steam.exe", @"C:\Program Files (x86)\Steam\steam.exe", 800, 5),
        P(910, "svchost.exe", null, 600, 2), // sökvägen gick inte att läsa
    ];

    private static IReadOnlyList<ThreatFinding> Run(List<ProcDetail> procs, SignatureState sig = SignatureState.Unsigned) =>
        ThreatRules.Processes(procs, Win, ProgramDirs, _ => sig);

    [Fact] public void A_normal_pc_has_no_findings() => Assert.Empty(Run(Normal()));

    [Fact]
    public void Svchost_from_appdata_is_strong()
    {
        var l = Normal();
        l.Add(P(1000, "svchost.exe", @"C:\Users\a\AppData\Roaming\svchost.exe", 900, 20));
        Assert.Contains(Run(l), f => f.Strong && f.Text.Contains("AppData"));
    }

    [Fact]
    public void Signed_program_with_windows_name_elsewhere_is_only_worth_a_look()
    {
        var l = Normal();
        l.Add(P(1000, "conhost.exe", @"C:\Program Files\Tool\conhost.exe", 900, 20));
        var f = Assert.Single(Run(l, SignatureState.Signed));
        Assert.False(f.Strong);
    }

    [Fact]
    public void Lookalike_name_in_user_folder_is_strong_but_not_in_program_files()
    {
        var l = Normal();
        l.Add(P(1000, "svch0st.exe", @"C:\Users\a\AppData\Local\Temp\svch0st.exe", 900, 20));
        l.Add(P(1001, "scvhost.exe", @"C:\ProgramData\x\scvhost.exe", 900, 20));
        l.Add(P(1002, "service.exe", @"C:\Users\a\AppData\Local\Vendor\service.exe", 900, 20));
        l.Add(P(1003, "explorar.exe", @"C:\Program Files\Explorar\explorar.exe", 900, 20));
        var found = Run(l);
        Assert.Equal(2, found.Count(f => f.Strong));
        Assert.DoesNotContain(found, f => f.Text.Contains("service.exe") || f.Text.Contains("explorar"));
    }

    [Fact]
    public void Lookalike_that_is_signed_is_ignored()
    {
        var l = Normal();
        l.Add(P(1000, "svch0st.exe", @"C:\Users\a\AppData\Local\Temp\svch0st.exe", 900, 20));
        Assert.Empty(Run(l, SignatureState.Signed));
    }

    [Fact]
    public void Two_lsass_is_strong()
    {
        var l = Normal();
        l.Add(P(1000, "lsass.exe", @"C:\Windows\System32\lsass.exe", 500, 20));
        Assert.Contains(Run(l), f => f.Strong && f.Text.Contains("2 gånger"));
    }

    [Fact]
    public void Svchost_started_by_a_program_outside_windows_is_strong_but_a_reused_pid_is_not()
    {
        var l = Normal();
        l.Add(P(1000, "svchost.exe", @"C:\Windows\System32\svchost.exe", 900, 20)); // steam (startade före) som förälder
        Assert.Contains(Run(l), f => f.Strong && f.Text.Contains("steam.exe"));

        var reused = Normal();
        reused.Add(P(1000, "svchost.exe", @"C:\Windows\System32\svchost.exe", 900, 1)); // steam startade efter: återanvänt nummer
        Assert.Empty(Run(reused));
    }

    [Fact]
    public void Lookalike_detection()
    {
        Assert.Equal("svchost", ThreatRules.Lookalike("svch0st.exe"));
        Assert.Equal("lsass", ThreatRules.Lookalike("1sass"));
        Assert.Equal("explorer", ThreatRules.Lookalike("expl0rer"));
        Assert.Null(ThreatRules.Lookalike("svchost"));
        Assert.Null(ThreatRules.Lookalike("steam"));
        Assert.Null(ThreatRules.Lookalike("service"));
    }

    [Fact]
    public void Autostarts()
    {
        var found = ThreatRules.Autostarts(
        [
            ("Steam", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", "a"),
            ("Discord", @"C:\Users\a\AppData\Local\Discord\Update.exe --processStart Discord.exe", "a"),
            ("x", @"wscript.exe C:\Users\a\AppData\Roaming\x.vbs", "a"),
            ("y", "powershell -w hidden -enc SQBFAFgA", "a"),
            ("z", @"C:\Users\a\AppData\Local\Temp\upd.exe", "a"),
            ("q", "powershell -WindowStyle Hidden -File C:\\tools\\backup.ps1", "a"),
        ], [@"C:\s\desktop.ini", @"C:\s\Spotify.lnk", @"C:\s\run.vbs"]);
        Assert.Equal(4, found.Count(f => f.Strong));
        Assert.Single(found, f => !f.Strong);
        Assert.DoesNotContain(found, f => f.Text.Contains("Steam") || f.Text.Contains("Discord"));
    }

    [Fact]
    public void Hijacks()
    {
        Assert.Empty(ThreatRules.Hijacks("explorer.exe", null, @"C:\Windows\system32\userinit.exe,", new Dictionary<string, string>()));
        var found = ThreatRules.Hijacks("explorer.exe, evil.exe", null, @"C:\Windows\system32\userinit.exe,C:\x\evil.exe",
            new Dictionary<string, string> { ["sethc.exe"] = "cmd.exe", ["taskmgr.exe"] = @"C:\tools\procexp.exe" });
        Assert.Equal(3, found.Count(f => f.Strong));
        Assert.Single(found, f => !f.Strong);
    }

    [Fact]
    public void Hosts_and_proxy()
    {
        var hosts = """
            # kommentar
            127.0.0.1 localhost
            0.0.0.0 ads.example.com
            192.168.0.195 host.docker.internal
            192.168.1.10 nas
            """;
        Assert.Empty(ThreatRules.Redirects(hosts, false, null, null));
        var bad = ThreatRules.Redirects(hosts + "\n45.1.2.3 www.paypal.com\n45.1.2.4 example.org", true, "127.0.0.1:8080", null);
        Assert.Single(bad, f => f.Strong);
        Assert.Equal(2, bad.Count(f => !f.Strong));
    }

    [Fact]
    public void Unsigned_only_in_user_folders()
    {
        var procs = new List<ProcDetail>
        {
            P(1, "a.exe", @"C:\Users\a\Downloads\a.exe"),
            P(2, "b.exe", @"C:\Program Files\B\b.exe"),
            P(3, "NightSight.App.exe", @"C:\Users\a\AppData\Roaming\ns\NightSight.App.exe"),
        };
        var found = ThreatRules.Unsigned(procs, [@"C:\Users\a\Downloads", @"C:\Users\a\AppData\Roaming"], @"C:\Users\a\AppData\Roaming\ns\", _ => SignatureState.Unsigned);
        var f = Assert.Single(found);
        Assert.False(f.Strong);
        Assert.Contains("Downloads", f.Text);
    }
}

public class DailyCheckTests : SwedishTest
{
    private static CheckResult R(string id, CheckStatus st) => new()
    {
        CheckId = id, Category = "c", Title = "T " + id, Status = st, Summary = "S " + id, Explanation = "",
    };

    [Fact]
    public void Only_new_problems_are_notified_and_reminded_after_a_week()
    {
        var now = DateTimeOffset.Now;
        var results = new[] { R("disk-space", CheckStatus.Problem), R("uptime", CheckStatus.ImprovementPossible), R("threat-autostart", CheckStatus.Problem) };

        var (n1, m1) = DailyCheck.Select(results, new Dictionary<string, DateTimeOffset>(), now);
        Assert.Equal(2, n1.Count);

        var (n2, m2) = DailyCheck.Select(results, m1, now.AddDays(1));
        Assert.Empty(n2);
        Assert.Equal(m1["disk-space"], m2["disk-space"]);

        var (n3, _) = DailyCheck.Select(results, m2, now.AddDays(8));
        Assert.Equal(2, n3.Count);

        // Löst och sedan tillbaka: aviseras igen.
        var (_, m4) = DailyCheck.Select([R("disk-space", CheckStatus.Problem)], m1, now.AddDays(1));
        var (n5, _) = DailyCheck.Select(results, m4, now.AddDays(2));
        Assert.Equal("threat-autostart", Assert.Single(n5).CheckId);
    }

    [Fact]
    public void One_combined_notification()
    {
        var now = DateTimeOffset.Now;
        Assert.Null(DailyCheck.ToAlert([], now));
        var one = DailyCheck.ToAlert([R("disk-space", CheckStatus.Problem)], now)!;
        Assert.Equal("T disk-space", one.Title);
        var many = DailyCheck.ToAlert([R("disk-space", CheckStatus.Problem), R("threat-autostart", CheckStatus.Problem)], now)!;
        Assert.Contains("möjligt hot", many.Title);
        Assert.StartsWith("T threat-autostart", many.Message);
    }

    [Fact]
    public void Due_once_a_day()
    {
        var now = DateTimeOffset.Now;
        Assert.True(DailyCheck.IsDue(new(), now));
        Assert.False(DailyCheck.IsDue(new() { LastDailyCheck = now.AddHours(-3) }, now));
        Assert.True(DailyCheck.IsDue(new() { LastDailyCheck = now.AddHours(-25) }, now));
    }

    [Fact]
    public void Daily_checks_exist_in_the_catalog()
    {
        var ids = NightSight.Core.Analysis.CheckCatalog.Create(Fake.Context(), () => new(), () => new(), null!).Select(c => c.Id).ToHashSet();
        Assert.All(DailyCheck.CheckIds, id => Assert.Contains(id, ids));
    }
}
