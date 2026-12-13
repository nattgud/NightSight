using Serilog;
using NightSight.Core.Checks;
using NightSight.Core.Platform;
using NightSight.Core.Platform.Windows;
using NightSight.Core.Storage;

namespace NightSight.Core.Monitoring;

/// <summary>
/// Bakgrundsövervakningen. Mäter var 10:e sekund och gör de tyngre mätningarna mer sällan,
/// så att den håller sig under 1 % processor och 100 MB minne.
/// Aviseringar visas aldrig medan ett spel körs i helskärm – de sparas och visas efteråt.
/// </summary>
public sealed class MonitorService : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    private const int MemoryEveryTicks = 6;     // 1 minut
    private const int GpuEveryTicks = 3;        // 30 sekunder
    private const int EventLogEveryTicks = 60;  // 10 minuter
    private static readonly TimeSpan PcieEvery = TimeSpan.FromMinutes(10);
    private const int MaxRecentAlerts = 50;

    private readonly SystemContext _ctx;
    private readonly IMonitorProbe _probe;
    private readonly ISensorReader _sensors;
    private readonly IUserActivity _activity;
    private readonly Func<AppSettings> _settings;
    private readonly DataStore<AppState> _state;
    private readonly MonitorEngine _engine;
    private readonly Queue<MonitorAlert> _deferred = new();
    private readonly List<MonitorAlert> _recent = new();
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private long _tick;
    private DateTimeOffset _lastPcie = DateTimeOffset.MinValue;
    private readonly GameSessionTracker _games;
    private readonly DangerState _danger = new();
    private ForegroundApp? _foreground;
    public const int MaxStoredSessions = 20;
    private const int DailyEveryTicks = 30;     // 5 minuter: är dygnskontrollen dags?
    private Task? _daily;
    private readonly System.Collections.Concurrent.ConcurrentQueue<MonitorAlert> _dailyAlerts = new();

    /// <summary>Dygnskontrollen (sätts av appen, som har kontrollerna). Körs i bakgrunden, aldrig under spel.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<MonitorAlert>>>? DailyCheckRunner { get; set; }

    public MonitorService(SystemContext ctx, IMonitorProbe probe, ISensorReader sensors, IUserActivity activity,
        Func<AppSettings> settings, DataStore<AppState> state)
    {
        _ctx = ctx;
        _probe = probe;
        _sensors = sensors;
        _activity = activity;
        _settings = settings;
        _state = state;
        _engine = new MonitorEngine(() => _settings().Monitor);
        _games = new GameSessionTracker(() => _settings().Monitor.GpuTempWarningC, SafeHybrid(ctx));
    }

    private static bool SafeHybrid(SystemContext ctx)
    {
        try
        {
            return ctx.Machine.IsLaptop && ctx.Machine.IsHybridGraphics;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Spelet som körs just nu (null om inget).</summary>
    public string? CurrentGame => _games.CurrentGame;

    /// <summary>Mätningar i pågående spelsession (efter uppvärmningen).</summary>
    public int GameMeasured => _games.Measured;

    public ShortSession? LastTooShortGame => _games.LastTooShort;

    /// <summary>Senaste FPS-avläsningen under pågående spel (null om ingen).</summary>
    public FrameWindow? LiveFrames { get; private set; }

    /// <summary>Sensorerna, för hårdvarusidans fläktar och klockor (samma instans, ingen dubbel drivrutin).</summary>
    public ISensorReader Sensors => _sensors;

    /// <summary>Utlöses när en spelsession är slut och har bedömts.</summary>
    public event Action<GameSessionReport>? GameSessionEnded;

    /// <summary>Senaste timmen (360 mätpunkter).</summary>
    public RingBuffer<MonitorSample> Samples { get; } = new(360);

    public MonitorSample? Latest { get; private set; }

    public event Action<MonitorSample>? SampleAdded;

    /// <summary>Utlöses när en avisering ska visas (aldrig under helskärmsspel).</summary>
    public event Action<MonitorAlert>? AlertRaised;

    public bool IsRunning => _loop is { IsCompleted: false };

    public IReadOnlyList<MonitorAlert> RecentAlerts
    {
        get { lock (_gate) return _recent.ToList(); }
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(() => RunAsync(ct), ct);
        Log.Information("Övervakningen startad");
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        try
        {
            // Ett spel som pågår när övervakningen stängs av bedöms med det som hunnit mätas.
            if (_games.Flush() is { } r && _settings().Monitor.GameSessionReports) StoreSession(r);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Spelsessionen kunde inte sparas vid stopp");
        }
        Log.Information("Övervakningen stoppad");
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval);
        // Första mätningen sätter bara utgångsvärden för processorberäkningen.
        SafeTick();
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                SafeTick();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SafeTick()
    {
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Övervakningssteget misslyckades");
        }
    }

    internal void Tick()
    {
        var tick = _tick++;
        var s = _settings().Monitor;
        var now = _ctx.Clock.Now;
        var fullscreen = _activity.IsFullscreenAppRunning();
        var idle = !fullscreen && _activity.IdleTime >= TimeSpan.FromMinutes(s.IdleMinutes);

        var cpu = _probe.TotalCpuPercent();
        var mem = _probe.MemoryLoadPercent();
        var sensors = _sensors.Read();
        var sample = new MonitorSample(now, cpu, mem, sensors.GpuLoadPercent, sensors.CpuTempC, sensors.GpuTempC);
        Samples.Add(sample);
        Latest = sample;
        SampleAdded?.Invoke(sample);

        var alerts = new List<MonitorAlert>();
        alerts.AddRange(_engine.EvaluateCpu(now, idle, idle ? _probe.ProcessCpu() : Array.Empty<ProcessCpu>()));
        if (tick % MemoryEveryTicks == 0)
        {
            alerts.AddRange(_engine.EvaluateMemory(now, mem, _probe.ProcessMemory()));
            alerts.AddRange(_engine.EvaluateWrites(now, _probe.ProcessWrites(), _probe.SsdWritten()));
        }
        if (idle && tick % GpuEveryTicks == 0)
        {
            alerts.AddRange(_engine.EvaluateGpu(now, true, _probe.ProcessGpu(), _probe.HasVisibleWindow));
        }
        else if (!idle)
        {
            _engine.EvaluateGpu(now, false, Array.Empty<ProcessGpu>(), _ => true);
        }
        alerts.AddRange(_engine.EvaluateTemperatures(now, sensors));

        // Spelanalys: körs på samma mätning, bara förgrundsprocessen läses extra (och bara i helskärm).
        var maxCore = _probe.MaxCoreCpuPercent();
        if (fullscreen)
        {
            if (!_games.IsActive || tick % 6 == 0) _foreground = _activity.GetForegroundApp();
        }
        else
        {
            _foreground = null;
        }
        var wasActive = _games.IsActive ? _games.CurrentPid : 0;
        var game = GameExtras(tick, fullscreen, mem);
        var report = _games.Feed(now, fullscreen, _foreground, new GameSample(cpu, maxCore, mem, sensors.GpuLoadPercent,
            sensors.VramUsedMb, sensors.VramTotalMb, sensors.CpuTempC, sensors.GpuTempC, sensors.GpuThermalThrottling,
            game.Cores, game.PrivateBytes, game.Gpu, game.Vram, game.Frames));
        if (_games.IsActive && _games.CurrentPid != wasActive)
        {
            // Ny session: skärmens uppdateringsfrekvens och FPS-mätaren (startas utan fråga om den är godkänd).
            _games.NoteRefreshRate(RefreshRateOfForeground());
            if (_settings().Monitor.FpsMeasurement) FpsHelper.EnsureRunning();
        }
        if (game.Stats is { } st) _games.NoteMemory(mem, st.TopOthers);
        LiveFrames = _games.IsActive && game.Frames is { Frames: > 0 } fw ? fw : _games.IsActive ? LiveFrames : null;
        if (report is not null && s.GameSessionReports)
        {
            alerts.Add(StoreSession(report));
        }

        if (sensors.GpuLoadPercent >= 60 && now - _lastPcie >= PcieEvery)
        {
            _lastPcie = now;
            RecordPcie(now, (int)sensors.GpuLoadPercent.Value);
        }

        if (tick % EventLogEveryTicks == 0)
        {
            alerts.AddRange(CheckEventLog(now));
        }

        while (_dailyAlerts.TryDequeue(out var da)) alerts.Add(da);
        if (tick % DailyEveryTicks == 12 && s.DailyCheck && !fullscreen && !_games.IsActive) StartDailyIfDue(now);

        // Ljusslingan blinkar direkt, även mitt i ett helskärmsspel där aviseringar väntar.
        if (s.NanoleafWarning && (_danger.ShouldBlink(now, sensors, s) | alerts.Any(a => a.HardwareDanger))) _ = Task.Run(DangerLight.BlinkAsync);

        Dispatch(alerts, fullscreen);
    }

    private void StartDailyIfDue(DateTimeOffset now)
    {
        if (DailyCheckRunner is not { } runner || _daily is { IsCompleted: false } || _cts is not { } cts) return;
        if (!DailyCheck.IsDue(_state.Load(), now)) return;
        _daily = Task.Run(async () =>
        {
            try
            {
                foreach (var a in await runner(cts.Token).ConfigureAwait(false)) _dailyAlerts.Enqueue(a);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Dygnskontrollen misslyckades");
            }
        });
    }

    private readonly record struct GameExtra(GameProcessStats? Stats, double? Cores, long? PrivateBytes, double? Gpu, double? Vram, FrameWindow? Frames);

    /// <summary>Mätningar av själva spelprocessen. Görs bara i helskärm; grafikräknarna läses var 20:e sekund.</summary>
    private GameExtra GameExtras(long tick, bool fullscreen, double mem)
    {
        if (!fullscreen || _foreground is not { } fg || GameSessionTracker.NotGames.Contains(fg.Name)) return default;
        try
        {
            var stats = _probe.GameProcess(fg.Pid);
            double? gpu = null, vram = null;
            if (tick % 2 == 0)
            {
                gpu = _probe.ProcessGpu().Where(p => p.Pid == fg.Pid).Select(p => (double?)p.Percent).FirstOrDefault();
                vram = _probe.ProcessVramMb(fg.Pid);
            }
            FrameWindow? frames = null;
            if (_settings().Monitor.FpsMeasurement && FpsHelper.Status == FpsHelperStatus.Ready)
            {
                frames = FpsHelper.Read(fg.Pid);
                if (frames is null) FpsHelper.EnsureRunning(); // har den avslutats? starta igen (högst var 30:e sekund)
            }
            return new GameExtra(stats, stats?.CpuCores, stats?.PrivateBytes, gpu, vram, frames);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Spelprocessen kunde inte mätas");
            return default;
        }
    }

    private int? RefreshRateOfForeground()
    {
        try
        {
            var name = _activity.ForegroundDisplayName();
            var displays = _ctx.Displays.GetDisplays();
            var d = displays.FirstOrDefault(x => string.Equals(x.DeviceName, name, StringComparison.OrdinalIgnoreCase))
                    ?? displays.FirstOrDefault(x => x.IsPrimary);
            return d?.Current.RefreshHz;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Skärmens uppdateringsfrekvens kunde inte läsas");
            return null;
        }
    }

    private void Dispatch(List<MonitorAlert> alerts, bool fullscreen)
    {
        lock (_gate)
        {
            foreach (var a in alerts)
            {
                Log.Information("Avisering: {Title} – {Message}", a.Title, a.Message);
                _recent.Insert(0, a);
                _deferred.Enqueue(a);
            }
            if (_recent.Count > MaxRecentAlerts) _recent.RemoveRange(MaxRecentAlerts, _recent.Count - MaxRecentAlerts);
            if (fullscreen) return;
        }
        while (true)
        {
            MonitorAlert next;
            lock (_gate)
            {
                if (_deferred.Count == 0) break;
                next = _deferred.Dequeue();
            }
            AlertRaised?.Invoke(next);
        }
    }

    private MonitorAlert StoreSession(GameSessionReport r)
    {
        Log.Information("Spelsession {Game}: {Verdict} (GPU {Gpu:0}, CPU {Cpu:0}, kärna {Core:0}, spelet {Cores:0.0} kärnor, FPS {Fps:0} / 1 % {Low:0} / hack {Hitches}, {Hz} Hz)",
            r.Game, r.Verdict, r.GpuAvg, r.CpuAvg, r.MaxCoreAvg, r.GameCpuCores, r.FpsAvg, r.FpsLow1, r.Hitches, r.RefreshHz);
        _state.Update(st =>
        {
            st.GameSessions.Insert(0, r);
            if (st.GameSessions.Count > MaxStoredSessions) st.GameSessions.RemoveRange(MaxStoredSessions, st.GameSessions.Count - MaxStoredSessions);
        });
        GameSessionEnded?.Invoke(r);
        return new MonitorAlert("game:" + r.Start.ToUnixTimeSeconds(), AlertKind.GameSession,
            L.T($"Spelsession: {r.Game}", $"Game session: {r.Game}") + " – " + r.Title, r.Summary, r.Advice, r.End);
    }

    /// <summary>Sparar PCIe-länken medan grafikkortet arbetar (används av analysen).</summary>
    private void RecordPcie(DateTimeOffset now, int util)
    {
        try
        {
            var gpu = _ctx.Machine.Gpus.FirstOrDefault(g => !g.IsIntegrated && g.PnpDeviceId is not null);
            if (gpu is null) return;
            PcieObservation? obs = null;
            var nv = gpu.Vendor == GpuVendor.Nvidia ? _ctx.Gpu.GetNvidiaGpus().FirstOrDefault() : null;
            if (nv is { PcieGenCurrent: { } gc, PcieGenMax: { } gm, PcieWidthCurrent: { } wc, PcieWidthMax: { } wm })
            {
                obs = new PcieObservation { GpuName = gpu.Name, GenCurrent = gc, GenMax = gm, WidthCurrent = wc, WidthMax = wm };
            }
            else if (_ctx.Gpu.GetPcieLink(gpu.PnpDeviceId!) is { } link)
            {
                obs = new PcieObservation { GpuName = gpu.Name, GenCurrent = link.GenCurrent, GenMax = link.GenMax, WidthCurrent = link.WidthCurrent, WidthMax = link.WidthMax };
            }
            if (obs is null || obs.GenCurrent <= 0 || obs.WidthCurrent <= 0) return;
            obs.UtilizationPercent = util;
            obs.Time = now;
            _state.Update(st => st.PcieUnderLoad = obs);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "PCIe-mätning misslyckades");
        }
    }

    private IReadOnlyList<MonitorAlert> CheckEventLog(DateTimeOffset now)
    {
        var since = _state.Load().LastEventLogCheck;
        _state.Update(st => st.LastEventLogCheck = now);
        if (since is null) return Array.Empty<MonitorAlert>(); // första gången: bara utgångsläge

        var window = now - since.Value;
        if (window > TimeSpan.FromDays(1)) window = TimeSpan.FromDays(1);
        if (window <= TimeSpan.Zero) return Array.Empty<MonitorAlert>();
        var found = new Dictionary<EventQueries.EventKind, IReadOnlyList<EventEntry>>();
        foreach (var kind in EventQueries.All)
        {
            try
            {
                // Defender-fynd som var för nya förra gången tas med nu.
                var grace = kind == EventQueries.Defender ? MonitorEngine.DefenderGrace : TimeSpan.Zero;
                var events = EventQueries.Read(_ctx.EventLog, kind, window + grace + TimeSpan.FromMinutes(1))
                    .Where(e => e.Time > since.Value - grace)
                    .ToList();
                if (events.Count > 0) found[kind] = events;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Händelseloggen kunde inte läsas för {Kind}", kind.Key);
            }
        }
        return _engine.EvaluateEvents(now, found);
    }

    public void Dispose()
    {
        Stop();
        _sensors.Dispose();
    }
}
