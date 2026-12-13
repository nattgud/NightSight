using NightSight.Core;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;
using Serilog;
using NightSight.App.Dialogs;
using NightSight.App.Services;
using NightSight.App.ViewModels;
using NightSight.Core.Models;
using NightSight.Core.Storage;
using NightSight.Updater;

namespace NightSight.App;

public partial class App : Application
{
    private readonly string[] _args;
    private AppServices? _services;
    private TrayService? _tray;
    private UpdateCoordinator? _updates;
    private readonly CancellationTokenSource _usage = new();
    private MainViewModel? _vm;
    private MainWindow? _window;
    private EventWaitHandle? _showEvent;
    private bool _exiting;
    private int _errorShown;

    public App(string[] args) => _args = args;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Tal och datum formateras efter valt språk i hela gränssnittet.
        var culture = L.Culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));

        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Fatal(ev.ExceptionObject as Exception, "Ohanterat fel");
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            Log.Error(ev.Exception, "Ohanterat fel i bakgrunden");
            ev.SetObserved();
        };

        _services = new AppServices();
        _services.RecoverOnStartup();
        Log.Information("NightSight {Version} startar", _services.Version);

        _tray = new TrayService(() => _services.Settings.Monitor);
        _updates = new UpdateCoordinator(_services, _tray);
        // Tillverkarprogram läses i bakgrunden så att knapparna är klara när de behövs.
        _ = Task.Run(() => NightSight.Core.Models.VendorApps.Installed);
        _vm = new MainViewModel(_services, manual => _updates.CheckAndOfferAsync(manual));

        _tray.OpenRequested += ShowWindow;
        _tray.AnalyzeRequested += () =>
        {
            ShowWindow();
            _vm.Navigate("overview");
            _ = _vm.Analysis.RunAsync();
        };
        _tray.MonitoringToggled += on => _vm.Monitor.IsEnabled = on;
        _tray.CheckUpdatesRequested += async () =>
        {
            var text = await _updates.CheckAndOfferAsync(true);
            if (!text.StartsWith("Version", StringComparison.Ordinal)) _tray.Notify("NightSight", text, "settings", null);
        };
        _tray.ExitRequested += ExitApp;

        _services.Monitor.StateChanged += () => Dispatcher.BeginInvoke(() => _tray.SetMonitoring(_services.Monitor.IsRunning));
        _services.Monitor.AlertRaised += a => Dispatcher.BeginInvoke(() => OnAlert(a));
        _services.Monitor.Apply(_services.Settings.Monitor.Enabled);
        _tray.SetMonitoring(_services.Monitor.IsRunning);

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        ListenForShowRequests();

        HandleUpdateState();
        _ = _vm.Analysis.RestoreAsync();

        if (!_args.Contains("--minimized")) ShowWindow();
        else TrimMemory();
        _updates.Start();
        var counter = new NightSight.Core.Usage.UsageCounter(() => _services.Settings, () => NightSight.Core.Storage.Stores.State.Load(),
            change => NightSight.Core.Storage.Stores.State.Update(change), _services.Version);
        _ = Task.Run(() => counter.LoopAsync(_usage.Token));
    }

    /// <summary>
    /// Skapar huvudfönstret. När det stängs medan övervakningen körs släpps hela fönstret,
    /// så att NightSight bara tar lite minne i meddelandefältet.
    /// </summary>
    private MainWindow CreateWindow()
    {
        var w = new MainWindow { DataContext = _vm };
        // Öppnas fönstret igen på en sida med livevärden ska de starta igen.
        if (_vm is not null) w.Loaded += (_, _) => _vm.Navigate(_vm.CurrentKey);
        w.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, w)) _window = null;
            if (_vm is not null)
            {
                _vm.Monitor.IsVisible = false;
                _vm.Hardware.Hide();
            }
            if (_exiting) return;
            if (_services!.Monitor.IsRunning)
            {
                // Övervakningen fortsätter från meddelandefältet.
                TrimMemory();
            }
            else
            {
                ExitApp();
            }
        };
        MainWindow = w;
        return w;
    }

    private static void TrimMemory()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        try
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            EmptyWorkingSet(self.Handle);
        }
        catch
        {
        }
    }

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    /// <summary>Hanterar läget efter en uppdatering eller en automatisk återställning.</summary>
    private void HandleUpdateState()
    {
        var services = _services!;
        var current = services.Version;
        var state = Stores.State.Load();

        var rolledBack = ArgValue(RollbackGuard.RolledBackArg);
        if (rolledBack is not null)
        {
            Stores.State.Update(s => s.PendingUpdate = null);
            if (AppVersion.TryParse(rolledBack, out var rb)) services.Updates.SkipVersion(rb!);
            _vm!.Overview.Banner = L.T($"Version {rolledBack} startade inte som den skulle, så NightSight gick tillbaka till version {current}. Versionen hoppas över tills en nyare finns.", $"Version {rolledBack} did not start as it should, so NightSight went back to version {current}. That version is skipped until a newer one is available.");
            DialogHost.Message(L.T("Uppdateringen återställdes", "The update was reverted"),
                L.T($"Version {rolledBack} kunde inte starta inom 60 sekunder. NightSight har därför återställt version {current} och dina inställningar är orörda.\n\nDen versionen hoppas över. Du får en fråga igen när en nyare version finns.", $"Version {rolledBack} could not start within 60 seconds. NightSight has therefore restored version {current} and your settings are untouched.\n\nThat version is skipped. You will be asked again when a newer version is available."),
                MessageKind.Warning);
        }
        else if (state.PendingUpdate is { } pending)
        {
            if (AppVersion.TryParse(current, out var cur) && AppVersion.TryParse(pending.ToVersion, out var to) && cur!.CompareTo(to!) == 0)
            {
                RollbackGuard.MarkHealthy(current);
                Stores.State.Update(s => s.PendingUpdate = null);
                _vm!.Overview.Banner = L.T($"Uppdaterad till version {current}.", $"Updated to version {current}.");
                _tray!.Notify("NightSight", L.T($"Uppdaterad till version {current}.", $"Updated to version {current}."), "settings", Core.Monitoring.NotificationTypes.Updates);
                Log.Information("Uppdaterad från {From} till {To}", pending.FromVersion, current);
            }
            else if (DateTimeOffset.Now - pending.StartedAt > TimeSpan.FromMinutes(10))
            {
                // Uppdateringen blev aldrig av (t.ex. avbruten). Glöm den.
                Stores.State.Update(s => s.PendingUpdate = null);
            }
        }

        if (Stores.State.Load().PendingUpdate is null) RollbackGuard.CleanupOldCopies();
        if (state.LastRunVersion != current) Stores.State.Update(s => s.LastRunVersion = current);
    }

    private string? ArgValue(string name)
    {
        var i = Array.IndexOf(_args, name);
        return i >= 0 && i + 1 < _args.Length ? _args[i + 1] : null;
    }

    private void OnAlert(Core.Monitoring.MonitorAlert alert)
    {
        _tray?.Notify(alert.Title, alert.Message, AlertTarget(alert), Core.Monitoring.NotificationTypes.Of(alert.Kind), warning: true, steps: alert.Steps, onClick: () =>
        {
            if (alert.Kind == Core.Monitoring.AlertKind.Security)
            {
                // Defender-larm: öppna skyddshistoriken direkt, där finns allt om hotet.
                Services.ShortcutLauncher.Open("windowsdefender://threat");
                return;
            }
            ShowWindow();
            if (alert.Kind == Core.Monitoring.AlertKind.DailyCheck) _vm?.OpenFreshFindings();
            else _vm?.Navigate("monitor");
        });
    }

    private static string AlertTarget(Core.Monitoring.MonitorAlert alert) => alert.Kind switch
    {
        Core.Monitoring.AlertKind.Security => "url:windowsdefender://threat",
        Core.Monitoring.AlertKind.DailyCheck => "findings",
        _ => "monitor",
    };

    /// <summary>På bärbara datorer: lämnas laddaren återställs ett energischema som NightSight har ändrat.</summary>
    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange || _services is null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var s = _services;
                if (!s.Ctx.Machine.IsLaptop || s.Ctx.Power.GetStatus().OnAc) return;
                var active = s.Changes.GetHistory().FirstOrDefault(r => r.CheckId == "power-plan" && r.State == ChangeState.Applied);
                if (active is null) return;
                await s.Changes.UndoAsync(active.Id);
                Log.Information("Laddaren drogs ur – energischemat återställdes");
                _ = Dispatcher.BeginInvoke(() => _tray?.Notify(L.T("Energischemat återställt", "Power plan restored"),
                    L.T("Laddaren drogs ur, så NightSight gick tillbaka till ditt tidigare energischema för att spara batteri.", "The charger was unplugged, so NightSight went back to your previous power plan to save battery."), "history", Core.Monitoring.NotificationTypes.Power));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Energischemat kunde inte återställas vid batteridrift");
            }
        });
    }

    private void ListenForShowRequests()
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    _showEvent.WaitOne();
                    if (_exiting) return;
                    Dispatcher.BeginInvoke(ShowWindow);
                }
                catch
                {
                    return;
                }
            }
        }) { IsBackground = true, Name = "NightSight.Show" };
        t.Start();
    }

    private void ShowWindow()
    {
        _window ??= CreateWindow();
        if (!_window.IsVisible) _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _vm?.Navigate(_vm.CurrentKey);
    }

    /// <summary>Startar om NightSight (används efter språkbyte).</summary>
    public void Restart()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is not null) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, Program.RestartArg) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Kunde inte starta om");
        }
        ExitApp();
    }

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _updates?.Stop();
            _usage.Cancel();
            _services?.Dispose();
            Core.Monitoring.DangerLight.Stop();
            _tray?.Dispose();
            _window?.Close();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Fel vid avslut");
        }
        Shutdown();
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Ohanterat fel i gränssnittet");
        e.Handled = true;
        // Visa bara ett meddelande åt gången.
        if (Interlocked.Exchange(ref _errorShown, 1) == 1) return;
        try
        {
            DialogHost.Message(L.T("Något gick fel", "Something went wrong"),
                L.T("Ett oväntat fel inträffade, men NightSight fortsätter att köra. Om det upprepas: starta om programmet. Detaljer finns i loggfilen under Inställningar → Öppna loggmappen.", "An unexpected error occurred, but NightSight keeps running. If it happens again: restart the program. Details are in the log file under Settings → Open the log folder."),
                MessageKind.Error);
        }
        finally
        {
            Interlocked.Exchange(ref _errorShown, 0);
        }
    }
}
