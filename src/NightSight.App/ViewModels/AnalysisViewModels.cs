using NightSight.Core.Hardware;
using NightSight.Core;
using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using NightSight.App.Dialogs;
using NightSight.App.Services;
using NightSight.Core.Analysis;
using NightSight.Core.Models;
using NightSight.Core.Platform;
using NightSight.Core.Storage;

namespace NightSight.App.ViewModels;

/// <summary>Resultatet av senaste analysen, delas av översikten, fynden och "Fixa automatiskt".</summary>
public sealed partial class AnalysisState : ObservableObject
{
    private readonly AppServices _services;
    private CancellationTokenSource? _cts;

    public AnalysisState(AppServices services) => _services = services;

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _currentText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastRunText))]
    private DateTime? _lastRun;

    /// <summary>Versionen den visade analysen gjordes med, om den är läst från disk och inte gjord nu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastRunText))]
    private string? _restoredVersion;

    public string? LastRunText
    {
        get
        {
            if (LastRun is not { } t) return null;
            var text = L.T($"Senaste analys: {t:yyyy-MM-dd HH:mm}", $"Last analysis: {t:yyyy-MM-dd HH:mm}");
            return RestoredVersion is { } v && v != _services.Version
                ? text + L.T($"  ·  gjord med version {v}, kör gärna en ny", $"  ·  made with version {v}, consider running a new one")
                : text;
        }
    }

    [ObservableProperty] private IReadOnlyList<CheckResult> _results = Array.Empty<CheckResult>();

    public event Action? Completed;

    public CheckResult? ResultFor(string checkId) => Results.FirstOrDefault(r => r.CheckId == checkId);

    public async Task RunAsync()
    {
        if (IsRunning) return;
        IsRunning = true;
        Progress = 0;
        CurrentText = L.T("Startar analysen…", "Starting the analysis…");
        _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<AnalysisProgress>(p =>
            {
                Progress = p.Total == 0 ? 0 : 100.0 * p.Done / p.Total;
                CurrentText = p.Current;
            });
            Results = await AnalysisRunner.RunAsync(_services.Checks, progress, _cts.Token);
            RestoredVersion = null;
            LastRun = DateTime.Now;
            Store();
            Completed?.Invoke();
        }
        catch (OperationCanceledException)
        {
            CurrentText = L.T("Analysen avbröts.", "The analysis was cancelled.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Analysen misslyckades");
            DialogHost.Message(L.T("Analysen kunde inte slutföras", "The analysis could not be completed"), L.T("Något gick fel under analysen. Försök igen. Om det upprepas finns mer information i loggfilen.", "Something went wrong during the analysis. Try again. If it happens again, there is more information in the log file."), MessageKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    /// <summary>Kör om en enskild kontroll (t.ex. efter en åtgärd) och uppdaterar resultatlistan.</summary>
    public async Task RefreshAsync(string checkId)
    {
        var check = _services.Checks.FirstOrDefault(c => c.Id == checkId);
        if (check is null) return;
        var r = await check.RunAsync();
        var list = Results.Where(x => x.CheckId != checkId).ToList();
        if (!r.Hidden) list.Add(r);
        Results = list.OrderBy(AnalysisRunner.Rank).ToList();
        Store();
        Completed?.Invoke();
    }

    /// <summary>
    /// Visar analysen från förra gången. Är den gjord på ett annat språk kan texterna inte översättas i efterhand –
    /// då görs en ny i stället (analysen läser bara).
    /// </summary>
    public async Task RestoreAsync()
    {
        try
        {
            var (saved, results) = await Task.Run(() =>
            {
                var s = Stores.Analysis.Load();
                return (s, s.Language == L.Current ? s.Restore(_services.Checks.Select(c => c.Id)) : Array.Empty<CheckResult>());
            });
            if (saved.Time is not { } time || IsRunning || LastRun is not null) return;
            if (saved.Language != L.Current)
            {
                await RunAsync();
                return;
            }
            if (results.Count == 0) return;
            Results = results;
            RestoredVersion = saved.Version;
            LastRun = time.LocalDateTime;
            Completed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Den sparade analysen kunde inte läsas");
        }
    }

    private void Store()
    {
        // Utan en hel analys finns inget att spara (t.ex. om bara en åtgärd har körts).
        if (LastRun is not { } time) return;
        try
        {
            Stores.Analysis.Save(SavedAnalysis.From(Results, new DateTimeOffset(time), RestoredVersion ?? _services.Version));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Analysen kunde inte sparas");
        }
    }
}

public sealed record FixStep(int Number, string Text);

/// <summary>Ett fynd i listan (kan fällas ut).</summary>
public sealed partial class FindingItem : ObservableObject
{
    private readonly Action<string>? _goFix;

    public FindingItem(CheckResult result, Action<string>? goFix)
    {
        Result = result;
        _goFix = goFix;
        Steps = result.FixSteps.Select((s, i) => new FixStep(i + 1, s)).ToList();
    }

    public CheckResult Result { get; }
    public IReadOnlyList<FixStep> Steps { get; }
    public bool HasMeasured => !string.IsNullOrWhiteSpace(Result.Measured) || !string.IsNullOrWhiteSpace(Result.Expected);
    public bool CanGoFix => Result.AutoFixAvailable && _goFix is not null;
    public bool ShowSeverity => Result.Status is CheckStatus.Problem or CheckStatus.ImprovementPossible;

    [ObservableProperty] private bool _isExpanded;

    [RelayCommand]
    private void OpenLink()
    {
        if (Result.LinkUrl is not { } url || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Kunde inte öppna länken");
        }
    }

    [RelayCommand]
    private void GoFix() => _goFix?.Invoke(Result.CheckId);

    public bool HasShortcuts => Result.Shortcuts.Count > 0;

    [RelayCommand]
    private void OpenShortcut(string? target) => ShortcutLauncher.Open(target);
}

public sealed class FindingGroup
{
    public FindingGroup(string category, IReadOnlyList<FindingItem> items)
    {
        Category = category;
        Items = items;
    }

    public string Category { get; }
    public IReadOnlyList<FindingItem> Items { get; }
    public string CountText => Items.Count == 1 ? L.T("1 fynd", "1 finding") : L.T($"{Items.Count} fynd", $"{Items.Count} findings");
}

public sealed partial class OverviewViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Action<string> _navigate;

    public NotificationsViewModel? Notifications { get; set; }

    [RelayCommand]
    private void OpenNotifications() => _navigate("notifications");

    public OverviewViewModel(AppServices services, AnalysisState analysis, GamesViewModel games, Action<string> navigate)
    {
        _services = services;
        _navigate = navigate;
        Games = games;
        Analysis = analysis;
        analysis.Completed += Update;
        _ = LoadMachineAsync();
    }

    public AnalysisState Analysis { get; }

    [ObservableProperty] private int _problems;
    [ObservableProperty] private int _improvements;
    [ObservableProperty] private int _okCount;
    [ObservableProperty] private int _unknown;
    [ObservableProperty] private bool _hasResults;
    [ObservableProperty] private bool _allClear;
    [ObservableProperty] private string _machineText = L.T("Läser in…", "Loading…");
    [ObservableProperty] private IReadOnlyList<SummaryItem> _pcRows = Array.Empty<SummaryItem>();
    [ObservableProperty] private string? _banner;
    public ObservableCollection<FindingItem> Top { get; } = new();

    private async Task LoadMachineAsync()
    {
        try
        {
            var (m, rows) = await Task.Run(() => (_services.Ctx.Machine, PcSummary.Collect(_services.Ctx)));
            MachineText = m.IsLaptop ? L.T("Bärbar dator", "Laptop") : L.T("Stationär dator", "Desktop");
            PcRows = rows.Select(r => new SummaryItem(r)).ToList();
            ApplyStatus();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Datorinformation kunde inte läsas");
            MachineText = L.T("Datortyp: kunde inte läsas", "PC type: could not be read");
        }
    }

    /// <summary>Sätter statusikonen på varje rad utifrån senaste analysen.</summary>
    private void ApplyStatus()
    {
        foreach (var row in PcRows) row.Set(PcSummary.StatusFor(row.Key, Analysis.Results));
    }

    public GamesViewModel Games { get; }

    [RelayCommand]
    private void OpenGame()
    {
        if (Games.Featured is { } g)
        {
            Games.ShowNewCommand.Execute(null);
            g.IsOpen = true;
        }
        _navigate("games");
    }

    [RelayCommand]
    private static void OpenRow(SummaryItem? row)
    {
        if (row is null) return;
        // Med ett fynd: öppna det. Annars: visa detaljerna på Hårdvara-sidan.
        ShortcutLauncher.Open(row.CheckId is { } id && row.Status is CheckStatus.Problem or CheckStatus.ImprovementPossible
            ? "nightsight:" + id
            : "nightsight:page:hardware");
    }

    private void Update()
    {
        ApplyStatus();
        var r = Analysis.Results;
        Problems = r.Count(x => x.Status == CheckStatus.Problem);
        Improvements = r.Count(x => x.Status == CheckStatus.ImprovementPossible);
        OkCount = r.Count(x => x.Status == CheckStatus.Ok);
        Unknown = r.Count(x => x.Status == CheckStatus.Undetermined);
        HasResults = r.Count > 0;
        Top.Clear();
        foreach (var x in r.Where(x => x.Status is CheckStatus.Problem or CheckStatus.ImprovementPossible).OrderBy(AnalysisRunner.Rank).Take(5))
        {
            Top.Add(new FindingItem(x, null));
        }
        AllClear = HasResults && Top.Count == 0;
    }

    [RelayCommand]
    private Task Analyze() => Analysis.RunAsync();

    [RelayCommand]
    private void ShowFindings() => _navigate("findings");

    [RelayCommand]
    private void DismissBanner() => Banner = null;
}

public sealed partial class FindingsViewModel : ObservableObject
{
    private readonly Action<string> _goFix;

    public FindingsViewModel(AnalysisState analysis, Action<string> goFix)
    {
        Analysis = analysis;
        _goFix = goFix;
        analysis.Completed += Rebuild;
    }

    public AnalysisState Analysis { get; }

    [ObservableProperty] private bool _showOk;
    [ObservableProperty] private IReadOnlyList<FindingGroup> _groups = Array.Empty<FindingGroup>();
    [ObservableProperty] private string _summary = L.T("Kör analysen på översiktssidan för att se fynd.", "Run the analysis on the overview page to see findings.");

    partial void OnShowOkChanged(bool value) => Rebuild();

    /// <summary>Visar och fäller ut ett visst fynd (från en genväg i ett annat fynd).</summary>
    public void Focus(string checkId)
    {
        if (Analysis.Results.FirstOrDefault(r => r.CheckId == checkId) is { } r && r.Status == CheckStatus.Ok && !ShowOk) ShowOk = true;
        foreach (var item in Groups.SelectMany(g => g.Items)) item.IsExpanded = item.Result.CheckId == checkId;
        FocusRequested?.Invoke(checkId);
    }

    public event Action<string>? FocusRequested;

    private void Rebuild()
    {
        var results = Analysis.Results.Where(r => ShowOk || r.Status != CheckStatus.Ok);
        // Grupperna sorteras efter sitt allvarligaste fynd, så att problem alltid hamnar överst.
        Groups = AnalysisRunner.Group(results)
            .OrderBy(g => g.Min(AnalysisRunner.Rank))
            .ThenByDescending(g => g.Max(r => r.Severity))
            .Select(g => new FindingGroup(g.Key, g.OrderBy(AnalysisRunner.Rank).ThenByDescending(r => r.Severity).Select(r => new FindingItem(r, _goFix)).ToList()))
            .ToList();
        var all = Analysis.Results;
        Summary = all.Count == 0
            ? L.T("Kör analysen på översiktssidan för att se fynd.", "Run the analysis on the overview page to see findings.")
            : L.T($"{all.Count(r => r.Status == CheckStatus.Problem)} problem · {all.Count(r => r.Status == CheckStatus.ImprovementPossible)} förbättringar · {all.Count(r => r.Status == CheckStatus.Ok)} OK · {all.Count(r => r.Status == CheckStatus.Undetermined)} kunde inte avgöras", $"{all.Count(r => r.Status == CheckStatus.Problem)} problems · {all.Count(r => r.Status == CheckStatus.ImprovementPossible)} improvements · {all.Count(r => r.Status == CheckStatus.Ok)} OK · {all.Count(r => r.Status == CheckStatus.Undetermined)} undetermined");
    }
}

/// <summary>En rad i "Datorn"-rutan med statusikon.</summary>
public sealed partial class SummaryItem : ObservableObject
{
    public SummaryItem(SummaryRow row)
    {
        Key = row.Key;
        Label = row.Label.ToUpper(L.Culture);
        Value = row.Value;
    }

    public string Key { get; }
    public string Label { get; }
    public string Value { get; }

    [ObservableProperty] private CheckStatus? _status;
    [ObservableProperty] private string? _checkId;

    /// <summary>✓ OK, ! kan förbättras, ✕ problem, ? kunde inte avgöras. Ingen ikon före första analysen.</summary>
    public string Icon => Status switch
    {
        CheckStatus.Ok => "\uE73E",
        CheckStatus.ImprovementPossible => "\uE7BA",
        CheckStatus.Problem => "\uE711",
        CheckStatus.Undetermined => "\uE9CE",
        _ => "",
    };

    public string StatusKey => Status?.ToString() ?? "None";

    public string Tip => Status switch
    {
        CheckStatus.Ok => L.T("Inget att anmärka på. Klicka för detaljer.", "Nothing to remark on. Click for details."),
        CheckStatus.ImprovementPossible => L.T("Kan förbättras – klicka för att se vad.", "Can be improved – click to see what."),
        CheckStatus.Problem => L.T("Problem hittat – klicka för att se vad och hur du fixar det.", "Problem found – click to see what and how to fix it."),
        CheckStatus.Undetermined => L.T("Kunde inte avgöras. Klicka för detaljer.", "Could not be determined. Click for details."),
        _ => L.T("Kör en analys för att se status. Klicka för detaljer.", "Run an analysis to see the status. Click for details."),
    };

    public void Set((CheckStatus Status, string CheckId)? s)
    {
        Status = s?.Status;
        CheckId = s?.CheckId;
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(StatusKey));
        OnPropertyChanged(nameof(Tip));
    }
}
