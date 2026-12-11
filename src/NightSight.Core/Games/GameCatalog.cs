using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using NightSight.Core.Storage;
using Serilog;

namespace NightSight.Core.Games;

/// <summary>
/// Nya, populära PC-spel från Steams topplista, högst en gång per dygn. Krav som saknas hos Steam, och spel som inte
/// säljs där, hämtas från PCGamingWiki. Går något fel används den senast sparade listan. Inget om datorn skickas.
/// </summary>
public sealed class GameCatalog
{
    private const int MaxGames = 18;
    private const string Wiki = "https://www.pcgamingwiki.com/";
    private static readonly TimeSpan NewFor = TimeSpan.FromDays(120);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly HttpClient Http = CreateClient();
    private readonly string _file = Path.Combine(AppPaths.LocalDataDir, "games.json");

    private sealed record Saved(DateTimeOffset Fetched, List<GameInfo> Games);

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 5_000_000 };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; NightSight)");
        return c;
    }

    private static bool IsNetworkError(Exception ex) =>
        ex is HttpRequestException or JsonException or OperationCanceledException or KeyNotFoundException or InvalidOperationException or FormatException;

    /// <summary>Den sparade listan och om den är färsk nog att användas som den är.</summary>
    public (IReadOnlyList<GameInfo> Games, bool Fresh) Load()
    {
        try
        {
            if (File.Exists(_file) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file)) is { Games: not null } s)
            {
                var age = DateTimeOffset.Now - s.Fetched;
                return (s.Games, age >= TimeSpan.Zero && age < TimeSpan.FromHours(24));
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Den sparade spellistan kunde inte läsas");
        }
        return ([], false);
    }

    /// <summary>Hämtar och sparar en ny lista. Tom om det inte gick.</summary>
    public async Task<IReadOnlyList<GameInfo>> FetchAsync(CancellationToken ct = default)
    {
        try
        {
            var games = new List<GameInfo>();
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(
                "https://store.steampowered.com/search/results/?query&start=0&count=100&filter=topsellers&category1=998&os=win&infinite=1&l=english", ct).ConfigureAwait(false));
            foreach (var id in NewIds(doc.RootElement.GetProperty("results_html").GetString() ?? "", DateTime.Today).Take(MaxGames))
            {
                try
                {
                    if (await SteamGameAsync(id, ct).ConfigureAwait(false) is { } g) games.Add(g);
                }
                catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
                {
                    Log.Debug(ex, "Spelet {Id} kunde inte hämtas", id);
                }
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
            if (games.Count > 0)
            {
                Directory.CreateDirectory(AppPaths.LocalDataDir);
                await File.WriteAllTextAsync(_file, JsonSerializer.Serialize(new Saved(DateTimeOffset.Now, games)), ct).ConfigureAwait(false);
            }
            else
            {
                Log.Warning("Spellistan var tom – den sparade används");
            }
            return games;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Spellistan kunde inte hämtas – den sparade används");
            return [];
        }
    }

    /// <summary>Nysläppta spel ur topplistan, de största först, utan sexspel (Steams innehållsmärkning 3 och 4).</summary>
    internal static IEnumerable<int> NewIds(string html, DateTime today)
    {
        var found = new List<(int Id, double Weight)>();
        foreach (var row in html.Split("<a href=").Skip(1))
        {
            if (Regex.Match(row, "data-ds-appid=\"(\\d{1,9})\"") is not { Success: true } id) continue;
            if (Regex.Match(row, "data-ds-descids=\"\\[([\\d,]*)\\]\"").Groups[1].Value.Split(',').Any(x => x is "3" or "4")) continue;
            var date = Regex.Match(row, "search_released[^>]*>\\s*([^<]*?)\\s*<").Groups[1].Value;
            if (DateTime.TryParse(date, English, DateTimeStyles.None, out var released) && released <= today && today - released <= NewFor)
            {
                // Många recensioner på kort tid = stort spel. Topplistan ensam lyfter fram småspel som råkar sälja bra en dag.
                double.TryParse(Regex.Match(row, "of the ([\\d,]+) user reviews").Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var reviews);
                found.Add((int.Parse(id.Groups[1].Value, CultureInfo.InvariantCulture), reviews / Math.Sqrt((today - released).TotalDays + 1)));
            }
        }
        return found.OrderByDescending(x => x.Weight).Select(x => x.Id);
    }

    private static async Task<GameInfo?> SteamGameAsync(int id, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={id}&l=english", ct).ConfigureAwait(false));
        var game = ReadSteam(id, doc.RootElement);
        if (game is null || PartScore.Gpus(game.Min?.Gpu).Count > 0) return game;
        try
        {
            using var r = await Http.GetAsync($"{Wiki}api/appid.php?appid={id}", ct).ConfigureAwait(false);
            var path = r.RequestMessage?.RequestUri?.AbsolutePath ?? "";
            if (r.IsSuccessStatusCode && path.StartsWith("/wiki/", StringComparison.Ordinal)
                && await WikiGameAsync(Uri.UnescapeDataString(path[6..]).Replace('_', ' '), ct).ConfigureAwait(false) is { Min.Gpu: not null } wiki)
                return game with { Min = wiki.Min, Rec = wiki.Rec, WikiPage = wiki.WikiPage };
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            Log.Debug(ex, "Kraven kunde inte hämtas från PCGamingWiki");
        }
        return game;
    }

    internal static GameInfo? ReadSteam(int id, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(id.ToString(CultureInfo.InvariantCulture), out var app)
            || !app.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object || d.GetProperty("type").GetString() != "game") return null;
        DateTime? released = d.TryGetProperty("release_date", out var rd) && DateTime.TryParse(rd.GetProperty("date").GetString(), English, DateTimeStyles.None, out var date) ? date : null;
        var image = d.TryGetProperty("header_image", out var h) && Uri.TryCreate(h.GetString(), UriKind.Absolute, out var u)
                    && u.Scheme == "https" && u.Host.EndsWith(".steamstatic.com", StringComparison.Ordinal) ? u.AbsoluteUri : null;
        // Steam skickar en tom lista i stället för ett objekt när krav saknas.
        var req = d.TryGetProperty("pc_requirements", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
        return new GameInfo(d.GetProperty("name").GetString() ?? "?", released, id, null, image, Spec("minimum"), Spec("recommended"));

        GameSpec? Spec(string name) =>
            req.ValueKind == JsonValueKind.Object && req.TryGetProperty(name, out var v) ? ParseSteamSpec(v.GetString() ?? "") : null;
    }

    internal static GameSpec? ParseSteamSpec(string html)
    {
        var text = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<br\s*/?>|</li>|</p>", "\n"), "<[^>]+>", ""));
        string? Get(string names) => Regex.Match(text, $@"^[^\S\n]*(?:{names})[^\S\n]*\*?:[^\S\n]*(\S.*?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : null;
        return Make(Get("Processor|CPU"), Get("Graphics|Video Card|GPU"), Get("Memory|RAM"), Get("Storage|Hard Drive|Hard Disk Space"));
    }

    private static GameSpec? Make(string? cpu, string? gpu, string? ram, string? disk) =>
        cpu is null && gpu is null && ram is null ? null : new GameSpec(cpu, gpu, GameFit.ParseGb(ram), GameFit.ParseGb(disk));

    private static async Task<GameInfo?> WikiGameAsync(string page, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(
            $"{Wiki}w/api.php?action=parse&format=json&prop=wikitext&redirects=1&page={Uri.EscapeDataString(page)}", ct).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("parse", out var parse)
            ? ReadWiki(parse.GetProperty("title").GetString() ?? page, parse.GetProperty("wikitext").GetProperty("*").GetString() ?? "")
            : null;
    }

    internal static GameInfo? ReadWiki(string page, string text)
    {
        var start = Regex.Match(text, @"\{\{System requirements\s*\|\s*OSfamily\s*=\s*Windows", RegexOptions.IgnoreCase);
        if (!start.Success) return null;
        var end = text.IndexOf("\n}}", start.Index, StringComparison.Ordinal);
        var values = Regex.Matches(end > 0 ? text[start.Index..end] : text[start.Index..], @"^\|[ \t]*((?:min|rec)\w+)[ \t]*=[ \t]*(.*?)[ \t\r]*$", RegexOptions.Multiline)
            .GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => Plain(g.First().Groups[2].Value));
        string? Join(string key)
        {
            var all = new[] { "", "2", "3" }.Select(n => values.GetValueOrDefault(key + n)).Where(x => !string.IsNullOrEmpty(x)).ToList();
            return all.Count > 0 ? string.Join(" / ", all) : null;
        }
        GameSpec? Level(string l) => Make(Join(l + "CPU"), Join(l + "GPU"), Join(l + "RAM"), Join(l + "HD"));
        DateTime? released = DateTime.TryParse(Regex.Match(text, @"\{\{Infobox game/row/date\|Windows\|([^}|]+)").Groups[1].Value, English, DateTimeStyles.None, out var date) ? date : null;
        return new GameInfo(page, released, null, page, null, Level("min"), Level("rec"));
    }

    private static string Plain(string s)
    {
        s = Regex.Replace(s, @"<ref.*?(?:</ref>|/>)|\{\{(?:note|ref|cn)[^{}]*\}\}", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\{\{[^{}|]*\|([^{}|]*)[^{}]*\}\}", "$1");
        s = Regex.Replace(s, @"\[\[(?:[^\]|]*\|)?([^\]]*)\]\]", "$1");
        return WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(s, @"<br\s*/?>", " / "), "<[^>]+>|'''?", "")).Trim(' ', '/');
    }

    /// <summary>Söker på Steam och kompletterar med spel som bara finns på PCGamingWiki. Kastar om ingen av dem svarar.</summary>
    public static async Task<IReadOnlyList<GameInfo>> SearchAsync(string term, CancellationToken ct = default)
    {
        term = term.Trim();
        if (term.Length is < 2 or > 80) return [];
        var found = new List<GameInfo>();
        Exception? failed = null;
        var q = Uri.EscapeDataString(term);
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/storesearch/?term={q}&l=english&cc=us", ct).ConfigureAwait(false));
            foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray().Take(6))
            {
                if (await SteamGameAsync(item.GetProperty("id").GetInt32(), ct).ConfigureAwait(false) is { } g) found.Add(g);
            }
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            failed = ex;
        }
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"{Wiki}w/api.php?action=opensearch&format=json&limit=4&search={q}", ct).ConfigureAwait(false));
            var have = found.Select(g => Key(g.Title)).ToHashSet();
            foreach (var title in doc.RootElement[1].EnumerateArray().Select(x => x.GetString() ?? "").Where(t => !have.Contains(Key(t))).Take(3).ToList())
            {
                if (await WikiGameAsync(title, ct).ConfigureAwait(false) is { Min: not null } g && have.Add(Key(g.Title))) found.Add(g);
            }
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            if (failed is not null) throw new HttpRequestException(null, failed);
        }
        return found.OrderByDescending(g => Key(g.Title) == Key(term)).ThenByDescending(g => Key(g.Title).StartsWith(Key(term), StringComparison.Ordinal)).ToList();
    }

    private static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
