using NightSight.Core.Analysis;
using NightSight.Core.Models;
using Xunit;

namespace NightSight.Core.Tests;

public class ShortcutTests : SwedishTest
{
    [Theory]
    [InlineData("tool:taskmgr")]
    [InlineData("tool:reliability")]
    [InlineData("ms-settings:startupapps")]
    [InlineData("ms-settings:windowsupdate-optionalupdates")]
    [InlineData("windowsdefender://threat")]
    [InlineData("nightsight:disk-health")]
    [InlineData("nightsight:page:monitor")]
    public void Known_targets_are_allowed(string target) => Assert.True(Shortcut.IsAllowedTarget(target));

    [Theory]
    [InlineData("tool:cmd")]
    [InlineData("tool:")]
    [InlineData("cmd.exe /c del")]
    [InlineData("ms-settings:")]
    [InlineData("ms-settings:x&calc")]
    [InlineData("ms-settings:a b")]
    [InlineData("windowsdefender:x?y")]
    [InlineData("nightsight:../x")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("http://example.com")]
    [InlineData("")]
    public void Anything_else_is_rejected(string target) => Assert.False(Shortcut.IsAllowedTarget(target));

    [Fact]
    public void Tool_ids_are_unique_and_described_in_both_languages()
    {
        foreach (var lang in new[] { L.Swedish, L.English })
        {
            L.Set(lang);
            var tools = WindowsTools.All;
            Assert.Equal(tools.Count, tools.Select(t => t.Id).Distinct().Count());
            Assert.All(tools, t =>
            {
                Assert.False(string.IsNullOrWhiteSpace(t.Name));
                Assert.False(string.IsNullOrWhiteSpace(t.Description));
            });
        }
    }

    [Fact]
    public void Every_catalog_shortcut_is_allowed_and_points_to_a_real_check()
    {
        var checkIds = CheckCatalog.Create(Fake.Context(), () => new(), () => new(), null!).Select(c => c.Id).ToHashSet();
        foreach (var id in checkIds)
        {
            foreach (var s in ShortcutCatalog.For(id))
            {
                Assert.True(Shortcut.IsAllowedTarget(s.Target), $"{id}: {s.Target}");
                if (s.Target.StartsWith("nightsight:") && !s.Target.StartsWith("nightsight:page:"))
                {
                    Assert.Contains(s.Target["nightsight:".Length..], checkIds);
                }
            }
        }
    }
}
