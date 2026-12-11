using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using NightSight.Core.Storage;
using Serilog;

namespace NightSight.Core.Games;

/// <summary>
/// Nya, stora Windows-spel oavsett butik, högst en gång per dygn. Wikipedias lista över årets släpp säger vad som är nytt
/// på Windows och sidvisningarna vad som är störst; Steams topplista fyller på med spel som saknas där. Kraven kommer
/// från Steam eller PCGamingWiki. Går något fel används den senast sparade listan. Inget om datorn skickas.
/// </summary>
public sealed class GameCatalog
{
    private const int MaxGames = 24;
    private const int MaxFromSteamList = 8;
    private const string Wikipedia = "https://en.wikipedia.org/w/api.php?format=json&action=";
    private const string Wiki = "https://www.pcgamingwiki.com/";
    private static readonly TimeSpan NewFor = TimeSpan.FromDays(120);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly HttpClient Http = CreateClient();
    private readonly string _file = Path.Combine(AppPaths.LocalDataDir, "games.json");

    private sealed record Saved(DateTimeOffset Fetched, List<GameInfo> Games);

    private static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 5_000_000 };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; NightSight)");
        return c;
    }

    private static async Task<string> WikipediaAsync(string query, CancellationToken ct)
    {
        using var r = await PoliteAsync(Wikipedia + query, ct).ConfigureAwait(false);
        return await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Ber servern oss vänta gör vi det och försöker igen, högst två gånger.</summary>
    private static async Task<HttpResponseMessage> PoliteAsync(string address, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("NightSight/1.0 (Windows desktop app)");
            var r = await Http.SendAsync(request, ct).ConfigureAwait(false);
            if (r.StatusCode != HttpStatusCode.TooManyRequests || attempt == 2)
            {
                if (r.IsSuccessStatusCode) return r;
                r.Dispose();
                throw new HttpRequestException(null, null, r.StatusCode);
            }
            var wait = r.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(3 * (attempt + 1));
            r.Dispose();
            if (wait > TimeSpan.FromSeconds(30)) throw new HttpRequestException(null, null, HttpStatusCode.TooManyRequests);
            await Task.Delay(wait, ct).ConfigureAwait(false);
        }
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
            var games = await AllStoresAsync(ct).ConfigureAwait(false);
            await AddFromSteamListAsync(games, ct).ConfigureAwait(false);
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

    private static async Task AddFromSteamListAsync(List<GameInfo> games, CancellationToken ct)
    {
        try
        {
            var have = games.Select(g => Key(g.Title)).ToHashSet();
            var limit = games.Count > 0 ? games.Count + MaxFromSteamList : MaxGames;
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(
                "https://store.steampowered.com/search/results/?query&start=0&count=100&filter=topsellers&category1=998&os=win&infinite=1&l=english", ct).ConfigureAwait(false));
            foreach (var id in NewIds(doc.RootElement.GetProperty("results_html").GetString() ?? "", DateTime.Today).Except(games.Select(g => g.SteamId ?? 0)).Take(MaxGames))
            {
                if (games.Count >= limit) break;
                try
                {
                    if (await SteamGameAsync(id, ct).ConfigureAwait(false) is { } g && have.Add(Key(g.Title))) games.Add(g);
                }
                catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
                {
                    Log.Debug(ex, "Spelet {Id} kunde inte hämtas", id);
                }
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            Log.Warning(ex, "Steams topplista kunde inte hämtas");
        }
    }

    internal sealed record Release(string Title, string? Page, DateTime Date);

    /// <summary>De mest omtalade nya Windows-spelen, oavsett var de säljs.</summary>
    private static async Task<List<GameInfo>> AllStoresAsync(CancellationToken ct)
    {
        var games = new List<GameInfo>();
        try
        {
            var today = DateTime.Today;
            var releases = new List<Release>();
            foreach (var year in new[] { today.Year, (today - NewFor).Year }.Distinct())
            {
                using var doc = JsonDocument.Parse(await WikipediaAsync($"parse&prop=wikitext&redirects=1&page=List_of_video_games_released_in_{year}", ct).ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("parse", out var p))
                    releases.AddRange(ReadReleases(p.GetProperty("wikitext").GetProperty("*").GetString() ?? "", year).Where(r => r.Date <= today && today - r.Date <= NewFor));
            }
            var pages = await PageInfoAsync(releases.Select(r => r.Page).OfType<string>().Distinct().ToList(), ct).ConfigureAwait(false);
            foreach (var (r, page) in releases.Where(r => r.Page is not null && pages.ContainsKey(r.Page)).DistinctBy(r => Key(r.Title))
                         .Select(r => (r, pages[r.Page!])).OrderByDescending(x => x.Item2.Views).Take(MaxGames))
            {
                var found = await ByTitleAsync(r.Title, ct).ConfigureAwait(false);
                games.Add((found ?? new GameInfo(r.Title, null, null, null, null, null, null)) with { Title = r.Title, Released = r.Date, Image = found?.SteamId is not null ? found.Image ?? page.Image : page.Image ?? found?.Image });
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            Log.Warning(ex, "Listan över spelsläpp kunde inte hämtas");
        }
        return games;
    }

    /// <summary>Rader med datum, titel och plattform. Bara spel för Windows tas med.</summary>
    internal static IEnumerable<Release> ReadReleases(string text, int year)
    {
        foreach (var row in Regex.Split(text, @"\n\|-[^\n]*"))
        {
            if (Regex.Match(row, @"^\s*\|\s*(?:\{\{dts\|)?([A-Z][a-z]+ \d{1,2})\b[^\n]*\n\|\s*([^\n]+)\n\|\s*([^\n]+)") is not { Success: true } m) continue;
            if (!Regex.IsMatch(m.Groups[3].Value, @"\bWIN\b") || !DateTime.TryParse($"{m.Groups[1].Value}, {year}", English, DateTimeStyles.None, out var date)) continue;
            var title = Plain(m.Groups[2].Value);
            if (title.Length is 0 or > 120) continue;
            // Länken räknas bara om den går till spelet självt, inte till spelserien eller originalet.
            var page = Regex.Match(m.Groups[2].Value, @"\[\[([^\]|#]+)(?:\||\]\])").Groups[1].Value.Trim();
            var same = page.Length > 0 && Key(Regex.Replace(page, @"\s*\([^)]*\)$", "")) == Key(title);
            yield return new Release(title, same ? page : null, date);
        }
    }

    /// <summary>Sidvisningar de senaste två veckorna och omslagsbild, 50 sidor åt gången.</summary>
    private static async Task<Dictionary<string, (long Views, string? Image)>> PageInfoAsync(IReadOnlyList<string> titles, CancellationToken ct)
    {
        var info = new Dictionary<string, (long Views, string? Image)>();
        foreach (var chunk in titles.Chunk(50))
        {
            var query = $"query&prop=pageviews%7Cpageimages&pvipdays=14&piprop=thumbnail&pithumbsize=460&pilimit=50&pilicense=any&titles={Uri.EscapeDataString(string.Join('|', chunk))}";
            var more = "";
            for (var i = 0; i < 10; i++)
            {
                using var doc = JsonDocument.Parse(await WikipediaAsync(query + more, ct).ConfigureAwait(false));
                foreach (var p in doc.RootElement.GetProperty("query").GetProperty("pages").EnumerateObject().Select(x => x.Value))
                {
                    var title = p.GetProperty("title").GetString() ?? "";
                    var old = info.GetValueOrDefault(title);
                    var views = p.TryGetProperty("pageviews", out var v) ? v.EnumerateObject().Sum(d => d.Value.ValueKind == JsonValueKind.Number ? d.Value.GetInt64() : 0) : 0;
                    var image = p.TryGetProperty("thumbnail", out var t) ? t.GetProperty("source").GetString() : null;
                    info[title] = (Math.Max(old.Views, views), old.Image ?? (IsImageAddress(image) ? image : null));
                }
                if (!doc.RootElement.TryGetProperty("continue", out var c)) break;
                more = string.Concat(c.EnumerateObject().Select(x => $"&{x.Name}={Uri.EscapeDataString(x.Value.ToString())}"));
            }
        }
        return info;
    }

    /// <summary>Spelet med exakt den titeln, på Steam eller annars PCGamingWiki.</summary>
    private static async Task<GameInfo?> ByTitleAsync(string title, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(title)}&l=english&cc=us", ct).ConfigureAwait(false));
            foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray().Where(i => Key(i.GetProperty("name").GetString() ?? "") == Key(title)).Take(2))
            {
                if (await SteamGameAsync(item.GetProperty("id").GetInt32(), ct).ConfigureAwait(false) is { } g) return g;
            }
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            Log.Debug(ex, "{Title} kunde inte sökas på Steam", title);
        }
        try
        {
            return await WikiGameAsync(title, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            Log.Debug(ex, "{Title} kunde inte hämtas från PCGamingWiki", title);
            return null;
        }
    }

    private static bool IsImageAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme == "https"
        && (u.Host.EndsWith(".steamstatic.com", StringComparison.Ordinal) || u.Host is "upload.wikimedia.org" or "thumb.wikimedia.org");

    /// <summary>Spelbilden, eller null om den inte gick att hämta.</summary>
    public static async Task<byte[]?> ImageAsync(string address)
    {
        if (!IsImageAddress(address)) return null;
        try
        {
            using var r = await PoliteAsync(address, default).ConfigureAwait(false);
            return await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            Log.Debug(ex, "Spelbilden kunde inte hämtas");
            return null;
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
                return game with { Min = wiki.Min, Rec = wiki.Rec, WikiPage = wiki.WikiPage, Image = game.Image ?? wiki.Image };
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
        var image = d.TryGetProperty("header_image", out var h) && IsImageAddress(h.GetString()) ? h.GetString() : null;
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
        if (!doc.RootElement.TryGetProperty("parse", out var parse)) return null;
        var text = parse.GetProperty("wikitext").GetProperty("*").GetString() ?? "";
        var game = ReadWiki(parse.GetProperty("title").GetString() ?? page, text);
        return game is null ? null : game with { Image = await CoverAsync(game.Title, ct).ConfigureAwait(false) };
    }

    /// <summary>Omslaget från Wikipedia, för spel som inte finns på Steam.</summary>
    private static async Task<string?> CoverAsync(string title, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await WikipediaAsync(
                $"query&redirects=1&prop=pageimages&piprop=thumbnail&pithumbsize=460&pilicense=any&titles={Uri.EscapeDataString($"{title} (video game)|{title}")}", ct).ConfigureAwait(false));
            var pages = doc.RootElement.GetProperty("query").GetProperty("pages").EnumerateObject().Select(x => x.Value).Where(p => !p.TryGetProperty("missing", out _))
                .OrderByDescending(p => p.GetProperty("title").GetString()!.EndsWith("(video game)", StringComparison.Ordinal)).ToList();
            if (pages.Select(p => p.TryGetProperty("thumbnail", out var t) ? t.GetProperty("source").GetString() : null).FirstOrDefault(IsImageAddress) is { } image) return image;
            return pages.Count > 0 ? await InfoboxImageAsync(pages[0].GetProperty("title").GetString()!, ct).ConfigureAwait(false) : null;
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            Log.Debug(ex, "Omslaget till {Title} kunde inte hittas", title);
            return null;
        }
    }

    /// <summary>Bilden i faktarutan, oftast spelets logotyp, när sidan inte har något omslag.</summary>
    private static async Task<string?> InfoboxImageAsync(string page, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await WikipediaAsync($"parse&prop=wikitext&section=0&page={Uri.EscapeDataString(page)}", ct).ConfigureAwait(false));
        var text = doc.RootElement.GetProperty("parse").GetProperty("wikitext").GetProperty("*").GetString() ?? "";
        var file = Regex.Match(text, @"^\s*\|\s*(?:image|logo)\s*=[^\n]*?(?:(?:File|Image):)?([^\[\]|=:{}\n]+\.(?:svg|png|jpe?g))", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value.Trim();
        if (file.Length == 0) return null;
        using var info = JsonDocument.Parse(await WikipediaAsync($"query&prop=imageinfo&iiprop=url&iiurlwidth=460&titles={Uri.EscapeDataString("File:" + file)}", ct).ConfigureAwait(false));
        var found = info.RootElement.GetProperty("query").GetProperty("pages").EnumerateObject().First().Value;
        var address = found.TryGetProperty("imageinfo", out var i) && i[0].TryGetProperty("thumburl", out var t) ? t.GetString() : null;
        return IsImageAddress(address) ? address : null;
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
