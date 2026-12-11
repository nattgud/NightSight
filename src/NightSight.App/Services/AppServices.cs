using Serilog;
using NightSight.Core.Analysis;
using NightSight.Core.Fixes;
using NightSight.Core.Models;
using NightSight.Core.Monitoring;
using NightSight.Core.Platform;
using NightSight.Core.Platform.Windows;
using NightSight.Core.Storage;
using NightSight.Updater;

namespace NightSight.App.Services;

/// <summary>Samlar programmets delar (skapas en gång vid start).</summary>
public sealed class AppServices : IDisposable
{
    public SystemContext Ctx { get; }
    public IReadOnlyList<ICheck> Checks { get; }
    public ChangeManager Changes { get; }
    public IUserActivity Activity { get; } = new UserActivity();
    public MonitorHost Monitor { get; }
    public VelopackBackend UpdateBackend { get; }
    public UpdateService Updates { get; }

    public AppServices()
    {
        Ctx = WindowsSystem.Create();
        Checks = CheckCatalog.Create(Ctx, () => Stores.Settings.Load(), () => Stores.State.Load(), new ElevatedRunner());
        Changes = new ChangeManager(Stores.History, Checks);
        Monitor = new MonitorHost(Ctx, Activity, Checks);
        UpdateBackend = new VelopackBackend();
        Updates = new UpdateService(UpdateBackend, new GithubSignatureSource(), Stores.Settings, Stores.State);
    }

    public AppSettings Settings => Stores.Settings.Load();

    public void SaveSettings(AppSettings s) => Stores.Settings.Save(s);

    public T? Check<T>() where T : class, ICheck => Checks.OfType<T>().FirstOrDefault();

    /// <summary>Versionen som visas i gränssnittet.</summary>
    public string Version =>
        UpdateBackend.CurrentVersion
        ?? (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0");

    public void RecoverOnStartup()
    {
        try
        {
            if (Check<RefreshRateCheck>() is { } refresh) Changes.RecoverOnStartup(refresh);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Återställning vid start misslyckades");
        }
    }

    public void Dispose() => Monitor.Dispose();
}

/// <summary>Startar och stoppar övervakningen när inställningen ändras.</summary>
public sealed class MonitorHost : IDisposable
{
    private readonly SystemContext _ctx;
    private readonly IUserActivity _activity;
    private readonly IReadOnlyList<ICheck> _checks;
    private MonitorService? _service;

    public MonitorHost(SystemContext ctx, IUserActivity activity, IReadOnlyList<ICheck> checks)
    {
        _ctx = ctx;
        _activity = activity;
        _checks = checks;
    }

    public MonitorService? Service => _service;

    private SensorReader? _standalone;

    /// <summary>Sensorerna för hårdvarusidan. Delar instans med övervakningen när den körs.</summary>
    public ISensorReader Sensors => _service?.Sensors ?? (_standalone ??= new SensorReader());

    /// <summary>Stäng sensorerna när hårdvarusidan lämnas och övervakningen är av (sparar minne).</summary>
    public void ReleaseStandaloneSensors()
    {
        _standalone?.Dispose();
        _standalone = null;
    }

    public bool IsRunning => _service?.IsRunning == true;

    public event Action<MonitorSample>? SampleAdded;
    public event Action<MonitorAlert>? AlertRaised;
    public event Action? StateChanged;
    public event Action<GameSessionReport>? GameSessionEnded;

    public void Apply(bool enabled)
    {
        if (enabled && _service is null)
        {
            var sensors = _standalone ?? new SensorReader();
            _standalone = null; // lämnas över till övervakningen, som stänger den
            _service = new MonitorService(_ctx, new MonitorProbe(), sensors, _activity,
                () => Stores.Settings.Load(), Stores.State);
            _service.SampleAdded += s => SampleAdded?.Invoke(s);
            _service.AlertRaised += a => AlertRaised?.Invoke(a);
            _service.GameSessionEnded += r => GameSessionEnded?.Invoke(r);
            _service.DailyCheckRunner = ct => DailyCheck.RunAsync(_checks, Stores.State, DateTimeOffset.Now, ct);
            _service.Start();
            StateChanged?.Invoke();
        }
        else if (!enabled && _service is not null)
        {
            _service.Dispose();
            _service = null;
            StateChanged?.Invoke();
        }
    }

    public void Dispose()
    {
        _service?.Dispose();
        _service = null;
        ReleaseStandaloneSensors();
    }
}
