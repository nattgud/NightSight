using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NightSight.Core.Fixes;
using NightSight.Core.Models;
using NightSight.Core.Platform;
using NightSight.Core.Storage;

namespace NightSight.Core.Checks;

public sealed record GameLibrary(string Launcher, string Path);

/// <summary>Hittar spelbibliotek via launchrarnas konfigurationsfiler och registret (endast läsning).</summary>
public sealed class GameLibraryFinder
{
    private readonly SystemContext _ctx;
    public GameLibraryFinder(SystemContext ctx) => _ctx = ctx;

    private static readonly Regex VdfPath = new("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);

    public IReadOnlyList<GameLibrary> FindLibraries()
    {
        var list = new List<GameLibrary>();
        void Add(string launcher, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = path.Replace('/', '\\').Replace("\\\\", "\\").TrimEnd('\\');
            if (path.Length < 3 || !_ctx.Files.DirectoryExists(path)) return;
            if (!list.Any(l => l.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) list.Add(new GameLibrary(launcher, path));
        }

        // Steam
        var steam = _ctx.Registry.GetValue(RegHive.CurrentUser, @"Software\Valve\Steam", "SteamPath") as string
                    ?? _ctx.Registry.GetValue(RegHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") as string;
        if (!string.IsNullOrWhiteSpace(steam))
        {
            var vdf = _ctx.Files.ReadAllText(System.IO.Path.Combine(steam.Replace('/', '\\'), "steamapps", "libraryfolders.vdf"));
            var found = false;
            if (vdf is not null)
            {
                foreach (Match m in VdfPath.Matches(vdf))
                {
                    Add("Steam", System.IO.Path.Combine(m.Groups[1].Value.Replace("\\\\", "\\"), "steamapps", "common"));
                    found = true;
                }
            }
            if (!found) Add("Steam", System.IO.Path.Combine(steam, "steamapps", "common"));
        }

        // Epic Games
        var programData = _ctx.Env("ProgramData") ?? @"C:\ProgramData";
        foreach (var item in _ctx.Files.GetFiles(System.IO.Path.Combine(programData, @"Epic\EpicGamesLauncher\Data\Manifests"), "*.item"))
        {
            try
            {
                var text = _ctx.Files.ReadAllText(item);
                if (text is null) continue;
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("InstallLocation", out var loc)) Add("Epic Games", loc.GetString());
            }
            catch (JsonException)
            {
                // trasig manifestfil – hoppa över
            }
        }

        // GOG, EA, Ubisoft (registret, endast läsning)
        void FromSubKeys(string launcher, string key, params string[] valueNames)
        {
            foreach (var sub in _ctx.Registry.GetSubKeyNames(RegHive.LocalMachine, key))
            {
                foreach (var v in valueNames)
                {
                    if (_ctx.Registry.GetValue(RegHive.LocalMachine, $@"{key}\{sub}", v) is string p) Add(launcher, p);
                }
            }
        }
        FromSubKeys("GOG", @"SOFTWARE\WOW6432Node\GOG.com\Games", "path");
        FromSubKeys("EA", @"SOFTWARE\WOW6432Node\Electronic Arts", "Install Dir");
        FromSubKeys("EA", @"SOFTWARE\WOW6432Node\EA Games", "Install Dir");
        FromSubKeys("Ubisoft", @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs", "InstallDir");

        // Xbox-appen: .GamingRoot i roten på varje enhet
        foreach (var d in _ctx.Drives.GetFixedDrives())
        {
            var bytes = _ctx.Files.ReadAllBytes(System.IO.Path.Combine(d.Name, ".GamingRoot"));
            var folder = ParseGamingRoot(bytes);
            if (folder is not null) Add("Xbox", System.IO.Path.Combine(d.Name, folder));
        }
        return list;
    }

    /// <summary>.GamingRoot: "RGBX" + 4 byte + UTF-16-sökväg utan enhetsbokstav.</summary>
    internal static string? ParseGamingRoot(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 10) return null;
        if (bytes[0] != (byte)'R' || bytes[1] != (byte)'G' || bytes[2] != (byte)'B' || bytes[3] != (byte)'X') return null;
        var s = Encoding.Unicode.GetString(bytes, 8, bytes.Length - 8).TrimEnd('\0').Trim('\\');
        return string.IsNullOrWhiteSpace(s) || s.Contains("..") ? null : s;
    }
}

/// <summary>Kopplar enhetsbokstäver till disktyp via Windows lagrings-API (WMI).</summary>
public static class DiskMedia
{
    public enum MediaKind { Unknown, Hdd, Ssd }

    public static Dictionary<char, MediaKind> DriveLetterMedia(IWmi wmi)
    {
        var scope = @"root\Microsoft\Windows\Storage";
        var disks = wmi.Query("SELECT DeviceId, MediaType FROM MSFT_PhysicalDisk", scope)
            .Where(d => d.Str("DeviceId") is not null)
            .ToDictionary(d => d.Str("DeviceId")!, d => d.Int("MediaType") switch
            {
                3 => MediaKind.Hdd,
                4 or 5 => MediaKind.Ssd,
                _ => MediaKind.Unknown,
            });
        var map = new Dictionary<char, MediaKind>();
        foreach (var p in wmi.Query("SELECT DiskNumber, DriveLetter FROM MSFT_Partition", scope))
        {
            var letter = p.Str("DriveLetter");
            if (string.IsNullOrEmpty(letter) || letter[0] == '\0') continue;
            var diskNo = p.Long("DiskNumber")?.ToString();
            map[char.ToUpperInvariant(letter[0])] = diskNo is not null && disks.TryGetValue(diskNo, out var kind) ? kind : MediaKind.Unknown;
        }
        return map;
    }
}

public sealed class GamesOnHddCheck : CheckBase
{
    private readonly SystemContext _ctx;
    private readonly GameLibraryFinder _games;

    public GamesOnHddCheck(SystemContext ctx, GameLibraryFinder games)
    {
        _ctx = ctx;
        _games = games;
    }

    public override string Id => "games-on-hdd";
    public override string Category => Categories.Storage;
    public override string Title => L.T("Spel på hårddisk (HDD)", "Games on a hard disk (HDD)");

    private static string Explanation =>
        L.T("Mekaniska hårddiskar (HDD) är många gånger långsammare än SSD. Spel på HDD laddar långsamt och kan hacka när nya ", "Mechanical hard disks (HDD) are many times slower than SSDs. Games on an HDD load slowly and can stutter when new ") +
        L.T("områden eller texturer laddas, särskilt i nya spel.", "areas or textures are loaded, especially in new games.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var libs = _games.FindLibraries();
        if (libs.Count == 0) return Task.FromResult(Ok(L.T("Inga spelbibliotek hittades.", "No game libraries were found."), Explanation));
        var media = DiskMedia.DriveLetterMedia(_ctx.Wmi);
        if (media.Count == 0) return Task.FromResult(Unknown(L.T("Disktyperna kunde inte läsas.", "The disk types could not be read.")));

        var onHdd = libs.Where(l => media.TryGetValue(char.ToUpperInvariant(l.Path[0]), out var k) && k == DiskMedia.MediaKind.Hdd).ToList();
        var measured = string.Join("\n", libs.Select(l =>
        {
            var kind = media.TryGetValue(char.ToUpperInvariant(l.Path[0]), out var k) ? k : DiskMedia.MediaKind.Unknown;
            return $"{l.Launcher}: {l.Path} ({(kind == DiskMedia.MediaKind.Hdd ? "HDD" : kind == DiskMedia.MediaKind.Ssd ? "SSD" : L.T("okänd", "unknown"))})";
        }));
        if (onHdd.Count == 0) return Task.FromResult(Ok(L.T($"{libs.Count} spelbibliotek hittades, inga på HDD.", $"{libs.Count} game libraries found, none on HDD."), Explanation, measured));

        var hasSsd = media.Values.Any(v => v == DiskMedia.MediaKind.Ssd);
        var steps = new List<string>();
        if (hasSsd)
        {
            steps.Add(L.T("Du har redan en SSD. Flytta de spel du spelar mest dit:", "You already have an SSD. Move the games you play most there:"));
            steps.Add(L.T("Steam: Inställningar → Lagring → välj spelet → \"Flytta\".", "Steam: Settings → Storage → choose the game → \"Move\"."));
            steps.Add(L.T("Epic, EA, Ubisoft och Xbox har liknande \"Flytta\" i spelets inställningar. Annars: avinstallera och installera om på SSD:n.", "Epic, EA, Ubisoft and Xbox have a similar \"Move\" in the game's settings. Otherwise: uninstall and reinstall on the SSD."));
        }
        else
        {
            steps.Add(L.T("Köp en SSD (NVMe om moderkortet har M.2-plats, annars 2,5\" SATA).", "Buy an SSD (NVMe if the motherboard has an M.2 slot, otherwise 2.5\" SATA)."));
            steps.Add(L.T("Installera spelen på den nya disken via respektive launcher.", "Install the games on the new drive via each launcher."));
        }
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Medium,
            L.T($"{onHdd.Count} spelbibliotek ligger på en mekanisk hårddisk.", $"{onHdd.Count} game libraries are on a mechanical hard disk."), Explanation, measured, L.T("Spel på SSD", "Games on SSD"), steps));
    }
}

public sealed class DiskSpaceCheck : CheckBase
{
    private readonly SystemContext _ctx;
    private readonly Func<AppSettings> _settings;

    public DiskSpaceCheck(SystemContext ctx, Func<AppSettings> settings)
    {
        _ctx = ctx;
        _settings = settings;
    }

    public override string Id => "disk-space";
    public override string Category => Categories.Storage;
    public override string Title => L.T("Ledigt diskutrymme", "Free disk space");

    private static string Explanation =>
        L.T("En nästan full disk gör Windows långsammare och kan stoppa uppdateringar av spel och Windows. SSD-diskar blir dessutom ", "A nearly full disk makes Windows slower and can stop updates of games and Windows. SSDs also get ") +
        L.T("långsammare när de är nästan fulla.", "slower when they are nearly full.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var drives = _ctx.Drives.GetFixedDrives();
        if (drives.Count == 0) return Task.FromResult(Unknown(L.T("Inga diskar kunde läsas.", "No disks could be read.")));
        var s = _settings();
        var measured = string.Join("\n", drives.Select(d => L.T($"{d.Name} {Used(d):0} % fullt ({TempFilesCheck.Format(d.FreeBytes)} ledigt)", $"{d.Name} {Used(d):0} % full ({TempFilesCheck.Format(d.FreeBytes)} free)")));
        var problem = drives.Where(d => Used(d) >= s.DiskProblemPercent).ToList();
        var warn = drives.Where(d => Used(d) >= s.DiskWarningPercent && Used(d) < s.DiskProblemPercent).ToList();
        var steps = new[]
        {
            L.T("Öppna Inställningar → System → Lagring och klicka på \"Rensningsrekommendationer\".", "Open Settings → System → Storage and click \"Cleanup recommendations\"."),
            L.T("Avinstallera spel du inte spelar längre (de går att installera igen senare).", "Uninstall games you no longer play (they can be installed again later)."),
            L.T("Töm mappen Hämtade filer och papperskorgen när du vet att du inte behöver innehållet.", "Empty the Downloads folder and the Recycle Bin when you know you do not need the contents."),
        };
        if (problem.Count > 0)
        {
            var sys = problem.Any(d => d.IsSystemDrive);
            return Task.FromResult(Result(CheckStatus.Problem, sys ? Severity.High : Severity.Medium,
                string.Join(", ", problem.Select(d => d.Name.TrimEnd('\\'))) + L.T($" är mer än {s.DiskProblemPercent:0} % full.", $" is more than {s.DiskProblemPercent:0} % full."), Explanation, measured,
                L.T($"Under {s.DiskWarningPercent:0} %", $"Below {s.DiskWarningPercent:0} %"), steps));
        }
        if (warn.Count > 0)
        {
            return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
                string.Join(", ", warn.Select(d => d.Name.TrimEnd('\\'))) + L.T($" är mer än {s.DiskWarningPercent:0} % full.", $" is more than {s.DiskWarningPercent:0} % full."), Explanation, measured,
                L.T($"Under {s.DiskWarningPercent:0} %", $"Below {s.DiskWarningPercent:0} %"), steps));
        }
        return Task.FromResult(Ok(L.T("Alla diskar har gott om ledigt utrymme.", "All disks have plenty of free space."), Explanation, measured));
    }

    private static double Used(DriveData d) => d.TotalBytes <= 0 ? 0 : 100.0 * (d.TotalBytes - d.FreeBytes) / d.TotalBytes;
}

public sealed class DiskHealthCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public DiskHealthCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "disk-health";
    public override string Category => Categories.Storage;
    public override string Title => L.T("Diskarnas hälsa (SMART)", "Disk health (SMART)");

    private static string Explanation =>
        L.T("Diskar övervakar sig själva (SMART) och kan varna innan de går sönder. En varning betyder att du bör säkerhetskopiera viktiga filer direkt.", "Disks monitor themselves (SMART) and can warn before they fail. A warning means you should back up important files right away.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var disks = _ctx.Wmi.Query("SELECT FriendlyName, HealthStatus, MediaType FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage");
        if (disks.Count == 0) return Task.FromResult(Unknown(L.T("Diskarnas hälsostatus kunde inte läsas.", "The disks' health status could not be read.")));
        string Status(int? h) => h switch { 0 => L.T("Frisk", "Healthy"), 1 => L.T("Varning", "Warning"), 2 => L.T("Skadad", "Damaged"), _ => L.T("Okänd", "Unknown") };
        var measured = string.Join("\n", disks.Select(d => $"{d.Str("FriendlyName")}: {Status(d.Int("HealthStatus"))}"));

        // SMART-förutsägelse (kräver ofta administratör – används bara om den går att läsa).
        var predict = _ctx.Wmi.Query("SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus", @"root\wmi");
        var predicted = predict.Where(p => p.Bool("PredictFailure") == true).ToList();

        var bad = disks.Where(d => d.Int("HealthStatus") == 2).ToList();
        var warn = disks.Where(d => d.Int("HealthStatus") == 1).ToList();
        var steps = new[]
        {
            L.T("Säkerhetskopiera viktiga filer (bilder, dokument, sparfiler) till en annan disk eller molntjänst direkt.", "Back up important files (pictures, documents, save files) to another disk or cloud service right away."),
            L.T("Byt ut disken så snart som möjligt.", "Replace the disk as soon as possible."),
            L.T("Vill du se detaljer kan du använda tillverkarens eget verktyg (t.ex. Samsung Magician, WD Dashboard, Crucial Storage Executive).", "To see details you can use the manufacturer's own tool (e.g. Samsung Magician, WD Dashboard, Crucial Storage Executive)."),
        };
        if (bad.Count > 0 || predicted.Count > 0)
        {
            return Task.FromResult(Result(CheckStatus.Problem, Severity.High,
                bad.Count > 0 ? bad[0].Str("FriendlyName") + L.T(" rapporterar att den är skadad.", " reports that it is damaged.") : L.T("En disk varnar för att den snart kan gå sönder.", "A disk warns that it may fail soon."),
                Explanation, measured, L.T("Frisk", "Healthy"), steps));
        }
        if (warn.Count > 0)
        {
            return Task.FromResult(Result(CheckStatus.Problem, Severity.Medium,
                warn[0].Str("FriendlyName") + L.T(" rapporterar en varning.", " reports a warning."), Explanation, measured, L.T("Frisk", "Healthy"), steps));
        }
        if (disks.All(d => d.Int("HealthStatus") is null or 5))
        {
            return Task.FromResult(Unknown(L.T("Diskarna rapporterar ingen hälsostatus.", "The disks do not report a health status.")));
        }
        return Task.FromResult(Ok(L.T("Alla diskar rapporterar att de är friska.", "All disks report that they are healthy."), Explanation, measured));
    }
}

public sealed class CleanableSpaceCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public CleanableSpaceCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "cleanable-space";
    public override string Category => Categories.Storage;
    public override string Title => L.T("Rensbart utrymme från Windows", "Space Windows can clean up");

    private const long Threshold = 2L * 1024 * 1024 * 1024;

    private static string Explanation =>
        L.T("Efter stora Windows-uppdateringar sparas den gamla versionen (Windows.old) och nedladdade uppdateringsfiler. ", "After large Windows updates the old version (Windows.old) and downloaded update files are kept. ") +
        L.T("Det kan vara många gigabyte. NightSight raderar inte detta själv – använd Windows egna verktyg så blir det rätt.", "That can be many gigabytes. NightSight does not delete this itself – use Windows' own tools so it is done right.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var win = _ctx.Env("SystemRoot") ?? @"C:\Windows";
        var drive = System.IO.Path.GetPathRoot(win) ?? "C:\\";
        var winOld = _ctx.Files.GetDirectorySize(System.IO.Path.Combine(drive, "Windows.old"), ct);
        var updates = _ctx.Files.GetDirectorySize(System.IO.Path.Combine(win, "SoftwareDistribution", "Download"), ct);
        var total = winOld.Bytes + updates.Bytes;
        var parts = new List<string>();
        if (winOld.Bytes > 0) parts.Add($"Windows.old: {(winOld.Partial ? L.T("minst ", "at least ") : "")}{TempFilesCheck.Format(winOld.Bytes)}");
        if (updates.Bytes > 0) parts.Add(L.T("Uppdateringsfiler: ", "Update files: ") + $"{(updates.Partial ? L.T("minst ", "at least ") : "")}{TempFilesCheck.Format(updates.Bytes)}");
        var measured = parts.Count > 0 ? string.Join("\n", parts) : L.T("Inget hittades", "Nothing found");
        if (total < Threshold) return Task.FromResult(Ok(L.T("Inget stort rensbart utrymme hittades.", "No large amount of cleanable space was found."), Explanation, measured));
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
            L.T($"Minst {TempFilesCheck.Format(total)} kan frigöras med Windows egna verktyg.", $"At least {TempFilesCheck.Format(total)} can be freed with Windows' own tools."), Explanation, measured, null, new[]
            {
                L.T("Öppna Inställningar → System → Lagring → Tillfälliga filer.", "Open Settings → System → Storage → Temporary files."),
                L.T("Kryssa i \"Tidigare Windows-installationer\" och \"Rensning av Windows Update\".", "Tick \"Previous Windows installation(s)\" and \"Windows Update Cleanup\"."),
                L.T("Klicka på \"Ta bort filer\". (Efter att Windows.old tagits bort går det inte att återgå till den förra Windows-versionen.)", "Click \"Remove files\". (After Windows.old is removed you cannot go back to the previous Windows version.)"),
                L.T("Alternativ: tryck på Windows-tangenten, skriv \"Diskrensning\", klicka på \"Rensa systemfiler\".", "Alternative: press the Windows key, type \"Disk Cleanup\", click \"Clean up system files\"."),
            }));
    }
}
