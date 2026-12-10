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
    [ObservableProperty] private DateTime? _lastRun;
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
            LastRun = DateTime.Now;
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
        Completed?.Invoke();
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
    public string CountText => Items.Count == 1 ? "1 fynd" : L.T($"{Items.Count} fynd", $"{Items.Count} findings");
}

public sealed partial class OverviewViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Action<string> _navigate;

    public OverviewViewModel(AppServices services, AnalysisState analysis, Action<string> navigate)
    {
        _services = services;
        _navigate = navigate;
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
    [ObservableProperty] private string _machineText = "Läser in…";
    [ObservableProperty] private string _gpuText = "";
    [ObservableProperty] private string? _banner;
    public ObservableCollection<FindingItem> Top { get; } = new();

    private async Task LoadMachineAsync()
    {
        try
        {
            var m = await Task.Run(() => _services.Ctx.Machine);
            MachineText = m.IsLaptop ? L.T("Bärbar dator", "Laptop") : L.T("Stationär dator", "Desktop");
            GpuText = m.Gpus.Count == 0 ? L.T("Grafikkort: okänt", "Graphics card: unknown") : string.Join("\n", m.Gpus.Select(g => g.Name));
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Datorinformation kunde inte läsas");
            MachineText = L.T("Datortyp: kunde inte läsas", "PC type: could not be read");
        }
    }

    private void Update()
    {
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
