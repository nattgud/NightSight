using NightSight.Core.Monitoring;
using Xunit;

namespace NightSight.Core.Tests;

public class GameSessionTests : SwedishTest
{
    private static GameSessionReport Run(double cpu, double? core, double? gpu, bool hybrid = false)
    {
        var start = DateTimeOffset.Now;
        var samples = Enumerable.Range(0, 30).Select(_ => new GameSample(cpu, core, 50, gpu, 4000, 8000, 70, 70, false)).ToList();
        return GameSessionTracker.Evaluate("game.exe", start, start.AddMinutes(10), samples, 85, hybrid);
    }

    [Fact] public void Full_gpu_is_gpu_bound() => Assert.Equal(GameVerdict.GpuBound, Run(40, 60, 98).Verdict);
    [Fact] public void Busy_core_and_idle_gpu_is_cpu_bound() => Assert.Equal(GameVerdict.CpuBound, Run(45, 97, 55).Verdict);
    [Fact] public void Both_calm_is_headroom() => Assert.Equal(GameVerdict.Headroom, Run(25, 40, 35).Verdict);
    [Fact] public void Unknown_gpu_is_undetermined() => Assert.Equal(GameVerdict.Undetermined, Run(40, 60, null).Verdict);
    [Fact] public void Hybrid_laptop_on_integrated_gpu_is_undetermined() => Assert.Equal(GameVerdict.Undetermined, Run(40, 60, 3, hybrid: true).Verdict);

    [Fact]
    public void Every_verdict_has_text_and_advice_in_both_languages()
    {
        foreach (var lang in new[] { L.Swedish, L.English })
        {
            L.Set(lang);
            foreach (var r in new[] { Run(40, 60, 98), Run(45, 97, 55), Run(25, 40, 35) })
            {
                Assert.False(string.IsNullOrWhiteSpace(r.Title));
                Assert.False(string.IsNullOrWhiteSpace(r.Summary));
                Assert.NotEmpty(r.Advice);
            }
        }
    }

    [Fact]
    public void Tracker_reports_after_leaving_fullscreen()
    {
        var t = new GameSessionTracker(() => 85, false);
        var now = DateTimeOffset.Now;
        var app = new NightSight.Core.Platform.Windows.ForegroundApp(1234, "game");
        var sample = new GameSample(40, 60, 50, 97, 4000, 8000, 70, 70, false);
        GameSessionReport? report = null;
        for (var i = 0; i < 60; i++) report ??= t.Feed(now.AddSeconds(10 * i), true, app, sample);
        Assert.Null(report);
        // En kort alt-tab avslutar inte sessionen; tre missar i rad (30 s) gör det.
        Assert.Null(t.Feed(now.AddMinutes(11), false, null, sample));
        Assert.Null(t.Feed(now.AddMinutes(11).AddSeconds(10), false, null, sample));
        report = t.Feed(now.AddMinutes(11).AddSeconds(20), false, null, sample);
        Assert.NotNull(report);
        Assert.Equal(GameVerdict.GpuBound, report!.Verdict);
    }

    [Fact]
    public void Too_short_session_is_remembered_instead_of_silently_dropped()
    {
        var t = new GameSessionTracker(() => 85, false);
        var now = DateTimeOffset.Now;
        var app = new NightSight.Core.Platform.Windows.ForegroundApp(1, "game");
        var sample = new GameSample(40, 60, 50, 97, 4000, 8000, 70, 70, false);
        for (var i = 0; i < 8; i++) t.Feed(now.AddSeconds(10 * i), true, app, sample);
        Assert.Equal(5, t.Measured);
        for (var i = 0; i < GameSessionTracker.EndAfterMisses; i++) Assert.Null(t.Feed(now.AddSeconds(100 + 10 * i), false, null, sample));
        Assert.Equal("game", t.LastTooShort?.Game);
    }
}
