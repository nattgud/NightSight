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

    private static GameSessionReport RunFps(double cpu, double core, double gpu, double fps, int hz, double? gameCores = 1.0, int hitches = 0)
    {
        var start = DateTimeOffset.Now;
        var frames = new FrameWindow((int)(fps * 10), 10, fps, fps * 0.8, hitches, 1000 / fps * 1.5);
        var samples = Enumerable.Range(0, 30)
            .Select(_ => new GameSample(cpu, core, 50, gpu, 1000, 8000, 60, 60, false, gameCores, 200L << 20, gpu, 300, frames))
            .ToList();
        return GameSessionTracker.Evaluate("hl", start, start.AddMinutes(5), samples, 85, true, new GameContext(hz, null));
    }

    // CS 1.6-fallet: en kärna för fullt, grafikkortet nästan vilar.
    [Fact] public void Single_core_old_game_without_fps_is_light() => Assert.Equal(GameVerdict.Light, Run(17, 98, 15).Verdict);
    [Fact] public void Single_core_old_game_with_high_fps_is_light() => Assert.Equal(GameVerdict.Light, RunFps(17, 98, 15, 300, 144).Verdict);
    [Fact] public void Full_gpu_below_refresh_rate_is_struggling() => Assert.Equal(GameVerdict.GpuBound, RunFps(40, 60, 98, 45, 144, 4).Verdict);
    [Fact] public void Cpu_limited_but_above_refresh_rate_is_fine() => Assert.Equal(GameVerdict.Balanced, RunFps(55, 97, 60, 170, 144, 3).Verdict);

    // CS 1.6-fallet med FPS: jämnt 98 mot standardtaket 100, en kärna för fullt.
    [Fact]
    public void Steady_fps_below_refresh_is_a_cap()
    {
        var r = RunFps(16, 98, 18, 98, 144, 1.1);
        Assert.Equal(GameVerdict.Capped, r.Verdict);
        Assert.Equal(100, r.FpsCap);
        Assert.Contains(r.Advice, a => a.Contains("fps_max 144"));
    }

    [Fact]
    public void Varying_fps_is_not_a_cap()
    {
        var start = DateTimeOffset.Now;
        var samples = Enumerable.Range(0, 30).Select(i =>
        {
            var fps = i % 3 == 0 ? 60.0 : i % 3 == 1 ? 95 : 130;
            return new GameSample(45, 97, 50, 55, 1000, 8000, 60, 60, false, 3, 200L << 20, 55, 300,
                new FrameWindow((int)(fps * 10), 10, fps, fps * 0.8, 0, 20));
        }).ToList();
        var r = GameSessionTracker.Evaluate("game", start, start.AddMinutes(5), samples, 85, false, new GameContext(144, null));
        Assert.NotEqual(GameVerdict.Capped, r.Verdict);
    }

    [Theory]
    [InlineData(59.2, 60)]
    [InlineData(71.5, 72)]  // V-Sync på halva 144 Hz
    [InlineData(137.6, 138)] // Reflex-taket på 144 Hz
    [InlineData(87, 87)]     // eget tak
    public void Cap_is_named(double fps, int cap)
    {
        var w = Enumerable.Repeat(new FrameWindow((int)fps * 10, 10, fps, fps, 0, 20), 10).ToList();
        Assert.Equal(cap, GameSessionTracker.DetectCap(w, 144));
    }

    [Fact]
    public void Stutter_gets_advice()
    {
        var r = RunFps(40, 60, 98, 150, 144, 4, hitches: 5);
        Assert.Contains(r.Advice, a => a.Contains("hackade"));
    }

    [Fact]
    public void Fps_answer_is_parsed_strictly()
    {
        Assert.Equal(287, FrameWindow.Parse("OK 2870 10 287 190.5 0 12.5\n")!.Value.Fps);
        Assert.Null(FrameWindow.Parse("OK 1 2"));
        Assert.Null(FrameWindow.Parse("NONE"));
        Assert.Null(FrameWindow.Parse("OK -1 10 1 - 0 -"));
    }

    [Fact]
    public void Frame_counter_takes_best_source_and_finds_hitches()
    {
        var c = new NightSight.Fps.FrameCounter(0);
        long t = 1;
        for (var i = 0; i < 1000; i++)
        {
            t += i == 500 ? 1_000_000 : 50_000; // 5 ms per bildruta, en på 100 ms
            c.OnPresent(42, 0, t);
            if (i % 2 == 0) c.OnPresent(42, 2, t); // en annan källa med hälften så många räknas inte dubbelt
        }
        var s = c.Take(42, 10, 1)!.Value;
        Assert.Equal(1000, s.Frames);
        Assert.Equal(100, s.Fps, 1);
        Assert.Equal(1, s.Hitches);
        Assert.Equal(0, c.Take(42, 20, 1)?.Frames ?? 0); // ritade inget sedan förra avläsningen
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
