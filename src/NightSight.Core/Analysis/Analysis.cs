using System.Text.Json;
using Serilog;
using NightSight.Core.Checks;
using NightSight.Core.Fixes;
using NightSight.Core.Models;
using NightSight.Core.Platform;
using NightSight.Core.Storage;

namespace NightSight.Core.Analysis;

/// <summary>Alla kontroller. Lägg till en ny kontroll här (se README.md).</summary>
public static class CheckCatalog
{
    public static IReadOnlyList<ICheck> Create(SystemContext ctx, Func<AppSettings> settings, Func<AppState> state, IElevatedRunner elevated)
    {
        var games = new GameLibraryFinder(ctx);
        return new ICheck[]
        {
            // Fas 1 – kan åtgärdas automatiskt
            new RefreshRateCheck(ctx),
            new GameModeCheck(ctx),
            new PowerPlanCheck(ctx, settings),
            new TempFilesCheck(elevated),
            new ChromeAiCheck(ctx, settings, elevated),

            // Hårdvara och BIOS
            new RamSpeedCheck(ctx),
            new RamChannelCheck(ctx),
            new DisplayOnIntegratedGpuCheck(ctx),
            new PcieLinkCheck(ctx, state),
            new ResizableBarCheck(ctx),
            new GpuOverclockCheck(ctx),
            new DisplayConnectionCheck(ctx),
            new VariableRefreshCheck(ctx),

            // Bärbara
            new LaptopGpuPreferenceCheck(ctx, games),
            new LaptopPowerSourceCheck(ctx),

            // Lagring
            new GamesOnHddCheck(ctx, games),
            new DiskSpaceCheck(ctx, settings),
            new DiskHealthCheck(ctx),
            new SsdWearCheck(ctx),
            new CleanableSpaceCheck(ctx),

            // Drivrutiner och system
            new GpuDriverCheck(ctx, settings),
            new ChipsetDriverCheck(ctx),
            new PendingRebootCheck(ctx),
            new UptimeCheck(ctx, settings),
            new PagefileCheck(ctx),

            // Bakgrundsprogram
            new StartupProgramsCheck(ctx),
            new LaunchersInStartupCheck(ctx),
            new RgbSoftwareCheck(ctx),
            new OverlaysCheck(ctx),
            new AntivirusCheck(ctx),
            new GameBarRecordingCheck(ctx),

            // Nätverk
            new ConnectionTypeCheck(ctx),
            new WifiQualityCheck(ctx),
            new EthernetSpeedCheck(ctx),
            new PingTestCheck(ctx),
            new BufferbloatCheck(ctx),

            // Händelseloggen
            new WheaCheck(ctx),
            new DisplayResetCheck(ctx),
            new BugCheckCheck(ctx),
            new DiskErrorCheck(ctx),
            new DefenderThreatsCheck(ctx),

            // Är datorn öppen utåt? (läser bara)
            new RemoteAccessCheck(ctx),
            new DnsServersCheck(ctx),
            new WifiSecurityCheck(ctx),
            new ExposureTestCheck(ctx),

            // Dolda hot (läser bara)
            new TrafficCheck(ctx),
            new MasqueradeCheck(ctx),
            new SuspiciousAutostartCheck(ctx),
            new NetworkRedirectCheck(ctx),
            new UnsignedProgramsCheck(ctx),

            // Säkerhet
            new MemoryIntegrityCheck(ctx),
        };
    }
}

public sealed record AnalysisProgress(int Done, int Total, string Current);

public static class AnalysisRunner
{
    public static TimeSpan CheckTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>Kör alla kontroller som inte kräver att användaren startar dem. Kraschar aldrig.</summary>
    public static async Task<IReadOnlyList<CheckResult>> RunAsync(IEnumerable<ICheck> checks, IProgress<AnalysisProgress>? progress, CancellationToken ct)
    {
        var list = checks.Where(c => !c.RequiresUserStart).ToList();
        var results = new CheckResult[list.Count];
        var done = 0;
        using var gate = new SemaphoreSlim(4);
        var tasks = list.Select(async (check, i) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                progress?.Report(new AnalysisProgress(done, list.Count, check.Title));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                try
                {
                    // Hård tidsgräns även för kontroller som inte reagerar på avbrott (t.ex. hängande WMI).
                    results[i] = await check.RunAsync(timeout.Token).WaitAsync(CheckTimeout, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    results[i] = CheckResult.Undetermined(check, L.T("Kontrollen tog för lång tid och avbröts.", "The check took too long and was stopped."));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warning(ex, "Oväntat fel i {Check}", check.Id);
                    results[i] = CheckResult.Undetermined(check, L.T("Kunde inte avgöras.", "Could not be determined."));
                }
                var n = Interlocked.Increment(ref done);
                progress?.Report(new AnalysisProgress(n, list.Count, check.Title));
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.Where(r => r is not null && !r.Hidden).ToList();
    }

    public static int Rank(CheckResult r) => r.Status switch
    {
        CheckStatus.Problem => 0,
        CheckStatus.ImprovementPossible => 1,
        CheckStatus.Undetermined => 2,
        _ => 3,
    };

    /// <summary>Sorterar per kategori och sedan efter allvarlighetsgrad.</summary>
    public static IEnumerable<IGrouping<string, CheckResult>> Group(IEnumerable<CheckResult> results) =>
        results
            .OrderBy(r => Array.IndexOf(Categories.Order, r.Category) is var i && i < 0 ? 99 : i)
            .ThenBy(Rank)
            .ThenByDescending(r => r.Severity)
            .GroupBy(r => r.Category);
}

/// <summary>Verkställer och ångrar automatiska åtgärder och för ändringshistoriken.</summary>
public sealed class ChangeManager
{
    private readonly DataStore<ChangeHistory> _store;
    private readonly IReadOnlyList<ICheck> _checks;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ChangeManager(DataStore<ChangeHistory> store, IReadOnlyList<ICheck> checks)
    {
        _store = store;
        _checks = checks;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<ChangeRecord> GetHistory() => _store.Load().Changes.OrderByDescending(c => c.Timestamp).ToList();

    public async Task<ChangeRecord> ApplyAsync(ICheck check, FixContext ui, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ctx = new FixContext
            {
                ConfirmKeepAsync = ui.ConfirmKeepAsync,
                Progress = ui.Progress,
                PersistPendingAsync = r =>
                {
                    Upsert(r);
                    return Task.CompletedTask;
                },
            };
            ChangeRecord record;
            try
            {
                record = await check.FixAsync(ctx, ct).ConfigureAwait(false);
            }
            catch (FixException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Åtgärden {Check} misslyckades", check.Id);
                throw new FixException(L.T("Åtgärden kunde inte genomföras. Inget har ändrats som inte kan ångras – se ändringshistoriken.", "The action could not be completed. Nothing has been changed that cannot be undone – see the change history."), ex);
            }
            Upsert(record);
            Log.Information("Ändring {Check}: {Description} ({State})", check.Id, record.Description, record.State);
            return record;
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task UndoAsync(Guid id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var history = _store.Load();
            var record = history.Changes.FirstOrDefault(c => c.Id == id) ?? throw new FixException(L.T("Ändringen hittades inte.", "The change was not found."));
            if (!record.CanUndo) throw new FixException(L.T("Den här ändringen kan inte längre ångras.", "This change can no longer be undone."));
            var check = _checks.FirstOrDefault(c => c.Id == record.CheckId) ?? throw new FixException(L.T("Kontrollen för ändringen finns inte längre.", "The check for this change no longer exists."));
            try
            {
                await check.UndoAsync(record, new FixContext(), ct).ConfigureAwait(false);
            }
            catch (FixException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Ångra misslyckades för {Id}", id);
                throw new FixException(L.T("Ändringen kunde inte ångras. Försök igen eller följ instruktionen för att ändra tillbaka manuellt.", "The change could not be undone. Try again or follow the instructions to change it back manually."), ex);
            }
            record.State = ChangeState.Undone;
            record.UndoneAt = DateTimeOffset.Now;
            _store.Save(history);
            Log.Information("Ångrade {Check}: {Description}", record.CheckId, record.Description);
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Ångrar alla aktiva ändringar i omvänd ordning. Returnerar felmeddelanden.</summary>
    public async Task<IReadOnlyList<string>> UndoAllAsync(CancellationToken ct = default)
    {
        var errors = new List<string>();
        foreach (var r in GetHistory().Where(c => c.CanUndo).OrderByDescending(c => c.Timestamp))
        {
            try
            {
                await UndoAsync(r.Id, ct).ConfigureAwait(false);
            }
            catch (FixException ex)
            {
                errors.Add($"{_checks.FirstOrDefault(c => c.Id == r.CheckId)?.Title ?? r.Title}: {ex.Message}");
            }
        }
        return errors;
    }

    /// <summary>
    /// Körs vid start: ändringar som aldrig bekräftades (t.ex. om programmet stängdes under 15-sekundersdialogen)
    /// återställs, och utgångna temp-karantäner töms.
    /// </summary>
    public void RecoverOnStartup(RefreshRateCheck refresh)
    {
        var history = _store.Load();
        var changed = false;
        foreach (var r in history.Changes.Where(c => c.State == ChangeState.PendingConfirmation))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<List<RefreshRateCheck.SavedMode>>(r.OriginalValue, Json.Options) ?? new();
                refresh.Restore(saved);
                r.State = ChangeState.Undone;
                r.UndoneAt = DateTimeOffset.Now;
                r.SetMessage(() => L.T("Ändringen bekräftades aldrig och återställdes när NightSight startade.", "The change was never confirmed and was reverted when NightSight started."));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Kunde inte återställa obekräftad ändring {Id}", r.Id);
                r.State = ChangeState.Failed;
            }
            changed = true;
        }
        var before = history.Changes.Count(c => c.State == ChangeState.Expired);
        TempFilesCheck.PurgeExpired(history);
        changed |= history.Changes.Count(c => c.State == ChangeState.Expired) != before;
        if (changed) _store.Save(history);
    }

    private void Upsert(ChangeRecord record)
    {
        var history = _store.Load();
        var i = history.Changes.FindIndex(c => c.Id == record.Id);
        if (i >= 0) history.Changes[i] = record;
        else history.Changes.Add(record);
        _store.Save(history);
    }
}
