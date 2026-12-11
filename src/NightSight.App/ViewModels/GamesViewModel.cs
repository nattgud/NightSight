using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NightSight.App.Services;
using NightSight.Core;
using NightSight.Core.Games;
using NightSight.Core.Models;
using Serilog;

namespace NightSight.App.ViewModels;

public sealed class GameRow(FitRow row)
{
    public string Name => row.Name;
    public string Have => row.Have;
    public string Min => row.Min ?? "–";
    public string Rec => row.Rec ?? "–";
    public CheckStatus MinStatus => Status(row.MinFit);
    public CheckStatus RecStatus => Status(row.RecFit);

    private static CheckStatus Status(Fit f) => f switch { Fit.Yes => CheckStatus.Ok, Fit.No => CheckStatus.ImprovementPossible, _ => CheckStatus.Undetermined };
}

public sealed partial class GameItem : ObservableObject
{
    private readonly GameInfo _game;
    private ImageSource? _image;
    private bool _imageAsked;

    public GameItem(GameInfo game, PcSpec pc)
    {
        _game = game;
        var v = GameFit.Judge(game, pc);
        Rows = v.Rows.Select(r => new GameRow(r)).ToList();
        Verdict = v.Text;
        Summary = v.Summary;
        Status = v.Verdict switch
        {
            Core.Games.Verdict.Great or Core.Games.Verdict.Playable => CheckStatus.Ok,
            Core.Games.Verdict.Below => CheckStatus.ImprovementPossible,
            _ => CheckStatus.Undetermined,
        };
    }

    public string Title => _game.Title;
    public string Released => _game.Released is { } d ? d.ToString("d MMM yyyy", L.Culture) : "";
    public string Verdict { get; }
    public string Summary { get; }
    public CheckStatus Status { get; }
    public IReadOnlyList<GameRow> Rows { get; }
    public bool FromWiki => _game.WikiPage is not null;
    public bool OnSteam => _game.SteamId is not null;

    [ObservableProperty] private bool _isOpen;

    /// <summary>Hämtas först när den visas.</summary>
    public ImageSource? Image
    {
        get
        {
            if (!_imageAsked && _game.Image is { } address)
            {
                _imageAsked = true;
                _ = LoadImageAsync(address);
            }
            return _image;
        }
    }

    private async Task LoadImageAsync(string address)
    {
        try
        {
            _image = await Task.Run(async () =>
            {
                if (await GameCatalog.ImageAsync(address) is not { } bytes) return null;
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.StreamSource = new System.IO.MemoryStream(bytes);
                b.DecodePixelWidth = 460;
                b.EndInit();
                b.Freeze();
                return b;
            });
            // Gick det inte försöker vi igen nästa gång spelet visas; tills dess står titeln i rutan.
            if (_image is null) _imageAsked = false;
            else OnPropertyChanged(nameof(Image));
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Spelbilden kunde inte visas");
        }
    }

    /// <summary>Steams bilder är liggande och fyller rutan; stående omslag visas hela.</summary>
    public Stretch ImageStretch => _game.Image?.Contains("steamstatic", StringComparison.Ordinal) == true ? Stretch.UniformToFill : Stretch.Uniform;

    /// <summary>Logotyper är ofta svarta på genomskinlig botten och syns bara mot ljus bakgrund.</summary>
    public bool IsLogo => _game.Image?.Contains(".svg", StringComparison.OrdinalIgnoreCase) == true;

    [RelayCommand] private void Toggle() => IsOpen = !IsOpen;
    [RelayCommand] private void OpenSteam() => ShortcutLauncher.Open("steam:" + _game.SteamId);
    [RelayCommand] private void OpenWiki() => ShortcutLauncher.Open("pcgw:" + _game.WikiPage);
}

/// <summary>Nya spel och om datorn klarar dem. Listan läses in först när fönstret visas.</summary>
public sealed partial class GamesViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly GameCatalog _catalog = new();
    private readonly DispatcherTimer _turn = new() { Interval = TimeSpan.FromSeconds(8) };
    private PcSpec? _pc;
    private DateTime _lastTry = DateTime.MinValue;
    private bool _loading;
    private IReadOnlyList<GameItem> _new = [];

    public GamesViewModel(AppServices services)
    {
        _services = services;
        _turn.Tick += (_, _) => Step(1);
    }

    public ObservableCollection<GameItem> Items { get; } = new();

    [ObservableProperty] private GameItem? _featured;
    [ObservableProperty] private string _position = "";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string? _message;
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private bool _showsSearch;

    /// <summary>Karusellen går bara när översikten syns, så att den inte kostar något i bakgrunden.</summary>
    public void SetCarousel(bool running)
    {
        if (running) _turn.Start(); else _turn.Stop();
    }

    public async Task EnsureLoadedAsync()
    {
        if (_loading || DateTime.Now - _lastTry < TimeSpan.FromMinutes(30)) return;
        _loading = true;
        _lastTry = DateTime.Now;
        try
        {
            var (saved, fresh) = await Task.Run(() =>
            {
                _pc = PcSpec.Read(_services.Ctx);
                return _catalog.Load();
            });
            if (saved.Count > 0) Show(saved);
            if (fresh) return;
            if (saved.Count == 0 && !ShowsSearch) Message = L.T("Hämtar nya spel…", "Getting new games…");
            var games = await Task.Run(() => _catalog.FetchAsync());
            if (games.Count > 0) Show(games);
            else if (saved.Count == 0 && !ShowsSearch) Message = L.T("Listan kunde inte hämtas. Kontrollera internet och försök igen senare.", "The list could not be loaded. Check the internet connection and try again later.");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Spelen kunde inte visas");
        }
        finally
        {
            _loading = false;
        }
    }

    private void Show(IReadOnlyList<GameInfo> games)
    {
        _new = games.Select(g => new GameItem(g, _pc!)).ToList();
        Featured = null;
        Step(0);
        if (!ShowsSearch) ShowNew();
    }

    private void Step(int by)
    {
        var count = Math.Min(3, _new.Count);
        if (count == 0) return;
        var at = Featured is null ? 0 : _new.Take(count).ToList().IndexOf(Featured);
        at = (at + by + count) % count;
        Featured = _new[at];
        Position = $"{at + 1} / {count}";
    }

    private void Turn(int by)
    {
        Step(by);
        if (!_turn.IsEnabled) return;
        _turn.Stop();
        _turn.Start();
    }

    [RelayCommand] private void Next() => Turn(1);
    [RelayCommand] private void Previous() => Turn(-1);

    [RelayCommand]
    private void ShowNew()
    {
        ShowsSearch = false;
        Message = null;
        Fill(_new);
    }

    private void Fill(IEnumerable<GameItem> items)
    {
        Items.Clear();
        foreach (var i in items) Items.Add(i);
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        var term = SearchText.Trim();
        if (IsSearching || term.Length < 2) return;
        IsSearching = true;
        ShowsSearch = true;
        Items.Clear();
        Message = L.T("Söker…", "Searching…");
        try
        {
            var found = await Task.Run(() =>
            {
                _pc ??= PcSpec.Read(_services.Ctx);
                return GameCatalog.SearchAsync(term);
            });
            if (!ShowsSearch) return;
            Fill(found.Select(g => new GameItem(g, _pc!)));
            if (Items.Count > 0) Items[0].IsOpen = true;
            Message = found.Count == 0 ? L.T("Inget spel hittades.", "No game was found.") : null;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Spelsökningen misslyckades");
            if (ShowsSearch) Message = L.T("Sökningen misslyckades. Kontrollera internet och försök igen.", "The search failed. Check the internet connection and try again.");
        }
        finally
        {
            IsSearching = false;
        }
    }
}
