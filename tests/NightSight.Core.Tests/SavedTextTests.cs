using NightSight.Core.Models;
using NightSight.Core.Monitoring;
using NightSight.Core.Storage;
using Xunit;

namespace NightSight.Core.Tests;

public class SavedTextTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "nightsight-" + Guid.NewGuid().ToString("N") + ".json");

    private static CheckResult Finding(string id, CheckStatus status) => new()
    {
        CheckId = id, Category = "c", Title = "t", Status = status, Severity = Severity.Medium, Summary = "s", FixSteps = new[] { "a", "b" },
        Shortcuts = new[] { new Shortcut("Farlig", "cmd.exe") },
    };

    [Fact]
    public void Analysis_survives_a_restart_and_shortcuts_are_rebuilt()
    {
        var path = TempFile();
        try
        {
            var time = new DateTimeOffset(2026, 12, 11, 14, 20, 0, TimeSpan.FromHours(1));
            new DataStore<SavedAnalysis>(path, Stores.AnalysisVersion).Save(
                SavedAnalysis.From(new[] { Finding("uptime", CheckStatus.Problem), Finding("borttagen", CheckStatus.Ok) }, time, "0.1.5"));
            Assert.DoesNotContain("cmd.exe", File.ReadAllText(path));

            var loaded = new DataStore<SavedAnalysis>(path, Stores.AnalysisVersion).Load();
            Assert.Equal(time, loaded.Time);
            Assert.Equal("0.1.5", loaded.Version);
            var r = Assert.Single(loaded.Restore(new[] { "uptime" }));
            Assert.Equal(CheckStatus.Problem, r.Status);
            Assert.Equal(Severity.Medium, r.Severity);
            Assert.Equal(new[] { "a", "b" }, r.FixSteps);
            Assert.Equal("tool:powercfg", Assert.Single(r.Shortcuts).Target);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Texts_are_stored_in_both_languages()
    {
        var sv = L.In(L.Swedish, () => $"{L.T("Tal", "Number")} {1.5:0.0}");
        var en = L.In(L.English, () => $"{L.T("Tal", "Number")} {1.5:0.0}");
        Assert.Equal("Tal 1,5", sv);
        Assert.Equal("Number 1.5", en);

        var change = new ChangeRecord().Describe(() => L.T("Av → På", "Off → On")).SetMessage(() => L.T("Klart", "Done"));
        Assert.Equal("Av → På", L.In(L.Swedish, () => change.LocalDescription));
        Assert.Equal("Off → On", L.In(L.English, () => change.LocalDescription));
        Assert.Equal("Done", L.In(L.English, () => change.LocalMessage));
        Assert.Equal("gammal", L.In(L.English, () => new ChangeRecord { Description = "gammal" }.LocalDescription));
    }

    [Fact]
    public void Game_session_follows_the_language()
    {
        var samples = Enumerable.Repeat(new GameSample { CpuPercent = 30, MaxCorePercent = 50, GpuPercent = 97, MemoryPercent = 40 }, 20).ToList();
        var start = DateTimeOffset.Now;
        var r = GameSessionTracker.Evaluate("game", start, start.AddMinutes(10), samples, 85, false);
        var sv = L.In(L.Swedish, () => r.Local);
        var en = L.In(L.English, () => r.Local);
        Assert.Contains("Grafikkortet", sv.Title);
        Assert.Contains("graphics card", en.Title);
        Assert.Equal(sv.Advice.Count, en.Advice.Count);
    }
}
