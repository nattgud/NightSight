namespace NightSight.Core.Monitoring;

/// <summary>Håller reda på när ett värde har legat över en tröskel utan avbrott.</summary>
public sealed class SustainedDetector
{
    private readonly Dictionary<string, DateTimeOffset> _since = new();

    /// <summary>Returnerar sant när villkoret har varit uppfyllt i minst <paramref name="duration"/>.</summary>
    public bool Update(string key, bool conditionMet, DateTimeOffset now, TimeSpan duration)
    {
        if (!conditionMet)
        {
            _since.Remove(key);
            return false;
        }
        if (!_since.TryGetValue(key, out var start))
        {
            _since[key] = now;
            return duration <= TimeSpan.Zero;
        }
        return now - start >= duration;
    }

    public void Reset(string key) => _since.Remove(key);

    public void RetainOnly(IEnumerable<string> keys)
    {
        var keep = keys.ToHashSet();
        foreach (var k in _since.Keys.Where(k => !keep.Contains(k)).ToList()) _since.Remove(k);
    }
}

/// <summary>Upptäcker processer vars minnesanvändning stadigt ökar (misstänkt minnesläcka).</summary>
public sealed class LeakDetector
{
    private readonly Dictionary<string, List<(DateTimeOffset Time, double Mb)>> _samples = new();
    private readonly TimeSpan _window;

    public LeakDetector(TimeSpan? window = null) => _window = window ?? TimeSpan.FromHours(2);

    public void Add(string key, DateTimeOffset time, double mb)
    {
        if (!_samples.TryGetValue(key, out var list)) _samples[key] = list = new();
        list.Add((time, mb));
        list.RemoveAll(s => time - s.Time > _window);
    }

    public void RetainOnly(IEnumerable<string> keys)
    {
        var keep = keys.ToHashSet();
        foreach (var k in _samples.Keys.Where(k => !keep.Contains(k)).ToList()) _samples.Remove(k);
    }

    public sealed record LeakResult(double SlopeMbPerHour, double RSquared, double FirstMb, double LastMb, TimeSpan Span);

    /// <summary>Linjär regression över fönstret. Null om underlaget är för litet.</summary>
    public LeakResult? Evaluate(string key, TimeSpan minSpan)
    {
        if (!_samples.TryGetValue(key, out var list) || list.Count < 10) return null;
        var span = list[^1].Time - list[0].Time;
        if (span < minSpan) return null;
        return Regress(list);
    }

    internal static LeakResult Regress(IReadOnlyList<(DateTimeOffset Time, double Mb)> list)
    {
        var t0 = list[0].Time;
        var xs = list.Select(s => (s.Time - t0).TotalHours).ToArray();
        var ys = list.Select(s => s.Mb).ToArray();
        var mx = xs.Average();
        var my = ys.Average();
        double sxy = 0, sxx = 0, syy = 0;
        for (var i = 0; i < xs.Length; i++)
        {
            sxy += (xs[i] - mx) * (ys[i] - my);
            sxx += (xs[i] - mx) * (xs[i] - mx);
            syy += (ys[i] - my) * (ys[i] - my);
        }
        var slope = sxx == 0 ? 0 : sxy / sxx;
        var r2 = sxx == 0 || syy == 0 ? 0 : sxy * sxy / (sxx * syy);
        return new LeakResult(slope, r2, ys[0], ys[^1], list[^1].Time - t0);
    }

    /// <summary>En stadig ökning: tydlig lutning, bra linjär passning och faktisk tillväxt.</summary>
    public static bool IsLeak(LeakResult r, double thresholdMbPerHour) =>
        r.SlopeMbPerHour >= thresholdMbPerHour && r.RSquared >= 0.8 && r.LastMb - r.FirstMb >= 200;
}

/// <summary>Begränsar hur ofta samma avisering visas.</summary>
public sealed class AlertThrottle
{
    private readonly Dictionary<string, DateTimeOffset> _last = new();

    public bool ShouldAlert(string key, DateTimeOffset now, TimeSpan cooldown)
    {
        if (_last.TryGetValue(key, out var t) && now - t < cooldown) return false;
        _last[key] = now;
        return true;
    }
}

/// <summary>Ringbuffert för grafer (senaste timmen).</summary>
public sealed class RingBuffer<T>
{
    private readonly T[] _items;
    private int _start;
    private int _count;
    private readonly object _gate = new();

    public RingBuffer(int capacity) => _items = new T[capacity];

    public void Add(T item)
    {
        lock (_gate)
        {
            var idx = (_start + _count) % _items.Length;
            _items[idx] = item;
            if (_count < _items.Length) _count++;
            else _start = (_start + 1) % _items.Length;
        }
    }

    public IReadOnlyList<T> Snapshot()
    {
        lock (_gate)
        {
            var list = new List<T>(_count);
            for (var i = 0; i < _count; i++) list.Add(_items[(_start + i) % _items.Length]);
            return list;
        }
    }
}
