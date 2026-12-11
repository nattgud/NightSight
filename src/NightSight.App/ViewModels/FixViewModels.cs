using NightSight.Core;
using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using NightSight.App.Dialogs;
using NightSight.App.Services;
using NightSight.Core.Models;

namespace NightSight.App.ViewModels;

/// <summary>En av de automatiska åtgärderna (Fas 1).</summary>
public sealed partial class AutoFixItem : ObservableObject
{
    private readonly AutoFixViewModel _owner;

    public AutoFixItem(AutoFixViewModel owner, ICheck check, string description)
    {
        _owner = owner;
        Check = check;
        Description = description;
    }

    public ICheck Check { get; }
    public string Title => Check.Title;
    public string Description { get; }

    [ObservableProperty] private CheckStatus? _status;
    [ObservableProperty] private string _statusText = L.T("Kör analysen för att se om något behöver ändras.", "Run the analysis to see whether anything needs changing.");
    [ObservableProperty] private bool _canFix;
    [ObservableProperty] private bool _canKeep;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isHighlighted;

    public void Update(CheckResult? r)
    {
        Status = r?.Status;
        StatusText = r?.Summary ?? L.T("Kör analysen för att se om något behöver ändras.", "Run the analysis to see whether anything needs changing.");
        CanFix = r?.AutoFixAvailable == true;
        CanKeep = CanFix && Check.Id == "chrome-ai";
    }

    [RelayCommand]
    private Task Preview() => _owner.RunFixAsync(this);

    [RelayCommand]
    private Task Keep() => _owner.KeepChromeAiAsync(this);
}

public sealed partial class AutoFixViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly AnalysisState _analysis;

    internal static readonly string[] Ids = ["refresh-rate", "game-mode", "power-plan", "temp-files", "chrome-ai"];

    private static readonly Dictionary<string, string> Descriptions = new()
    {
        ["chrome-ai"] = L.T("Stänger av Chromes lokala AI-modell med Googles egen inställning. Chrome tar då bort modellen (flera GB) och laddar inte ner den igen. Vill du ha den kvar väljer du Behåll.",
            "Turns off Chrome's local AI model with Google's own setting. Chrome then removes the model (several GB) and does not download it again. Choose Keep if you want to keep it."),
        ["refresh-rate"] = L.T("Ställer in den högsta uppdateringsfrekvens skärmen klarar vid nuvarande upplösning. Testas först, och du får 15 sekunder att bekräfta – annars återställs den.",
            "Sets the highest refresh rate the display supports at the current resolution. It is tested first, and you get 15 seconds to confirm – otherwise it is reverted."),
        ["game-mode"] = L.T("Slår på Spelläge i Windows, som prioriterar spelet och pausar vissa bakgrundsjobb medan du spelar.",
            "Turns on Game Mode in Windows, which prioritizes the game and pauses some background jobs while you play."),
        ["power-plan"] = L.T("Väljer energischemat Hög prestanda. På bärbara datorer bara när laddaren sitter i och om du har tillåtit det under Inställningar.",
            "Selects the High performance power plan. On laptops only when the charger is connected and if you have allowed it under Settings."),
        ["temp-files"] = L.T("Flyttar tillfälliga filer äldre än 7 dagar från %TEMP% och C:\\Windows\\Temp till en karantän. De kan återställas i 7 dagar, sedan tas de bort. Personliga mappar, papperskorgen och shader-cache rörs aldrig.",
            "Moves temporary files older than 7 days from %TEMP% and C:\\Windows\\Temp to a quarantine. They can be restored for 7 days, then they are deleted. Personal folders, the Recycle Bin and shader cache are never touched."),
    };

    public AutoFixViewModel(AppServices services, AnalysisState analysis)
    {
        _services = services;
        _analysis = analysis;
        foreach (var id in AutoFixViewModel.Ids)
        {
            var check = services.Checks.FirstOrDefault(c => c.Id == id && c.CanAutoFix);
            if (check is not null) Items.Add(new AutoFixItem(this, check, Descriptions[id]));
        }
        analysis.Completed += Sync;
    }

    public ObservableCollection<AutoFixItem> Items { get; } = new();

    public AnalysisState Analysis => _analysis;

    [ObservableProperty] private string? _lastMessage;

    public void Highlight(string checkId)
    {
        foreach (var i in Items) i.IsHighlighted = i.Check.Id == checkId;
    }

    private void Sync()
    {
        foreach (var i in Items) i.Update(_analysis.ResultFor(i.Check.Id));
    }

    /// <summary>Användaren vill ha kvar Chromes AI-modell: fyndet slutar visas som en förbättring.</summary>
    public async Task KeepChromeAiAsync(AutoFixItem item)
    {
        var s = _services.Settings;
        s.KeepChromeAi = true;
        _services.SaveSettings(s);
        await _analysis.RefreshAsync(item.Check.Id);
    }

    public async Task RunFixAsync(AutoFixItem item)
    {
        if (item.IsBusy) return;
        item.IsBusy = true;
        try
        {
            var preview = await Task.Run(() => item.Check.PreviewFixAsync());
            if (preview is null || preview.Items.Count == 0)
            {
                await _analysis.RefreshAsync(item.Check.Id);
                DialogHost.Message(item.Title, L.T("Det finns inget att ändra just nu.", "There is nothing to change right now."), MessageKind.Info);
                return;
            }
            if (!DialogHost.Preview(preview)) return;

            var ctx = new FixContext { ConfirmKeepAsync = DialogHost.ConfirmKeepAsync };
            var record = await Task.Run(() => _services.Changes.ApplyAsync(item.Check, ctx));
            await _analysis.RefreshAsync(item.Check.Id);
            var text = record.State switch
            {
                ChangeState.Applied => L.T($"{record.Description}\n\nÄndringen finns i ändringshistoriken och kan ångras där.", $"{record.Description}\n\nThe change is in the change history and can be undone there."),
                ChangeState.Undone => record.Message ?? L.T("Ändringen bekräftades inte och den tidigare inställningen är återställd.", "The change was not confirmed and the previous setting has been restored."),
                _ => record.Message ?? L.T("Åtgärden kunde inte slutföras.", "The action could not be completed."),
            };
            LastMessage = text;
            DialogHost.Message(item.Title, text, record.State == ChangeState.Applied ? MessageKind.Success : MessageKind.Warning);
        }
        catch (FixException ex)
        {
            DialogHost.Message(item.Title, ex.Message, MessageKind.Error);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Åtgärden {Check} misslyckades", item.Check.Id);
            DialogHost.Message(item.Title, L.T("Åtgärden kunde inte genomföras. Se ändringshistoriken för vad som hann ändras – allt där kan ångras.", "The action could not be completed. See the change history for what was changed – everything there can be undone."), MessageKind.Error);
        }
        finally
        {
            item.IsBusy = false;
        }
    }
}

public sealed partial class ChangeItem : ObservableObject
{
    private readonly HistoryViewModel _owner;

    public ChangeItem(HistoryViewModel owner, ChangeRecord record)
    {
        _owner = owner;
        Record = record;
    }

    public ChangeRecord Record { get; }
    public string Title => _owner.TitleFor(Record);
    public string When => Record.Timestamp.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
    public string? Extra =>
        Record.LocalMessage ?? (Record.State == ChangeState.Applied && Record.UndoExpires is { } exp ? L.T($"Kan ångras till {exp.LocalDateTime:yyyy-MM-dd HH:mm}", $"Can be undone until {exp.LocalDateTime:yyyy-MM-dd HH:mm}") : null);

    [ObservableProperty] private bool _isBusy;

    [RelayCommand]
    private Task Undo() => _owner.UndoAsync(this);
}

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly AnalysisState _analysis;

    public HistoryViewModel(AppServices services, AnalysisState analysis)
    {
        _services = services;
        _analysis = analysis;
        services.Changes.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Reload);
        Reload();
    }

    public ObservableCollection<ChangeItem> Items { get; } = new();

    /// <summary>Kontrollens namn på det valda språket (den sparade titeln används om kontrollen inte finns kvar).</summary>
    internal string TitleFor(ChangeRecord r) => _services.Checks.FirstOrDefault(c => c.Id == r.CheckId)?.Title ?? r.Title;

    [ObservableProperty] private bool _hasUndoable;
    [ObservableProperty] private bool _isEmpty = true;

    public void Reload()
    {
        Items.Clear();
        foreach (var r in _services.Changes.GetHistory()) Items.Add(new ChangeItem(this, r));
        HasUndoable = Items.Any(i => i.Record.CanUndo);
        IsEmpty = Items.Count == 0;
    }

    public async Task UndoAsync(ChangeItem item)
    {
        item.IsBusy = true;
        try
        {
            await Task.Run(() => _services.Changes.UndoAsync(item.Record.Id));
            await _analysis.RefreshAsync(item.Record.CheckId);
        }
        catch (FixException ex)
        {
            DialogHost.Message(L.T("Kunde inte ångra", "Could not undo"), ex.Message, MessageKind.Error);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Ångra misslyckades");
            DialogHost.Message(L.T("Kunde inte ångra", "Could not undo"), L.T("Ändringen kunde inte ångras. Försök igen.", "The change could not be undone. Try again."), MessageKind.Error);
        }
        finally
        {
            item.IsBusy = false;
            Reload();
        }
    }

    [RelayCommand]
    private async Task UndoAll()
    {
        if (!DialogHost.Ask(L.T("Ångra allt?", "Undo all?"), L.T("Alla aktiva ändringar som NightSight har gjort återställs, i omvänd ordning.", "All active changes NightSight has made are reverted, in reverse order."), L.T("Ångra allt", "Undo all"), L.T("Avbryt", "Cancel"))) return;
        try
        {
            var errors = await Task.Run(() => _services.Changes.UndoAllAsync());
            foreach (var id in AutoFixViewModel.Ids) await _analysis.RefreshAsync(id);
            if (errors.Count == 0) DialogHost.Message(L.T("Klart", "Done"), L.T("Alla ändringar är återställda.", "All changes have been reverted."), MessageKind.Success);
            else DialogHost.Message(L.T("Vissa ändringar kunde inte ångras", "Some changes could not be undone"), string.Join("\n", errors), MessageKind.Warning);
        }
        finally
        {
            Reload();
        }
    }
}
