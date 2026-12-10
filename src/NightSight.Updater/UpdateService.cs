using NightSight.Core;
using Serilog;
using NightSight.Core.Storage;

namespace NightSight.Updater;

/// <summary>En uppdatering som hittats av källan (Velopack/GitHub).</summary>
public sealed record BackendUpdate(string Version, string FileName, string NotesMarkdown, object Native);

/// <summary>Tunt lager runt Velopack så att flödet kan testas.</summary>
public interface IUpdateBackend
{
    bool IsInstalled { get; }
    string? CurrentVersion { get; }
    string? PackagesDir { get; }
    string? AppContentDir { get; }

    Task<BackendUpdate?> CheckAsync(CancellationToken ct);

    /// <param name="forceFull">Hämta hela paketet i stället för delta-paket.</param>
    Task DownloadAsync(BackendUpdate update, bool forceFull, Action<int> progress, CancellationToken ct);

    void ApplyAndRestart(BackendUpdate update, string[] restartArgs);
}

/// <summary>Hämtar .sig-filen som hör till ett paket.</summary>
public interface ISignatureSource
{
    /// <summary>Signaturtexten, eller null om den inte finns.</summary>
    Task<string?> GetAsync(string version, string fileName, CancellationToken ct);
}

public sealed class UpdateException : Exception
{
    public UpdateException(string userMessage, Exception? inner = null) : base(userMessage, inner) { }
}

public enum UpdateCheckStatus
{
    NotInstalled,
    UpToDate,
    Available,
    /// <summary>Det finns en ny version, men användaren har hoppat över den eller bett om påminnelse senare.</summary>
    Postponed,
    Failed,
}

public sealed record UpdateCheckResult(UpdateCheckStatus Status, AvailableUpdate? Update = null, string? Message = null);

public sealed record AvailableUpdate(AppVersion Version, string NotesMarkdown, BackendUpdate Backend);

/// <summary>
/// Hela uppdateringsflödet: kontrollera, hämta, verifiera signatur, installera.
/// Ingenting installeras utan att användaren har godkänt det.
/// </summary>
public sealed class UpdateService
{
    private readonly IUpdateBackend _backend;
    private readonly ISignatureSource _signatures;
    private readonly DataStore<AppSettings> _settings;
    private readonly DataStore<AppState> _state;
    private readonly Func<DateTimeOffset> _now;
    private readonly byte[] _publicKey;

    public UpdateService(IUpdateBackend backend, ISignatureSource signatures, DataStore<AppSettings> settings,
        DataStore<AppState> state, Func<DateTimeOffset>? now = null, string? publicKeyBase64 = null)
    {
        _backend = backend;
        _signatures = signatures;
        _settings = settings;
        _state = state;
        _now = now ?? (() => DateTimeOffset.Now);
        _publicKey = Convert.FromBase64String(publicKeyBase64 ?? UpdaterConstants.PublicKeyBase64);
    }

    public bool IsInstalled => _backend.IsInstalled;

    public string? CurrentVersion => _backend.CurrentVersion;

    /// <param name="manual">Sant när användaren själv klickat på "Sök efter uppdateringar" – då visas även överhoppade versioner.</param>
    public async Task<UpdateCheckResult> CheckAsync(bool manual, CancellationToken ct = default)
    {
        if (!_backend.IsInstalled)
        {
            return new(UpdateCheckStatus.NotInstalled, Message: L.T("NightSight körs utan installation, så automatiska uppdateringar är avstängda.", "NightSight is running without installation, so automatic updates are turned off."));
        }
        try
        {
            var found = await _backend.CheckAsync(ct);
            if (found is null) return new(UpdateCheckStatus.UpToDate);
            if (!AppVersion.TryParse(found.Version, out var target) || target!.IsPreRelease)
            {
                return new(UpdateCheckStatus.UpToDate);
            }
            if (AppVersion.TryParse(_backend.CurrentVersion, out var current) && !target.IsNewerThan(current!))
            {
                return new(UpdateCheckStatus.UpToDate);
            }

            var update = new AvailableUpdate(target, found.NotesMarkdown ?? "", found);
            if (!manual && IsPostponed(target)) return new(UpdateCheckStatus.Postponed, update);
            return new(UpdateCheckStatus.Available, update);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Uppdateringskontrollen misslyckades");
            return new(UpdateCheckStatus.Failed, Message: L.T("Kunde inte kontrollera uppdateringar. Kontrollera internetanslutningen och försök igen senare.", "Could not check for updates. Check the internet connection and try again later."));
        }
    }

    public bool IsPostponed(AppVersion version)
    {
        var s = _settings.Load();
        if (s.SkippedVersions.Any(v => AppVersion.TryParse(v, out var sv) && sv!.Equals(version))) return true;
        return s.RemindUpdateAfter is { } after && after > _now();
    }

    public void SkipVersion(AppVersion version) =>
        _settings.Update(s =>
        {
            if (!s.SkippedVersions.Contains(version.ToString())) s.SkippedVersions.Add(version.ToString());
        });

    public void RemindLater() => _settings.Update(s => s.RemindUpdateAfter = _now() + UpdaterConstants.RemindLaterDelay);

    /// <summary>
    /// Hämtar paketet och kontrollerar Ed25519-signaturen. Om ett paket som byggts ihop från delta-filer
    /// inte stämmer hämtas hela paketet en gång till. Returnerar sökvägen till ett verifierat paket.
    /// </summary>
    public async Task<string> DownloadAndVerifyAsync(AvailableUpdate update, IProgress<int>? progress, CancellationToken ct = default)
    {
        var b = update.Backend;
        string? signature;
        try
        {
            signature = await _signatures.GetAsync(b.Version, b.FileName, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new UpdateException(L.T("Kunde inte hämta uppdateringens signatur. Försök igen senare.", "Could not download the update's signature. Try again later."), ex);
        }
        if (string.IsNullOrWhiteSpace(signature))
        {
            throw new UpdateException(L.T("Uppdateringen saknar signatur och installeras inte av säkerhetsskäl.", "The update has no signature and will not be installed for security reasons."));
        }

        var path = PackagePath(b);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var forceFull = attempt > 0;
            try
            {
                await _backend.DownloadAsync(b, forceFull, p => progress?.Report(p), ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Nedladdningen misslyckades (fullt paket: {Full})", forceFull);
                if (forceFull) throw new UpdateException(L.T("Uppdateringen kunde inte laddas ner. Kontrollera internetanslutningen och försök igen.", "The update could not be downloaded. Check the internet connection and try again."), ex);
                TryDelete(path);
                continue;
            }

            var status = UpdateSignature.VerifyFile(_publicKey, path, UpdaterConstants.PackageId, b.Version, signature);
            if (status == SignatureStatus.Valid)
            {
                Log.Information("Uppdatering {Version} hämtad och signaturen är giltig", b.Version);
                return path;
            }
            Log.Warning("Signaturkontroll för {File}: {Status} (fullt paket: {Full})", path, status, forceFull);
            TryDelete(path);
        }
        throw new UpdateException(L.T("Uppdateringens signatur stämmer inte. Den installeras inte av säkerhetsskäl. Försök igen senare eller ladda ner NightSight från GitHub-sidan.", "The update's signature does not match. It will not be installed for security reasons. Try again later or download NightSight from the GitHub page."));
    }

    /// <summary>
    /// Förbereder återställning (kopia av nuvarande version + vakt som rullar tillbaka om den nya inte startar)
    /// och låter sedan Velopack installera och starta om appen.
    /// </summary>
    public void ApplyAndRestart(AvailableUpdate update, string verifiedPackagePath, IRollbackPreparer rollback)
    {
        // Sista kontroll direkt före installation.
        var b = update.Backend;
        if (!File.Exists(verifiedPackagePath) || !string.Equals(Path.GetFullPath(verifiedPackagePath), Path.GetFullPath(PackagePath(b)), StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateException(L.T("Uppdateringspaketet hittades inte. Försök igen.", "The update package was not found. Try again."));
        }

        var from = _backend.CurrentVersion ?? "";
        rollback.Prepare(from, update.Version.ToString());
        _state.Update(s => s.PendingUpdate = new PendingUpdate { FromVersion = from, ToVersion = update.Version.ToString(), StartedAt = _now() });
        Log.Information("Installerar uppdatering {From} → {To}", from, update.Version);
        _backend.ApplyAndRestart(b, new[] { "--updated-to", update.Version.ToString() });
    }

    private string PackagePath(BackendUpdate b)
    {
        var dir = _backend.PackagesDir ?? throw new UpdateException(L.T("NightSight är inte installerat på vanligt sätt, så uppdateringen kan inte installeras.", "NightSight is not installed the usual way, so the update cannot be installed."));
        return Path.Combine(dir, b.FileName);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Kunde inte ta bort {Path}", path);
        }
    }
}

/// <summary>Hämtar signaturen från GitHub-releasen (samma ställe som uppdateringen, inget annat nätverksanrop).</summary>
public sealed class GithubSignatureSource : ISignatureSource
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("NightSight-Updater");
        return c;
    }

    public async Task<string?> GetAsync(string version, string fileName, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(UpdaterConstants.SignatureUrl(version, fileName), ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        var text = await resp.Content.ReadAsStringAsync(ct);
        return text.Length > 1024 ? null : text.Trim();
    }
}
