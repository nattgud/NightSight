using System.Globalization;

namespace NightSight.Fps;

/// <summary>Resultatet för en process sedan förra avläsningen.</summary>
public readonly record struct FrameSummary(int Frames, double Seconds, double Fps, double? Low1Fps, int Hitches, double? MaxFrameMs)
{
    /// <summary>Svarsraden i pipen: "OK frames seconds fps low1 hitches maxms" (punkt som decimaltecken, "-" = okänt).</summary>
    public string ToLine()
    {
        static string F(double? v) => v is { } x ? x.ToString("0.##", CultureInfo.InvariantCulture) : "-";
        return $"OK {Frames} {F(Seconds)} {F(Fps)} {F(Low1Fps)} {Hitches} {F(MaxFrameMs)}";
    }
}

/// <summary>
/// Räknar bildrutor per process. Varje händelsetyp (DXGI, D3D9 och grafikdrivrutinens olika present-händelser)
/// räknas för sig och den som gav flest bildrutor används – så att ett spel som syns i flera källor inte räknas dubbelt.
/// Trådsäker: händelser kommer från ETW-tråden, avläsningar från pipe-tråden.
/// </summary>
public sealed class FrameCounter
{
    public const int SourceCount = 8;

    /// <summary>Max antal sparade bildtider per källa och process mellan två avläsningar.</summary>
    public const int MaxIntervals = 30_000;

    private sealed class Source
    {
        public int Count;
        public long Last;
        public readonly List<float> Intervals = new();
    }

    private readonly object _gate = new();
    private readonly Dictionary<int, Source[]> _pids = new();
    private long _windowStartTicks;

    public FrameCounter(long nowTicks) => _windowStartTicks = nowTicks;

    /// <summary>En bildruta. <paramref name="time100ns"/> är händelsens tid i 100-nanosekunder.</summary>
    public void OnPresent(int pid, int source, long time100ns)
    {
        if ((uint)source >= SourceCount || pid <= 0) return;
        lock (_gate)
        {
            if (!_pids.TryGetValue(pid, out var sources))
            {
                if (_pids.Count >= 256) return; // skydd mot att minnet växer om många program ritar
                _pids[pid] = sources = new Source[SourceCount];
            }
            var s = sources[source] ??= new Source();
            s.Count++;
            if (s.Last != 0 && time100ns > s.Last && s.Intervals.Count < MaxIntervals)
            {
                s.Intervals.Add((float)((time100ns - s.Last) / 10_000.0));
            }
            s.Last = time100ns;
        }
    }

    /// <summary>
    /// Läser av en process sedan förra avläsningen och nollställer räknarna (för alla processer).
    /// <paramref name="nowTicks"/> och <paramref name="ticksPerSecond"/> kommer från en monoton klocka.
    /// </summary>
    public FrameSummary? Take(int pid, long nowTicks, long ticksPerSecond)
    {
        lock (_gate)
        {
            var seconds = (nowTicks - _windowStartTicks) / (double)ticksPerSecond;
            _windowStartTicks = nowTicks;
            Source? best = null;
            if (_pids.TryGetValue(pid, out var sources))
            {
                foreach (var s in sources)
                {
                    if (s is not null && (best is null || s.Count > best.Count)) best = s;
                }
            }
            var result = best is null || seconds <= 0 ? (FrameSummary?)null : Summarize(best.Count, seconds, best.Intervals);

            // Nollställ men behåll senaste tidpunkten så att nästa intervall blir rätt.
            foreach (var (p, list) in _pids.ToList())
            {
                var any = false;
                foreach (var s in list)
                {
                    if (s is null) continue;
                    if (s.Count > 0) any = true;
                    s.Count = 0;
                    s.Intervals.Clear();
                }
                if (!any) _pids.Remove(p); // ritade inget under perioden
            }
            return result;
        }
    }

    /// <summary>Snitt, 1 %-lägsta (snittet av de långsammaste 1 % bildrutorna) och tydliga hack.</summary>
    public static FrameSummary Summarize(int frames, double seconds, IReadOnlyList<float> intervals)
    {
        var fps = frames / seconds;
        if (intervals.Count < 10) return new FrameSummary(frames, seconds, fps, null, 0, null);

        var sorted = intervals.ToArray();
        Array.Sort(sorted);
        var median = sorted[sorted.Length / 2];
        var worstCount = Math.Max(1, sorted.Length / 100);
        double worstSum = 0;
        for (var i = sorted.Length - worstCount; i < sorted.Length; i++) worstSum += sorted[i];
        var low1 = 1000.0 / (worstSum / worstCount);

        // Ett hack: en bildruta som tar minst 2,5 gånger så lång tid som vanligt och som märks (över 1/30 s).
        var hitchLimit = Math.Max(median * 2.5, 1000.0 / 30);
        var hitches = 0;
        for (var i = sorted.Length - 1; i >= 0 && sorted[i] > hitchLimit; i--) hitches++;
        return new FrameSummary(frames, seconds, fps, low1, hitches, sorted[^1]);
    }
}
