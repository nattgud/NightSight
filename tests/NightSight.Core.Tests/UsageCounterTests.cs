using NightSight.Core.Storage;
using NightSight.Core.Usage;
using Xunit;

namespace NightSight.Core.Tests;

public class UsageCounterTests
{
    private readonly AppSettings _settings = new();
    private readonly AppState _state = new();
    private readonly List<string> _sent = new();
    private bool _online = true;

    private UsageCounter Create(string version = "1.2.3") => new(() => _settings, () => _state, change => change(_state), version, (f, _) =>
    {
        if (!_online) throw new HttpRequestException("offline");
        _sent.Add(string.Join("&", f.Select(x => $"{x.Key}={x.Value}")));
        return Task.FromResult(true);
    });

    private static DateTimeOffset Day(int month, int day, int hour = 12) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Counts_once_a_day_and_marks_first_time_and_new_month()
    {
        var c = Create();
        await c.CountAsync(Day(11, 29));
        await c.CountAsync(Day(11, 29, 20));
        await c.CountAsync(Day(11, 30));
        await c.CountAsync(Day(12, 1));
        Assert.Equal(new[] { "v=1.2.3&m=1&n=1", "v=1.2.3", "v=1.2.3&m=1" }, _sent);
    }

    [Fact]
    public async Task Failed_count_is_retried_without_losing_the_first_time()
    {
        var c = Create();
        _online = false;
        Assert.False(await c.CountAsync(Day(12, 1)));
        _online = true;
        Assert.True(await c.CountAsync(Day(12, 1, 13)));
        Assert.Equal(new[] { "v=1.2.3&m=1&n=1" }, _sent);
    }

    [Fact]
    public async Task Nothing_is_sent_when_turned_off_or_from_a_local_build()
    {
        await Create("0.1.0").CountAsync(Day(12, 1));
        _settings.ShareUsageCount = false;
        await Create().CountAsync(Day(12, 1));
        Assert.Empty(_sent);
    }
}
