using NightSight.Core;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using NightSight.App.Dialogs;
using NightSight.App.Services;
using NightSight.Core.Checks;
using NightSight.Core.Fixes;
using NightSight.Core.Monitoring;
using NightSight.Core.Storage;

namespace NightSight.App.ViewModels;

public sealed partial class MonitorViewModel : ObservableObject
{
    private readonly AppServices _services;

    public MonitorViewModel(AppServices services)
    {
        _services = services;
        _isEnabled = services.Settings.Monitor.Enabled;
        services.Monitor.SampleAdded += s => Application.Current?.Dispatcher.BeginInvoke(() => OnSample(s));
        services.Monitor.AlertRaised += _ => Application.Current?.Dispatcher.BeginInvoke(RefreshAlerts);
        services.Monitor.GameSessionEnded += _ => Application.Current?.Dispatcher.BeginInvoke(RefreshSessions);
        LoadFpsStatus();
        services.Monitor.StateChanged += () => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            IsEnabled = services.Monitor.IsRunning;
            Refresh();
        });
    }

    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private string _cpuText = "–";
    [ObservableProperty] private string _memText = "–";
    [ObservableProperty] private string _gpuText = "–";
    [ObservableProperty] private string _cpuTempText = "–";
    [ObservableProperty] private string _gpuTempText = "–";
    [ObservableProperty] private IReadOnlyList<double?> _cpuSeries = Array.Empty<double?>();
    [ObservableProperty] private IReadOnlyList<double?> _memSeries = Array.Empty<double?>();
    [ObservableProperty] private IReadOnlyList<double?> _gpuSeries = Array.Empty<double?>();
    [ObservableProperty] private IReadOnlyList<double?> _tempSeries = Array.Empty<double?>();
    [ObservableProperty] private IReadOnlyList<double?> _gpuTempSeries = Array.Empty<double?>();
    public ObservableCollection<MonitorAlert> Alerts { get; } = new();
    public ObservableCollection<GameSessionItem> Sessions { get; } = new();
    [ObservableProperty] private string? _currentGame;
    [ObservableProperty] private string _gameProgress = "";
    [ObservableProperty] private string? _tooShortText;
    [ObservableProperty] private bool _hasSessions;

    // ---- FPS-mätning ----
    [ObservableProperty] private FpsHelperStatus? _fpsStatus;
    [ObservableProperty] private bool _fpsBusy;
    [ObservableProperty] private string? _fpsMessage;

    public bool FpsAvailable => FpsHelper.IsShipped;
    public bool FpsNeedsApproval => FpsAvailable && FpsStatus is FpsHelperStatus.NotInstalled or FpsHelperStatus.Outdated;
    public bool FpsReady => FpsAvailable && FpsStatus == FpsHelperStatus.Ready;

    public string FpsApprovalText => FpsStatus == FpsHelperStatus.Outdated
        ? L.T("FPS-mätaren har uppdaterats och behöver godkännas en gång till. Därefter startar den automatiskt igen när du spelar.",
              "The FPS meter has been updated and needs to be approved once more. After that it starts automatically again when you play.")
        : L.T("Mät bilder per sekund i spel, med 1 % lägsta och hack. Windows frågar om administratörsbehörighet en gång – sedan startar mätningen automatiskt när du spelar och stängs när du slutar, utan fler frågor.",
              "Measure frames per second in games, with 1 % lows and stutter. Windows asks for administrator permission once – after that measuring starts automatically when you play and stops when you quit, with no further prompts.");

    partial void OnFpsStatusChanged(FpsHelperStatus? value)
    {
        OnPropertyChanged(nameof(FpsNeedsApproval));
        OnPropertyChanged(nameof(FpsReady));
        OnPropertyChanged(nameof(FpsApprovalText));
    }

    private void LoadFpsStatus()
    {
        if (!FpsHelper.IsShipped) return;
        Task.Run(() =>
        {
            var st = FpsHelper.Status;
            Application.Current?.Dispatcher.BeginInvoke(() => FpsStatus = st);
        });
    }

    [RelayCommand]
    private Task EnableFps() => RunFpsHelper("install-fps");

    [RelayCommand]
    private Task DisableFps() => RunFpsHelper("remove-fps");

    private async Task RunFpsHelper(string command)
    {
        if (FpsBusy) return;
        FpsBusy = true;
        FpsMessage = null;
        try
        {
            var (outcome, result) = await new ElevatedRunner().RunAsync(command, Guid.NewGuid(), CancellationToken.None);
            FpsStatus = await Task.Run(FpsHelper.Refresh);
            FpsMessage = outcome switch
            {
                ElevationOutcome.Success => null,
                ElevationOutcome.Cancelled => L.T("Godkännandet avbröts – inget ändrades.", "The approval was cancelled – nothing was changed."),
                _ => result?.Message ?? L.T("Det gick inte. Försök igen, eller starta om datorn och försök sedan.", "It did not work. Try again, or restart the PC and then try."),
            };
            if (outcome == ElevationOutcome.Success && command == "install-fps" && _services.Monitor.Service?.CurrentGame is not null)
            {
                FpsHelper.EnsureRunning();
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "FPS-mätaren kunde inte ändras");
            FpsMessage = L.T("Det gick inte. Försök igen.", "It did not work. Try again.");
        }
        finally
        {
            FpsBusy = false;
        }
    }

    /// <summary>Uppdatera bara graferna när fönstret syns (sparar processorkraft).</summary>
    public bool IsVisible { get; set; }

    partial void OnIsEnabledChanged(bool value)
    {
        var s = _services.Settings;
        if (s.Monitor.Enabled != value)
        {
            s.Monitor.Enabled = value;
            _services.SaveSettings(s);
        }
        _services.Monitor.Apply(value);
    }

    private void OnSample(MonitorSample s)
    {
        if (!IsVisible) return;
        Refresh();
    }

    public void Refresh()
    {
        RefreshSessions();
        var svc = _services.Monitor.Service;
        if (svc is null)
        {
            CurrentGame = null;
            TooShortText = null;
            CpuText = MemText = GpuText = CpuTempText = GpuTempText = "–";
            CpuSeries = MemSeries = GpuSeries = TempSeries = GpuTempSeries = Array.Empty<double?>();
            return;
        }
        var samples = svc.Samples.Snapshot();
        CpuSeries = samples.Select(x => (double?)x.CpuPercent).ToList();
        MemSeries = samples.Select(x => (double?)x.MemoryPercent).ToList();
        GpuSeries = samples.Select(x => x.GpuPercent).ToList();
        TempSeries = samples.Select(x => x.CpuTempC).ToList();
        GpuTempSeries = samples.Select(x => x.GpuTempC).ToList();
        if (samples.Count > 0)
        {
            var l = samples[^1];
            CpuText = $"{l.CpuPercent:0} %";
            MemText = $"{l.MemoryPercent:0} %";
            GpuText = l.GpuPercent is { } g ? $"{g:0} %" : L.T("Kunde inte läsas", "Could not be read");
            CpuTempText = l.CpuTempC is { } c ? $"{c:0} °C" : L.T("Kunde inte läsas", "Could not be read");
            GpuTempText = l.GpuTempC is { } t ? $"{t:0} °C" : L.T("Kunde inte läsas", "Could not be read");
        }
        CurrentGame = svc.CurrentGame;
        GameProgress = ProgressText(svc.GameMeasured) + (svc.LiveFrames is { } lf ? $"  ·  {lf.Fps:0} FPS" : "");
        TooShortText = ShortText(svc.LastTooShortGame);
        RefreshAlerts();
    }

    private static string Duration(int seconds) =>
        seconds < 60 ? $"{seconds} s" : $"{seconds / 60}:{seconds % 60:00}";

    /// <summary>Hur långt mätningen har kommit, så att man vet hur länge till man behöver spela.</summary>
    private static string ProgressText(int measured)
    {
        var needed = GameSessionTracker.MinSamples;
        if (measured == 0) return L.T("startar mätningen…", "starting measurement…");
        if (measured >= needed) return L.T("klar för bedömning – rapporten kommer när du slutar spela", "ready – the report appears when you stop playing");
        return L.T($"mäter {Duration(measured * 10)} av {Duration(needed * 10)}", $"measuring {Duration(measured * 10)} of {Duration(needed * 10)}");
    }

    /// <summary>Besked när senaste spelet var för kort – annars syns ingenting och det ser ut som om inget hände.</summary>
    private string? ShortText(ShortSession? s)
    {
        if (s is null || CurrentGame is not null) return null;
        if (Sessions.Count > 0 && Sessions[0].Report.End >= s.End) return null;
        var minutes = Math.Max(1, (int)Math.Round((s.End - s.Start).TotalMinutes));
        var need = (int)Math.Ceiling(GameSessionTracker.MinimumPlayTime.TotalMinutes);
        return L.T($"Senaste spelet ({s.Game}, ca {minutes} min i helskärm i ett sträck) var för kort för en bedömning. Spela minst {need} minuter i helskärm utan att lämna spelet – en kort alt-tab går bra.",
                   $"The last game ({s.Game}, about {minutes} min in full screen in one go) was too short for an assessment. Play at least {need} minutes in full screen without leaving the game – a quick alt-tab is fine.");
    }

    /// <summary>Äldre sessioner än så här visas inte.</summary>
    private static readonly TimeSpan SessionMaxAge = TimeSpan.FromDays(14);

    private void RefreshSessions()
    {
        try
        {
            // Bara relevanta sessioner: de senaste två veckorna. Den nyaste visas utfälld, resten som en rad.
            var cutoff = DateTimeOffset.Now - SessionMaxAge;
            var list = Stores.State.Load().GameSessions.Where(r => r.End >= cutoff).ToList();
            if (Sessions.Count == list.Count && Sessions.Zip(list).All(p => p.First.Report.Start == p.Second.Start)) return;
            var expanded = Sessions.ToDictionary(x => x.Report.Start, x => x.IsExpanded);
            var newest = Sessions.Count > 0 ? Sessions[0].Report.Start : (DateTimeOffset?)null;
            Sessions.Clear();
            for (var i = 0; i < list.Count; i++)
            {
                var r = list[i];
                var open = expanded.TryGetValue(r.Start, out var was) ? was && r.Start != newest || i == 0 : i == 0;
                Sessions.Add(new GameSessionItem(r) { IsExpanded = open });
            }
            HasSessions = Sessions.Count > 0;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Spelsessioner kunde inte läsas");
        }
    }

    private void RefreshAlerts()
    {
        Alerts.Clear();
        foreach (var a in _services.Monitor.Service?.RecentAlerts ?? Array.Empty<MonitorAlert>()) Alerts.Add(a);
    }
}

public sealed partial class NetworkViewModel : ObservableObject
{
    private readonly AppServices _services;

    public NetworkViewModel(AppServices services) => _services = services;

    [ObservableProperty] private bool _pingRunning;
    [ObservableProperty] private bool _bloatRunning;
    [ObservableProperty] private bool _exposureRunning;
    [ObservableProperty] private FindingItem? _exposureResult;
    [ObservableProperty] private string _bloatProgress = "";
    [ObservableProperty] private FindingItem? _pingResult;
    [ObservableProperty] private FindingItem? _bloatResult;

    [RelayCommand]
    private async Task RunExposure()
    {
        if (ExposureRunning) return;
        var check = _services.Checks.OfType<ExposureTestCheck>().FirstOrDefault();
        if (check is null) return;
        ExposureRunning = true;
        try
        {
            var r = await check.RunAsync();
            ExposureResult = new FindingItem(r, null) { IsExpanded = true };
        }
        finally
        {
            ExposureRunning = false;
        }
    }

    [RelayCommand]
    private async Task RunPing()
    {
        if (PingRunning || BloatRunning) return;
        var check = _services.Checks.OfType<PingTestCheck>().FirstOrDefault();
        if (check is null) return;
        PingRunning = true;
        try
        {
            var r = await check.RunAsync();
            PingResult = new FindingItem(r, null) { IsExpanded = true };
        }
        finally
        {
            PingRunning = false;
        }
    }

    [RelayCommand]
    private async Task RunBloat()
    {
        if (PingRunning || BloatRunning) return;
        var check = _services.Checks.OfType<BufferbloatCheck>().FirstOrDefault();
        if (check is null) return;
        if (!DialogHost.Ask(L.T("Starta bufferbloat-testet?", "Start the bufferbloat test?"),
                L.T("Testet laddar ner och upp data från Cloudflare under ungefär en halv minut (omkring 100–200 MB) och mäter samtidigt pingen. ", "The test downloads and uploads data from Cloudflare for about half a minute (around 100–200 MB) while measuring the ping. ") +
                L.T("Undvik att spela eller ladda ner annat under tiden.", "Avoid gaming or downloading anything else meanwhile."), L.T("Starta", "Start"), L.T("Avbryt", "Cancel"), MessageKind.Info))
        {
            return;
        }
        BloatRunning = true;
        check.Progress = new Progress<string>(t => BloatProgress = t);
        try
        {
            var r = await check.RunAsync();
            BloatResult = new FindingItem(r, null) { IsExpanded = true };
        }
        finally
        {
            check.Progress = null;
            BloatRunning = false;
            BloatProgress = "";
        }
    }
}

public sealed partial class NotificationChoice(string type) : ObservableObject
{
    public string Type { get; } = type;
    public string Name { get; } = NotificationTypes.Name(type);
    [ObservableProperty] private bool _isOn = true;
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<bool, Task<string>> _checkUpdates;

    public SettingsViewModel(AppServices services, Func<bool, Task<string>> checkUpdates)
    {
        _services = services;
        _checkUpdates = checkUpdates;
        Load();
    }

    public string Version => _services.Version;
    public bool IsLaptop => _services.Ctx.Machine.IsLaptop;
    public bool UpdatesAvailableHere => _services.Updates.IsInstalled;

    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _monitorEnabled;
    [ObservableProperty] private bool _notifications;
    public IReadOnlyList<NotificationChoice> NotificationChoices { get; } = NotificationTypes.All.Select(t => new NotificationChoice(t)).ToList();
    [ObservableProperty] private bool _laptopHighPerformance;
    [ObservableProperty] private bool _gameSessionReports;
    [ObservableProperty] private bool _dailyCheck;
    [ObservableProperty] private bool _shareUsageCount;
    [ObservableProperty] private bool _nanoleafWarning;
    [ObservableProperty] private bool _nanoleafConnected;
    [ObservableProperty] private string? _nanoleafStatus;
    [ObservableProperty] private int _languageIndex;
    [ObservableProperty] private bool _languageChanged;
    public IReadOnlyList<string> Languages { get; } = ["Svenska", "English"];
    [ObservableProperty] private double _cpuThreshold;
    [ObservableProperty] private int _cpuMinutes;
    [ObservableProperty] private double _ramHighGb;
    [ObservableProperty] private double _leakMbPerHour;
    [ObservableProperty] private double _gpuIdleThreshold;
    [ObservableProperty] private int _gpuIdleMinutes;
    [ObservableProperty] private int _idleMinutes;
    [ObservableProperty] private int _cpuTemp;
    [ObservableProperty] private int _gpuTemp;
    [ObservableProperty] private int _driverAgeDays;
    [ObservableProperty] private int _uptimeDays;
    [ObservableProperty] private double _diskWarning;
    [ObservableProperty] private double _diskProblem;
    [ObservableProperty] private string? _saveStatus;
    [ObservableProperty] private string? _updateStatus;
    [ObservableProperty] private bool _checkingUpdates;

    public void Load()
    {
        var s = _services.Settings;
        StartWithWindows = Autostart.IsEnabled();
        MonitorEnabled = s.Monitor.Enabled;
        Notifications = s.Monitor.NotificationsEnabled;
        // Det tidigare valet för händelseloggen gällde både krascher och Defender.
        foreach (var c in NotificationChoices)
            c.IsOn = !s.Monitor.MutedNotifications.Contains(c.Type) && (s.Monitor.EventLogAlerts || c.Type is not (NotificationTypes.Errors or NotificationTypes.Security));
        LaptopHighPerformance = s.LaptopHighPerformanceOnAc;
        GameSessionReports = s.Monitor.GameSessionReports;
        DailyCheck = s.Monitor.DailyCheck;
        ShareUsageCount = s.ShareUsageCount;
        NanoleafWarning = s.Monitor.NanoleafWarning;
        NanoleafConnected = NightSight.Core.Monitoring.DangerLight.IsConnected;
        LanguageIndex = L.IsEnglish ? 1 : 0;
        LanguageChanged = false;
        CpuThreshold = s.Monitor.CpuThresholdPercent;
        CpuMinutes = s.Monitor.CpuDurationMinutes;
        RamHighGb = s.Monitor.RamHighGb;
        LeakMbPerHour = s.Monitor.LeakGrowthMbPerHour;
        GpuIdleThreshold = s.Monitor.GpuIdleThresholdPercent;
        GpuIdleMinutes = s.Monitor.GpuIdleDurationMinutes;
        IdleMinutes = s.Monitor.IdleMinutes;
        CpuTemp = s.Monitor.CpuTempWarningC;
        GpuTemp = s.Monitor.GpuTempWarningC;
        DriverAgeDays = s.DriverAgeWarningDays;
        UptimeDays = s.UptimeWarningDays;
        DiskWarning = s.DiskWarningPercent;
        DiskProblem = s.DiskProblemPercent;
    }

    [RelayCommand]
    private void Save()
    {
        try
        {
            var s = _services.Settings;
            s.Monitor.Enabled = MonitorEnabled;
            s.Monitor.NotificationsEnabled = Notifications;
            s.Monitor.MutedNotifications = NotificationChoices.Where(c => !c.IsOn).Select(c => c.Type).ToList();
            s.Monitor.EventLogAlerts = true;
            s.LaptopHighPerformanceOnAc = LaptopHighPerformance;
            s.Monitor.GameSessionReports = GameSessionReports;
            s.Monitor.DailyCheck = DailyCheck;
            s.ShareUsageCount = ShareUsageCount;
            s.Monitor.NanoleafWarning = NanoleafWarning;
            s.Monitor.CpuThresholdPercent = Math.Clamp(CpuThreshold, 5, 100);
            s.Monitor.CpuDurationMinutes = Math.Clamp(CpuMinutes, 1, 60);
            s.Monitor.RamHighGb = Math.Clamp(RamHighGb, 0.5, 256);
            s.Monitor.LeakGrowthMbPerHour = Math.Clamp(LeakMbPerHour, 50, 10_000);
            s.Monitor.GpuIdleThresholdPercent = Math.Clamp(GpuIdleThreshold, 5, 100);
            s.Monitor.GpuIdleDurationMinutes = Math.Clamp(GpuIdleMinutes, 1, 60);
            s.Monitor.IdleMinutes = Math.Clamp(IdleMinutes, 1, 120);
            s.Monitor.CpuTempWarningC = Math.Clamp(CpuTemp, 60, 110);
            s.Monitor.GpuTempWarningC = Math.Clamp(GpuTemp, 60, 110);
            s.DriverAgeWarningDays = Math.Clamp(DriverAgeDays, 30, 1000);
            s.UptimeWarningDays = Math.Clamp(UptimeDays, 1, 90);
            s.DiskWarningPercent = Math.Clamp(DiskWarning, 50, 99);
            s.DiskProblemPercent = Math.Clamp(Math.Max(DiskProblem, s.DiskWarningPercent), 50, 99);
            s.StartWithWindows = StartWithWindows;
            _services.SaveSettings(s);
            Autostart.Set(StartWithWindows);
            _services.Monitor.Apply(s.Monitor.Enabled);
            Load();
            SaveStatus = L.T($"Sparat {DateTime.Now:HH:mm:ss}", $"Saved {DateTime.Now:HH:mm:ss}");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Inställningarna kunde inte sparas");
            DialogHost.Message(L.T("Kunde inte spara", "Could not save"), ex is InvalidOperationException ? ex.Message : L.T("Inställningarna kunde inte sparas. Försök igen.", "The settings could not be saved. Try again."), MessageKind.Error);
        }
    }

    partial void OnLanguageIndexChanged(int value)
    {
        var chosen = value == 1 ? L.English : L.Swedish;
        if (chosen == L.Current)
        {
            LanguageChanged = false;
            return;
        }
        try
        {
            var s = _services.Settings;
            s.Language = chosen;
            _services.SaveSettings(s);
            LanguageChanged = true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Språket kunde inte sparas");
        }
    }

    [RelayCommand]
    private async Task TestNanoleaf()
    {
        NanoleafStatus = L.T("Blinkar…", "Flashing…");
        NanoleafStatus = await Task.Run(NightSight.Core.Monitoring.DangerLight.BlinkAsync) switch
        {
            NightSight.Core.Monitoring.BlinkResult.Done => L.T("Klart. Blinkade slingan rött?", "Done. Did the strip flash red?"),
            NightSight.Core.Monitoring.BlinkResult.Busy => L.T("Slingan blinkar redan.", "The strip is already flashing."),
            _ => L.T("Slingan svarade inte. Dra ur USB-kontakten, sätt i den igen och försök på nytt.", "The strip did not respond. Unplug the USB connector, plug it back in and try again."),
        };
    }

    [RelayCommand]
    private void RestartNow() => ((App)System.Windows.Application.Current).Restart();

    [RelayCommand]
    private void ResetDefaults()
    {
        var d = new AppSettings();
        CpuThreshold = d.Monitor.CpuThresholdPercent;
        CpuMinutes = d.Monitor.CpuDurationMinutes;
        RamHighGb = d.Monitor.RamHighGb;
        LeakMbPerHour = d.Monitor.LeakGrowthMbPerHour;
        GpuIdleThreshold = d.Monitor.GpuIdleThresholdPercent;
        GpuIdleMinutes = d.Monitor.GpuIdleDurationMinutes;
        IdleMinutes = d.Monitor.IdleMinutes;
        CpuTemp = d.Monitor.CpuTempWarningC;
        GpuTemp = d.Monitor.GpuTempWarningC;
        DriverAgeDays = d.DriverAgeWarningDays;
        UptimeDays = d.UptimeWarningDays;
        DiskWarning = d.DiskWarningPercent;
        DiskProblem = d.DiskProblemPercent;
        SaveStatus = L.T("Standardvärden ifyllda – klicka på Spara.", "Defaults filled in – click Save.");
    }

    [RelayCommand]
    private async Task CheckUpdates()
    {
        if (CheckingUpdates) return;
        CheckingUpdates = true;
        UpdateStatus = L.T("Söker…", "Searching…");
        try
        {
            UpdateStatus = await _checkUpdates(true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Manuell uppdateringskontroll misslyckades");
            UpdateStatus = L.T("Kunde inte kontrollera uppdateringar. Försök igen senare.", "Could not check for updates. Try again later.");
        }
        finally
        {
            CheckingUpdates = false;
        }
    }

    [RelayCommand]
    private void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.LogsDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Kunde inte öppna loggmappen");
        }
    }
}

/// <summary>En spelsession som den visas i Övervakning.</summary>
public sealed partial class GameSessionItem : ObservableObject
{
    public GameSessionItem(GameSessionReport r) => Report = r;

    /// <summary>Utfälld visar allt; hopfälld bara en rad.</summary>
    [ObservableProperty] private bool _isExpanded;

    public GameSessionReport Report { get; }
    public string Game => Report.Game;
    public string Title => Report.Local.Title;
    public string Summary => Report.Local.Summary;
    public IReadOnlyList<string> Advice => Report.Local.Advice;
    public bool HasAdvice => Advice.Count > 0;

    public string When
    {
        get
        {
            var d = Report.Duration;
            var len = d.TotalHours >= 1 ? L.T($"{(int)d.TotalHours} h {d.Minutes} min", $"{(int)d.TotalHours} h {d.Minutes} min") : $"{Math.Max(1, (int)d.TotalMinutes)} min";
            return $"{Report.Start.LocalDateTime:yyyy-MM-dd HH:mm} · {len}";
        }
    }

    public string VerdictText => Report.Verdict switch
    {
        GameVerdict.Light => L.T("LÄTT FÖR DATORN", "LIGHT FOR THE PC"),
        GameVerdict.Capped => L.T("FPS-TAK", "FPS CAP"),
        GameVerdict.GpuBound => L.T("GRAFIKKORTET MAXAT", "GPU MAXED OUT"),
        GameVerdict.CpuBound => L.T("PROCESSORN BEGRÄNSAR", "CPU LIMITED"),
        GameVerdict.Headroom => L.T("KAPACITET ÖVER", "HEADROOM LEFT"),
        GameVerdict.Balanced => L.T("BALANSERAT", "BALANCED"),
        _ => L.T("KUNDE INTE AVGÖRAS", "UNDETERMINED"),
    };

    /// <summary>Färg: grönt = kan höja, gult = gränsfall, magenta = sänk, grått = okänt.</summary>
    public string VerdictBrushKey => Report.Verdict switch
    {
        GameVerdict.Headroom or GameVerdict.Light or GameVerdict.Capped => "GreenBrush",
        GameVerdict.GpuBound when Smooth => "CyanBrush",
        GameVerdict.Balanced => "CyanBrush",
        GameVerdict.GpuBound => "AmberBrush",
        GameVerdict.CpuBound => "MagentaBrush",
        _ => "SlateBrush",
    };

    public System.Windows.Media.Brush VerdictBrush =>
        (System.Windows.Media.Brush)Application.Current.Resources[VerdictBrushKey];

    private bool Smooth => Report.FpsAvg is { } f && f >= (Report.RefreshHz ?? 60) * 0.95;

    /// <summary>"287 FPS · 1 % lägsta 190 · 0 hack · skärm 144 Hz", null om FPS inte mättes.</summary>
    public string? FpsLine
    {
        get
        {
            if (Report.FpsAvg is not { } fps) return null;
            var parts = new List<string> { $"{fps:0} FPS" };
            if (Report.FpsLow1 is { } low) parts.Add(L.T($"1 % lägsta {low:0}", $"1 % low {low:0}"));
            if (Report.Hitches is { } h) parts.Add(L.T($"{h} hack", h == 1 ? "1 hitch" : $"{h} hitches"));
            if (Report.RefreshHz is { } hz) parts.Add(L.T($"skärm {hz} Hz", $"display {hz} Hz"));
            return string.Join("  ·  ", parts);
        }
    }

    public bool HasFpsLine => FpsLine is not null;

    /// <summary>Vad spelet självt använde.</summary>
    public string? GameLine
    {
        get
        {
            var parts = new List<string>();
            if (Report.GameCpuCores is { } c) parts.Add(L.T($"{c:0.0} kärnor", $"{c:0.0} cores"));
            if (Report.GameGpuAvg is { } g) parts.Add($"GPU {g:0} %");
            if (Report.GameRamMb is { } r) parts.Add($"RAM {r / 1024:0.0} GB");
            if (Report.GameVramMb is { } v) parts.Add(L.T($"grafikminne {v / 1024:0.0} GB", $"VRAM {v / 1024:0.0} GB"));
            return parts.Count == 0 ? null : L.T("Spelet självt: ", "The game itself: ") + string.Join("  ·  ", parts);
        }
    }

    public bool HasGameLine => GameLine is not null;

    public string Stats
    {
        get
        {
            var parts = new List<string>
            {
                L.T("Hela datorn: GPU ", "Whole PC: GPU ") + (Report.GpuAvg is { } g ? $"{g:0} %" : "–"),
                L.T("CPU ", "CPU ") + $"{Report.CpuAvg:0} %",
            };
            if (Report.MaxCoreAvg is { } c) parts.Add(L.T("Tyngsta kärnan ", "Busiest core ") + $"{c:0} %");
            if (Report.VramMaxPercent is { } v) parts.Add(L.T("Grafikminne ", "VRAM ") + $"{v:0} %");
            parts.Add(L.T("RAM ", "RAM ") + $"{Report.RamMax:0} %");
            if (Report.GpuTempMax is { } gt) parts.Add(L.T("GPU-temp ", "GPU temp ") + $"{gt:0} °C");
            if (Report.CpuTempMax is { } ct) parts.Add(L.T("CPU-temp ", "CPU temp ") + $"{ct:0} °C");
            return string.Join("  ·  ", parts);
        }
    }
}
