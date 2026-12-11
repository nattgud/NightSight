using NightSight.Core.Analysis;
using NightSight.Core.Models;
using NightSight.Core.Storage;

namespace NightSight.Core.Monitoring;

/// <summary>
/// En lätt kontroll en gång per dygn i bakgrunden. Den kör ett urval av analysens kontroller och
/// aviserar bara om nya allvarliga problem – samma problem påminns om tidigast efter en vecka.
/// Händelseloggen och temperaturer bevakas redan löpande och ingår därför inte.
/// </summary>
public static class DailyCheck
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);
    public static readonly TimeSpan RemindAfter = TimeSpan.FromDays(7);

    /// <summary>Kontroller som är snabba, inte går ut på nätet och kan hitta något allvarligt.</summary>
    public static readonly IReadOnlySet<string> CheckIds = new HashSet<string>
    {
        "disk-space", "disk-health", "antivirus", "gpu-driver", "uptime", "pending-reboot",
        "threat-masquerade", "threat-autostart", "threat-redirect", "threat-unsigned", "threat-traffic", "ssd-wear", "wifi-security",
    };

    public static bool IsDue(AppState state, DateTimeOffset now) =>
        state.LastDailyCheck is not { } last || now - last >= Every || last > now;

    /// <summary>Vilka problem som ska aviseras nu, och vad som ska sparas till nästa gång.</summary>
    internal static (List<CheckResult> Notify, Dictionary<string, DateTimeOffset> Remember) Select(
        IReadOnlyList<CheckResult> results, IReadOnlyDictionary<string, DateTimeOffset> notified, DateTimeOffset now)
    {
        var notify = new List<CheckResult>();
        var remember = new Dictionary<string, DateTimeOffset>();
        foreach (var r in results.Where(r => r.Status == CheckStatus.Problem))
        {
            if (notified.TryGetValue(r.CheckId, out var when) && now - when < RemindAfter && when <= now)
            {
                remember[r.CheckId] = when; // redan aviserat nyligen
                continue;
            }
            notify.Add(r);
            remember[r.CheckId] = now;
        }
        // Problem som är borta glöms, så att de aviseras igen om de kommer tillbaka.
        return (notify, remember);
    }

    internal static MonitorAlert? ToAlert(IReadOnlyList<CheckResult> notify, DateTimeOffset now)
    {
        if (notify.Count == 0) return null;
        var threat = notify.Any(r => r.CheckId.StartsWith("threat-", StringComparison.Ordinal));
        if (notify.Count == 1)
        {
            var r = notify[0];
            return new MonitorAlert("daily:" + r.CheckId, AlertKind.DailyCheck, r.Title,
                r.Summary + " " + L.T("Klicka för att se vad du kan göra.", "Click to see what you can do."), Array.Empty<string>(), now);
        }
        var titles = notify.OrderByDescending(r => r.CheckId.StartsWith("threat-", StringComparison.Ordinal)).ThenByDescending(r => r.Severity)
            .Select(r => r.Title).ToList();
        var list = string.Join(", ", titles.Take(3)) + (titles.Count > 3 ? L.T($" och {titles.Count - 3} till", $" and {titles.Count - 3} more") : "");
        return new MonitorAlert("daily", AlertKind.DailyCheck,
            threat ? L.T($"NightSight hittade {notify.Count} problem – bland annat ett möjligt hot", $"NightSight found {notify.Count} problems – including a possible threat")
                   : L.T($"NightSight hittade {notify.Count} problem", $"NightSight found {notify.Count} problems"),
            list + ". " + L.T("Klicka för att se vad du kan göra.", "Click to see what you can do."), Array.Empty<string>(), now);
    }

    /// <summary>Kör kontrollerna och returnerar högst en samlad avisering. Kraschar aldrig.</summary>
    public static async Task<IReadOnlyList<MonitorAlert>> RunAsync(IEnumerable<ICheck> checks, DataStore<AppState> store, DateTimeOffset now, CancellationToken ct)
    {
        var selected = checks.Where(c => CheckIds.Contains(c.Id)).ToList();
        var results = await AnalysisRunner.RunAsync(selected, null, ct).ConfigureAwait(false);
        var state = store.Load();
        var (notify, remember) = Select(results, state.NotifiedProblems, now);
        state.NotifiedProblems = remember;
        state.LastDailyCheck = now;
        store.Save(state);
        Serilog.Log.Information("Daglig kontroll: {Problems} problem, {New} nya ({Ids})",
            remember.Count, notify.Count, string.Join(", ", remember.Keys));
        return ToAlert(notify, now) is { } a ? [a with { HardwareDanger = notify.Any(r => r.CheckId == "disk-health") }] : [];
    }
}
