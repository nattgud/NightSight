using System.Text.Json;
using NightSight.Core.Games;
using NightSight.Core.Models;
using Xunit;

namespace NightSight.Core.Tests;

public class GameFitTests
{
    private static GameInfo Game(string cpu, string gpu, double ram, string? recCpu = null, string? recGpu = null) =>
        new("Test", null, 1, null, null, new(cpu, gpu, ram, 50), recCpu is null ? null : new(recCpu, recGpu, ram, 50));

    [Theory]
    [InlineData("AMD Ryzen 7 5800X 8-Core Processor", "NVIDIA GeForce RTX 3080", 32, Verdict.Great)]
    [InlineData("Intel(R) Core(TM) i5-9400F CPU @ 2.90GHz", "NVIDIA GeForce GTX 1660 SUPER", 16, Verdict.Playable)]
    [InlineData("Intel(R) Core(TM) i5-2500K CPU", "NVIDIA GeForce GTX 1660 SUPER", 16, Verdict.Below)]
    [InlineData("AMD Ryzen 7 5800X 8-Core Processor", "NVIDIA GeForce RTX 3080", 8, Verdict.Below)]
    [InlineData("AMD Ryzen 7 5800X 8-Core Processor", "NVIDIA GeForce RTX 6070", 16, Verdict.Great)]
    [InlineData("AMD Ryzen 7 5800X 8-Core Processor", "Okänt kort 123", 16, Verdict.Unsure)]
    [InlineData("", "", 16, Verdict.Unsure)]
    public void Judges(string cpu, string gpu, double ram, Verdict expected) =>
        Assert.Equal(expected, GameFit.Judge(Game("Intel Core i5-8400 or AMD Ryzen 3 3300X", "NVIDIA GeForce GTX 1060 3 GB or AMD Radeon RX 580 4 GB", 12,
            "Intel Core i7-8700K or AMD Ryzen 5 3600X", "NVIDIA GeForce GTX 1070 8 GB or AMD Radeon RX Vega 56 8 GB"), new PcSpec(cpu, gpu, ram, 500)).Verdict);

    [Theory]
    [InlineData("Intel Core i5 3.2 GHz", "NVIDIA GeForce GTX 1060")]
    [InlineData("Intel Core i5-8400", "DirectX 12 compatible card with 6 GB")]
    public void VagueRequirementsAreNeverYes(string cpu, string gpu) =>
        Assert.Equal(Verdict.Unsure, GameFit.Judge(Game(cpu, gpu, 8), new PcSpec("AMD Ryzen 7 9800X3D 8-Core Processor", "NVIDIA GeForce RTX 5090", 64, 500)).Verdict);

    [Fact]
    public void RayTracingOnlyRequirementIsNotAYesForOlderCards() =>
        Assert.NotEqual(Fit.Yes, GameFit.Compare(PartScore.Gpus("NVIDIA GeForce GTX 1080 Ti")[0], PartScore.Gpus("RTX 2060 / RX 6600")));

    [Theory]
    [InlineData("AMD Radeon RX 6700 XT", 127)]
    [InlineData("AMD Radeon RX 6800M", 122.4)]
    [InlineData("AMD Radeon(TM) 780M Graphics", 22)]
    [InlineData("Radeon R9 390X", 50)]
    [InlineData("NVIDIA GeForce RTX 4070 Ti SUPER", 240)]
    [InlineData("Intel(R) Arc(TM) B580 Graphics", 118)]
    [InlineData("Intel(R) UHD Graphics 630", 5)]
    public void ReadsGraphicsCards(string name, double score) => Assert.Equal(score, Assert.Single(PartScore.Gpus(name)).Score, 1);

    [Fact]
    public void ReadsSteam()
    {
        var html = "<strong>Minimum:</strong><br><ul><li><strong>Processor:</strong> i5-8400<br></li><li><strong>Memory:</strong> 12 GB RAM<br></li><li><strong>Graphics:</strong> GTX 1060<br></li><li><strong>Storage:</strong> 60 GB available space<br></li></ul>";
        var json = JsonSerializer.Serialize(new Dictionary<string, object> { ["7"] = new { data = new { type = "game", name = "X", header_image = "https://evil.example/a.jpg", release_date = new { date = "24 Feb, 2026" }, pc_requirements = new { minimum = html } } } });
        var g = GameCatalog.ReadSteam(7, JsonDocument.Parse(json).RootElement)!;
        Assert.Equal(new GameSpec("i5-8400", "GTX 1060", 12, 60), g.Min);
        Assert.Equal(new DateTime(2026, 2, 24), g.Released);
        Assert.Null(g.Image);
        Assert.Null(GameCatalog.ReadSteam(7, JsonDocument.Parse("{\"7\":{\"success\":false}}").RootElement));
    }

    [Fact]
    public void PicksNewGamesOnly()
    {
        static string Row(int id, string date, string tags) => $"<a href=\"x\" data-ds-appid=\"{id}\" data-ds-descids=\"[{tags}]\"><div class=\"search_released responsive_secondrow\">\n {date} </div>";
        var html = Row(1, "Dec 3, 2026", "2,5") + Row(2, "Mar 25, 2013", "") + Row(3, "Dec 3, 2026", "3") + Row(4, "Coming soon", "") + Row(5, "Dec 30, 2026", "");
        Assert.Equal(new[] { 1 }, GameCatalog.NewIds(html, new DateTime(2026, 12, 11)));
    }

    [Fact]
    public void ReadsWindowsReleasesFromAnyStore()
    {
        const string text = "{|\n|-\n| October 29\n| ''[[Mouthwashing (video game)|Mouthwashing]]''\n| NS, PS4\n| Port\n|-\n| October 29\n| ''[[Phantom Blade Zero]]''\n| WIN, PS5\n| Original\n|-\n| October 30\n| ''[[Trinity Trigger]] DX''\n| WIN\n| Port\n|}";
        Assert.Equal(new[] { new GameCatalog.Release("Phantom Blade Zero", "Phantom Blade Zero", new(2026, 10, 29)), new("Trinity Trigger DX", null, new(2026, 10, 30)) },
            GameCatalog.ReadReleases(text, 2026));
    }

    [Theory]
    [InlineData("steam:230410", true)]
    [InlineData("steam:1/../x", false)]
    [InlineData("pcgw:Alan Wake 2", true)]
    [InlineData("https://example.com", false)]
    public void OnlyKnownAddresses(string target, bool allowed) => Assert.Equal(allowed, Shortcut.IsAllowedTarget(target));
}
