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
/// på Windows, tillsammans med Steams topplista. Störst är de som flest spelar just nu. Kraven kommer från Steam eller
/// PCGamingWiki. Går något fel används den senast sparade listan. Inget om datorn skickas.
/// </summary>
public sealed class GameCatalog
{
    private const int MaxGames = 24;
    private const int CallOfDutyLauncher = 1938090;
    private const string Wikipedia = "https://en.wikipedia.org/w/api.php?format=json&action=";
    private const string Wiki = "https://www.pcgamingwiki.com/";
    private static readonly TimeSpan NewFor = TimeSpan.FromDays(120);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly HttpClient Http = CreateClient();
    private readonly string _file = Path.Combine(AppPaths.LocalDataDir, "games.json");

    /// <summary>Höjs när listan tas fram på ett nytt sätt, så att en äldre sparad lista byts ut direkt.</summary>
    private const int ListVersion = 2;

    private sealed record Saved(DateTimeOffset Fetched, List<GameInfo> Games, int Version = 0);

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
                return (s.Games, s.Version == ListVersion && age >= TimeSpan.Zero && age < TimeSpan.FromHours(24));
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
            foreach (var c in (await CandidatesAsync(ct).ConfigureAwait(false)).OrderByDescending(c => c.Score).DistinctBy(c => Key(c.Title)))
            {
                if (games.Count == MaxGames) break;
                if (await DetailsAsync(c, ct).ConfigureAwait(false) is { } g && games.All(x => Key(x.Title) != Key(g.Title))) games.Add(g);
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
            if (games.Count > 0)
            {
                Directory.CreateDirectory(AppPaths.LocalDataDir);
                await File.WriteAllTextAsync(_file, JsonSerializer.Serialize(new Saved(DateTimeOffset.Now, games, ListVersion)), ct).ConfigureAwait(false);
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

    internal sealed record Release(string Title, string? Page, DateTime Date);

    internal sealed record SteamRow(int Id, string Title, DateTime Date, int Reviews);

    private sealed record PageInfo(long Views, string? Image, bool IsGame);

    /// <summary>Score är antalet som spelar just nu, eller en uppskattning av det för spel utanför Steam.</summary>
    private sealed record Candidate(string Title, DateTime Date, int? SteamId, string? Image, double Score);

    private static async Task<List<Candidate>> CandidatesAsync(CancellationToken ct)
    {
        var steam = await SteamListAsync(ct).ConfigureAwait(false);
        var (releases, pages) = await AllStoresAsync(ct).ConfigureAwait(false);
        var views = new Dictionary<int, long>();
        var elsewhere = new List<(Release Release, PageInfo Page)>();
        foreach (var (release, page) in releases.DistinctBy(r => Key(r.Title)).Select(r => (r, pages[r.Page!])).OrderByDescending(x => x.Item2.Views).Take(40))
        {
            var id = steam.FirstOrDefault(s => Key(s.Title) == Key(release.Title))?.Id;
            if (id is null)
            {
                // Svarar inte Steam vet vi inte om spelet finns där, och då hoppas det över.
                try
                {
                    id = await SteamIdAsync(release.Title, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
                {
                    Log.Debug(ex, "{Title} kunde inte sökas på Steam", release.Title);
                    continue;
                }
                await Task.Delay(400, ct).ConfigureAwait(false);
                if (id is { } found) steam.Add(new SteamRow(found, release.Title, release.Date, 0));
            }
            if (id is { } i) views[i] = page.Views;
            else if (page.IsGame) elsewhere.Add((release, page));
        }

        var played = new List<(SteamRow Game, double Players)>();
        var ratios = new List<double>();
        foreach (var s in steam.DistinctBy(s => s.Id))
        {
            var players = await PlayersAsync(s.Id, ct).ConfigureAwait(false);
            // Call of Duty-spelen startas genom ett gemensamt program, och det är där Steam räknar spelarna.
            if (players is null && s.Title.StartsWith("Call of Duty", StringComparison.OrdinalIgnoreCase)) players = await PlayersAsync(CallOfDutyLauncher, ct).ConfigureAwait(false);
            if (players > 0 && views.TryGetValue(s.Id, out var v) && v > 0) ratios.Add((double)players / v);
            // Utan spelarantal: recensionerna ger en grov storlek.
            played.Add((s, players ?? s.Reviews / 10.0));
        }
        // Utanför Steam finns inget spelarantal. Intresset på Wikipedia räknas om med förhållandet hos spelen som har båda:
        // i underkant för Steam-spel som också säljs i andra butiker, i överkant för spel som bara finns där.
        ratios.Sort();
        double Ratio(double at) => ratios.Count > 0 ? ratios[(int)(ratios.Count * at)] : 0.3;
        var result = played.Select(p => new Candidate(p.Game.Title, p.Game.Date, p.Game.Id, null, Math.Max(p.Players, views.GetValueOrDefault(p.Game.Id) * Ratio(0.5)))).ToList();
        result.AddRange(elsewhere.Select(e => new Candidate(e.Release.Title, e.Release.Date, null, e.Page.Image, e.Page.Views * Ratio(0.75))));
        foreach (var c in result.OrderByDescending(c => c.Score).Take(40)) Log.Debug("Spel {Title}: {Score:0}", c.Title, c.Score);
        return result;
    }

    private static async Task<GameInfo?> DetailsAsync(Candidate c, CancellationToken ct)
    {
        try
        {
            if (c.SteamId is { } id) return await SteamGameAsync(id, ct).ConfigureAwait(false) is { } g ? g with { Released = c.Date } : null;
            var wiki = await WikiGameAsync(c.Title, ct).ConfigureAwait(false);
            return (wiki ?? new GameInfo(c.Title, null, null, null, null, null, null)) with { Title = c.Title, Released = c.Date, Image = c.Image ?? wiki?.Image };
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            Log.Debug(ex, "{Title} kunde inte hämtas", c.Title);
            return c.SteamId is null ? new GameInfo(c.Title, c.Date, null, null, c.Image, null, null) : null;
        }
    }

    /// <summary>De nya spelen bland Steams 300 bäst säljande.</summary>
    private static async Task<List<SteamRow>> SteamListAsync(CancellationToken ct)
    {
        var rows = new List<SteamRow>();
        try
        {
            for (var start = 0; start < 300; start += 100)
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(
                    $"https://store.steampowered.com/search/results/?query&start={start}&count=100&filter=topsellers&category1=998&os=win&infinite=1&l=english", ct).ConfigureAwait(false));
                rows.AddRange(NewRows(doc.RootElement.GetProperty("results_html").GetString() ?? "", DateTime.Today));
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            Log.Warning(ex, "Steams topplista kunde inte hämtas");
        }
        return rows;
    }

    private static async Task<int?> PlayersAsync(int id, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://api.steampowered.com/ISteamUserStats/GetNumberOfCurrentPlayers/v1/?appid={id}", ct).ConfigureAwait(false));
            return doc.RootElement.GetProperty("response").TryGetProperty("player_count", out var n) && n.GetInt32() is > 0 and var count ? count : null;
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Nya Windows-spel oavsett butik, med hur omtalade de är.</summary>
    private static async Task<(List<Release> Releases, Dictionary<string, PageInfo> Pages)> AllStoresAsync(CancellationToken ct)
    {
        try
        {
            var today = DateTime.Today;
            var releases = new List<Release>();
            foreach (var year in new[] { today.Year, (today - NewFor).Year }.Distinct())
            {
                using var doc = JsonDocument.Parse(await WikipediaAsync($"parse&prop=wikitext&redirects=1&page=List_of_video_games_released_in_{year}", ct).ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("parse", out var p))
                    releases.AddRange(ReadReleases(p.GetProperty("wikitext").GetProperty("*").GetString() ?? "", year).Where(r => r.Page is not null && r.Date <= today && today - r.Date <= NewFor));
            }
            var pages = await PageInfoAsync(releases.Select(r => r.Page!).Distinct().ToList(), ct).ConfigureAwait(false);
            releases.RemoveAll(r => !pages.ContainsKey(r.Page!));
            return (releases, pages);
        }
        catch (Exception ex) when (IsNetworkError(ex) && !ct.IsCancellationRequested)
        {
            Log.Warning(ex, "Listan över spelsläpp kunde inte hämtas");
            return ([], []);
        }
    }

    /// <summary>Rader med datum, titel, plattform och typ. Bara spel för Windows tas med, inte tillägg till äldre spel.</summary>
    internal static IEnumerable<Release> ReadReleases(string text, int year)
    {
        foreach (var row in Regex.Split(text, @"\n\|-[^\n]*"))
        {
            if (Regex.Match(row, @"^\s*\|\s*(?:\{\{dts\|)?([A-Z][a-z]+ \d{1,2})\b[^\n]*\n\|\s*([^\n]+)\n\|\s*([^\n]+)\n\|\s*([^\n]+)") is not { Success: true } m) continue;
            if (m.Groups[4].Value.StartsWith("Expansion", StringComparison.OrdinalIgnoreCase)) continue;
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
    private static async Task<Dictionary<string, PageInfo>> PageInfoAsync(IReadOnlyList<string> titles, CancellationToken ct)
    {
        var info = new Dictionary<string, PageInfo>();
        foreach (var chunk in titles.Chunk(50))
        {
            var query = $"query&prop=pageviews%7Cpageimages%7Cdescription&pvipdays=14&piprop=thumbnail&pithumbsize=460&pilimit=50&pilicense=any&titles={Uri.EscapeDataString(string.Join('|', chunk))}";
            var more = "";
            for (var i = 0; i < 10; i++)
            {
                using var doc = JsonDocument.Parse(await WikipediaAsync(query + more, ct).ConfigureAwait(false));
                foreach (var p in doc.RootElement.GetProperty("query").GetProperty("pages").EnumerateObject().Select(x => x.Value))
                {
                    var title = p.GetProperty("title").GetString() ?? "";
                    var old = info.GetValueOrDefault(title);
                    var views = p.TryGetProperty("pageviews", out var v) ? v.EnumerateObject().Sum(x => x.Value.ValueKind == JsonValueKind.Number ? x.Value.GetInt64() : 0) : 0;
                    var image = p.TryGetProperty("thumbnail", out var t) ? t.GetProperty("source").GetString() : null;
                    var game = p.TryGetProperty("description", out var d) && d.GetString()?.Contains("game", StringComparison.OrdinalIgnoreCase) == true;
                    info[title] = new PageInfo(Math.Max(old?.Views ?? 0, views), old?.Image ?? (IsImageAddress(image) ? image : null), game || old?.IsGame == true);
                }
                if (!doc.RootElement.TryGetProperty("continue", out var c)) break;
                more = string.Concat(c.EnumerateObject().Select(x => $"&{x.Name}={Uri.EscapeDataString(x.Value.ToString())}"));
            }
        }
        return info;
    }

    private static async Task<int?> SteamIdAsync(string title, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(title)}&l=english&cc=us", ct).ConfigureAwait(false));
        return doc.RootElement.GetProperty("items").EnumerateArray().Where(i => Key(i.GetProperty("name").GetString() ?? "") == Key(title)).Select(i => (int?)i.GetProperty("id").GetInt32()).FirstOrDefault();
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

    /// <summary>Nysläppta spel ur topplistan, utan sexspel (Steams innehållsmärkning 3 och 4).</summary>
    internal static IEnumerable<SteamRow> NewRows(string html, DateTime today)
    {
        foreach (var row in html.Split("<a href=").Skip(1))
        {
            if (Regex.Match(row, "data-ds-appid=\"(\\d{1,9})\"") is not { Success: true } id) continue;
            if (Regex.Match(row, "data-ds-descids=\"\\[([\\d,]*)\\]\"").Groups[1].Value.Split(',').Any(x => x is "3" or "4")) continue;
            var date = Regex.Match(row, "search_released[^>]*>\\s*([^<]*?)\\s*<").Groups[1].Value;
            if (!DateTime.TryParse(date, English, DateTimeStyles.None, out var released) || released > today || today - released > NewFor) continue;
            int.TryParse(Regex.Match(row, "of the ([\\d,]+) user reviews").Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var reviews);
            var title = WebUtility.HtmlDecode(Regex.Match(row, "class=\"title\">([^<]*)<").Groups[1].Value);
            yield return new SteamRow(int.Parse(id.Groups[1].Value, CultureInfo.InvariantCulture), title, released, reviews);
        }
    }

    private static async Task<GameInfo?> SteamGameAsync(int id, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={id}&l=english", ct).ConfigureAwait(false));
        var game = ReadSteam(id, doc.RootElement);
        if (game is null || PartScore.GpuNeed(game.Min?.Gpu).Count > 0) return game;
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
