using NightSight.Core.Checks;
using NightSight.Core.Models;
using NightSight.Core.Monitoring;
using NightSight.Core.Storage;
using Xunit;

namespace NightSight.Core.Tests;

public class EventLogCheckTests : SwedishTest
{
    [Fact]
    public void System_queries_only_read_errors_and_warnings()
    {
        // NTFS 98 "volymen är felfri" loggas som information och får aldrig räknas som ett fel.
        var xpath = EventQueries.XPath(EventQueries.DiskErrors, TimeSpan.FromDays(30));
        Assert.Contains("Level=1 or Level=2 or Level=3", xpath);
    }

    [Fact]
    public void Defender_query_reads_all_levels_from_its_own_log()
    {
        var xpath = EventQueries.XPath(EventQueries.Defender, TimeSpan.FromDays(30));
        Assert.DoesNotContain("Level=", xpath);
        Assert.Equal("Microsoft-Windows-Windows Defender/Operational", EventQueries.Defender.Log);
    }

    [Fact]
    public async Task No_disk_events_is_ok()
    {
        var r = await new DiskErrorCheck(Fake.Context()).RunAsync();
        Assert.Equal(CheckStatus.Ok, r.Status);
    }

    [Fact]
    public async Task Damaged_file_system_is_a_problem_with_shortcuts()
    {
        var log = new FakeEventLog().Add("Microsoft-Windows-Ntfs", 55, @"Filsystemet på volym D: är skadat.");
        var r = await new DiskErrorCheck(Fake.Context(events: log)).RunAsync();
        Assert.Equal(CheckStatus.Problem, r.Status);
        Assert.Contains("D:", r.Measured);
        Assert.Contains(r.Shortcuts, s => s.Target == "nightsight:disk-health");
        Assert.All(r.Shortcuts, s => Assert.True(Shortcut.IsAllowedTarget(s.Target)));
    }

    [Fact]
    public async Task Retries_name_the_disk_and_model()
    {
        var log = new FakeEventLog();
        for (var i = 0; i < 6; i++) log.Add("disk", 153, @"The IO operation at logical block address 0x1 for Disk 1 (PDO name: \Device\00000031) was retried. \Device\Harddisk1\DR1");
        var wmi = new FakeWmi().Add("Win32_DiskDrive", Fake.Row(("Index", 1L), ("Model", "WDC WD10EZEX ")));
        var r = await new DiskErrorCheck(Fake.Context(wmi, log)).RunAsync();
        Assert.Equal(CheckStatus.ImprovementPossible, r.Status);
        Assert.Contains("Disk 1 (WDC WD10EZEX)", r.Measured);
        Assert.Contains(r.FixSteps, s => s.Contains("USB-port"));
    }

    [Fact]
    public async Task Unknown_providers_do_not_crash()
    {
        var log = new FakeEventLog().Add("disk", 51, null).Add("stornvme", 11, "");
        for (var i = 0; i < 4; i++) log.Add("storahci", 129, "\0\0weird");
        var r = await new DiskErrorCheck(Fake.Context(events: log)).RunAsync();
        Assert.NotEqual(CheckStatus.Undetermined, r.Status);
    }

    private const string DefenderLog = "Microsoft-Windows-Windows Defender/Operational";
    private const string DefenderProvider = "Microsoft-Windows-Windows Defender";
    private const string ThreatMessage = "Microsoft Defender Antivirus has detected malware. https://go.microsoft.com/fwlink/?linkid=37020&name=Trojan:Win32/Malgent&threatid=2147794830 Path: file:_C:\\Games\\x\\driver.sys";

    [Fact]
    public async Task Defender_without_detections_is_ok()
    {
        var r = await new DefenderThreatsCheck(Fake.Context()).RunAsync();
        Assert.Equal(CheckStatus.Ok, r.Status);
    }

    [Fact]
    public async Task Handled_defender_threat_is_ok_but_still_listed()
    {
        var log = new FakeEventLog().Add(DefenderProvider, 1116, ThreatMessage, DefenderLog).Add(DefenderProvider, 1117, ThreatMessage, DefenderLog);
        var r = await new DefenderThreatsCheck(Fake.Context(events: log)).RunAsync();
        Assert.Equal(CheckStatus.Ok, r.Status);
        Assert.Contains("Trojan:Win32/Malgent", r.Measured);
        Assert.Contains(@"C:\Games\x\driver.sys", r.Measured);
    }

    [Fact]
    public async Task Failed_defender_action_is_a_problem()
    {
        var log = new FakeEventLog().Add(DefenderProvider, 1116, ThreatMessage, DefenderLog).Add(DefenderProvider, 1118, ThreatMessage, DefenderLog);
        var r = await new DefenderThreatsCheck(Fake.Context(events: log)).RunAsync();
        Assert.Equal(CheckStatus.Problem, r.Status);
        Assert.Contains(r.Shortcuts, s => s.Target == "tool:threats");
    }

    private static int Unhandled(params (int Id, int Minute, string Message)[] events)
    {
        var now = DateTimeOffset.Now;
        var list = events.Select(e => new NightSight.Core.Platform.EventEntry(DefenderProvider, e.Id, now.LocalDateTime.AddMinutes(e.Minute), e.Message)).ToList();
        var alerts = new MonitorEngine(() => new MonitorSettings()).EvaluateEvents(now,
            new Dictionary<EventQueries.EventKind, IReadOnlyList<NightSight.Core.Platform.EventEntry>> { [EventQueries.Defender] = list });
        return alerts.Count;
    }

    [Fact]
    public void Defender_alert_follows_what_happened_after_the_detection()
    {
        var other = ThreatMessage.Replace("driver.sys", "other.sys");
        Assert.Equal(0, Unhandled((1116, -60, ThreatMessage), (1117, -59, ThreatMessage)));                                   // karantän
        Assert.Equal(0, Unhandled((1116, -60, ThreatMessage), (1117, -59, ThreatMessage), (1009, -50, ThreatMessage)));       // återställt av användaren
        Assert.Equal(0, Unhandled((1116, -60, ThreatMessage), (1118, -59, ThreatMessage), (1009, -50, ThreatMessage)));
        Assert.Equal(0, Unhandled((1116, -60, ThreatMessage), (1118, -59, ThreatMessage), (1117, -58, ThreatMessage)));       // lyckades till slut
        Assert.Equal(0, Unhandled((1116, -60, ThreatMessage), (1009, -50, ThreatMessage.Split(" Path:")[0])));                // återställt, utan sökväg i loggen
        Assert.Equal(0, Unhandled((1116, -1, ThreatMessage)));                                                                // Defender får tid på sig
        Assert.Equal(1, Unhandled((1116, -60, ThreatMessage)));
        Assert.Equal(1, Unhandled((1116, -60, ThreatMessage), (1118, -59, ThreatMessage)));                                   // åtgärden misslyckades
        Assert.Equal(1, Unhandled((1116, -60, ThreatMessage), (1009, -50, ThreatMessage), (1116, -40, ThreatMessage)));       // hittat på nytt
        Assert.Equal(1, Unhandled((1116, -60, ThreatMessage), (1116, -60, other), (1117, -59, other)));                       // en annan fil hanterades
    }

    [Fact]
    public void Defender_alert_only_for_new_detections()
    {
        var engine = new MonitorEngine(() => new MonitorSettings());
        var handledOnly = new Dictionary<EventQueries.EventKind, IReadOnlyList<NightSight.Core.Platform.EventEntry>>
        {
            [EventQueries.Defender] = [new(DefenderProvider, 1117, DateTime.Now, ThreatMessage)],
        };
        Assert.Empty(engine.EvaluateEvents(DateTimeOffset.Now, handledOnly));

        var detected = new Dictionary<EventQueries.EventKind, IReadOnlyList<NightSight.Core.Platform.EventEntry>>
        {
            [EventQueries.Defender] = [new(DefenderProvider, 1116, DateTime.Now.AddMinutes(-10), ThreatMessage)],
        };
        var alert = Assert.Single(engine.EvaluateEvents(DateTimeOffset.Now, detected));
        Assert.Equal(AlertKind.Security, alert.Kind);
        Assert.Contains("Trojan:Win32/Malgent", alert.Message);
    }
}
