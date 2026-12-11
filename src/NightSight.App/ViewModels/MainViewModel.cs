using NightSight.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NightSight.App.Services;

namespace NightSight.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly Dictionary<string, object> _pages;

    public MainViewModel(AppServices services, Func<bool, Task<string>> checkUpdates)
    {
        Services = services;
        Analysis = new AnalysisState(services);
        Games = new GamesViewModel(services);
        Overview = new OverviewViewModel(services, Analysis, Games, Navigate);
        Findings = new FindingsViewModel(Analysis, GoFix);
        AutoFix = new AutoFixViewModel(services, Analysis);
        History = new HistoryViewModel(services, Analysis);
        Monitor = new MonitorViewModel(services);
        Network = new NetworkViewModel(services);
        Settings = new SettingsViewModel(services, checkUpdates);
        Tools = new ToolsViewModel();
        Hardware = new HardwareViewModel(services);
        Notifications = new NotificationsViewModel(OpenNotification);
        Overview.Notifications = Notifications;

        _pages = new()
        {
            ["overview"] = Overview,
            ["findings"] = Findings,
            ["autofix"] = AutoFix,
            ["history"] = History,
            ["monitor"] = Monitor,
            ["network"] = Network,
            ["settings"] = Settings,
            ["games"] = Games,
            ["tools"] = Tools,
            ["hardware"] = Hardware,
            ["notifications"] = Notifications,
        };
        ShortcutLauncher.InternalRequested += OpenInternal;
        _checkUpdates = checkUpdates;
        _currentPage = Overview;
        services.Monitor.StateChanged += () => OnPropertyChanged(nameof(MonitorActive));
    }

    public AppServices Services { get; }
    public AnalysisState Analysis { get; }
    public GamesViewModel Games { get; }
    public OverviewViewModel Overview { get; }
    public FindingsViewModel Findings { get; }
    public AutoFixViewModel AutoFix { get; }
    public HistoryViewModel History { get; }
    public MonitorViewModel Monitor { get; }
    public NetworkViewModel Network { get; }
    public SettingsViewModel Settings { get; }
    public ToolsViewModel Tools { get; }
    public HardwareViewModel Hardware { get; }
    public NotificationsViewModel Notifications { get; }

    private readonly Func<bool, Task<string>> _checkUpdates;

    /// <summary>Öppnar platsen där det finns mer om en notis.</summary>
    private void OpenNotification(string target)
    {
        if (target.StartsWith("url:", StringComparison.Ordinal)) ShortcutLauncher.Open(target[4..]);
        else if (target == "findings") OpenFreshFindings();
        else if (target == "update") { Navigate("settings"); _ = _checkUpdates(true); }
        else Navigate(_pages.ContainsKey(target) ? target : "monitor");
    }

    public string VersionText => "v" + Services.Version;
    public bool MonitorActive => Services.Monitor.IsRunning;

    [ObservableProperty] private object _currentPage;
    [ObservableProperty] private string _currentKey = "overview";

    [RelayCommand]
    /// <summary>Från dygnskontrollens avisering: visa fynden, och kör analysen om den inte är färsk.</summary>
    public void OpenFreshFindings()
    {
        Navigate("findings");
        if (!Analysis.IsRunning && (Analysis.LastRun is not { } last || DateTime.Now - last > TimeSpan.FromMinutes(30))) _ = Analysis.RunAsync();
    }

    public void Navigate(string key)
    {
        if (!_pages.TryGetValue(key, out var page)) return;
        CurrentKey = key;
        CurrentPage = page;
        Monitor.IsVisible = key == "monitor";
        if (key == "monitor") Monitor.Refresh();
        if (key == "history") History.Reload();
        if (key == "notifications") { Notifications.Reload(); Notifications.MarkSeen(); }
        if (key == "settings") Settings.Load();
        if (key == "hardware") Hardware.Show(); else Hardware.Hide();
    }

    /// <summary>Genvägar inom NightSight: "page:monitor" öppnar en sida, annars ett fynd.</summary>
    private void OpenInternal(string target)
    {
        if (target.StartsWith("page:", StringComparison.Ordinal))
        {
            var page = target[5..];
            // Hårdvarusidan finns inte i alla versioner; Övervakning visar då det mesta.
            Navigate(_pages.ContainsKey(page) ? page : "monitor");
            return;
        }
        Navigate("findings");
        Findings.Focus(target);
    }

    private void GoFix(string checkId)
    {
        AutoFix.Highlight(checkId);
        Navigate("autofix");
    }
}
