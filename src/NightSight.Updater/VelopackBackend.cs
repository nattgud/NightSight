using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace NightSight.Updater;

/// <summary>Velopack mot GitHub Releases (publikt repo, ingen token, inga förhandsversioner).</summary>
public sealed class VelopackBackend : IUpdateBackend
{
    private readonly GithubSource _source = new(UpdaterConstants.RepoUrl, null, false, null);
    private readonly UpdateManager _manager;
    private UpdateManager? _fullManager;
    private readonly Dictionary<BackendUpdate, UpdateInfo> _infos = new();

    public VelopackBackend()
    {
        _manager = new UpdateManager(_source, new UpdateOptions(), null);
    }

    private static IVelopackLocator? Locator => VelopackLocator.IsCurrentSet ? VelopackLocator.Current : null;

    public bool IsInstalled => _manager.IsInstalled && !(Locator?.IsPortable ?? true);

    public string? CurrentVersion => _manager.IsInstalled ? _manager.CurrentVersion?.ToString() : null;

    public string? PackagesDir => Locator?.PackagesDir;

    public string? AppContentDir => Locator?.AppContentDir;

    public async Task<BackendUpdate?> CheckAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = await _manager.CheckForUpdatesAsync().WaitAsync(TimeSpan.FromMinutes(2), ct);
        if (info is null || info.IsDowngrade) return null;
        var t = info.TargetFullRelease;
        var u = new BackendUpdate(t.Version.ToString(), t.FileName, t.NotesMarkdown ?? "", info);
        lock (_infos) _infos[u] = info;
        return u;
    }

    public Task DownloadAsync(BackendUpdate update, bool forceFull, Action<int> progress, CancellationToken ct)
    {
        var info = (UpdateInfo)update.Native;
        if (forceFull)
        {
            // Ett nytt anrop utan delta-paket: hela paketet hämtas och kontrolleras igen.
            _fullManager ??= new UpdateManager(_source, new UpdateOptions { MaximumDeltasBeforeFallback = 0 }, null);
            var full = new UpdateInfo(info.TargetFullRelease, false, null!, Array.Empty<VelopackAsset>());
            return _fullManager.DownloadUpdatesAsync(full, progress, ct);
        }
        return _manager.DownloadUpdatesAsync(info, progress, ct);
    }

    public void ApplyAndRestart(BackendUpdate update, string[] restartArgs)
    {
        var info = (UpdateInfo)update.Native;
        _manager.ApplyUpdatesAndRestart(info.TargetFullRelease, restartArgs);
    }
}
