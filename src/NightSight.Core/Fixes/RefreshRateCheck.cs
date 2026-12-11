using System.Text.Json;
using Serilog;
using NightSight.Core.Models;
using NightSight.Core.Platform;
using NightSight.Core.Storage;

namespace NightSight.Core.Fixes;

/// <summary>Fas 1: sätter varje skärm till högsta frekvens i nuvarande upplösning.</summary>
public sealed class RefreshRateCheck : CheckBase
{
    private readonly SystemContext _ctx;

    public RefreshRateCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "refresh-rate";
    public override string Category => Categories.Settings;
    public override string Title => L.T("Skärmens uppdateringsfrekvens", "Display refresh rate");
    public override bool CanAutoFix => true;

    public sealed record SavedMode(string Device, string Monitor, int Width, int Height, int Bpp, int Hz);

    internal sealed record Plan(DisplayInfo Display, DisplayMode Target);

    /// <summary>Lägsta skillnad som räknas (59 → 60 Hz räknas inte).</summary>
    private const int MinGainHz = 5;

    internal static DisplayMode? BestMode(DisplayInfo d)
    {
        var c = d.Current;
        return d.Modes
            .Where(m => m.Width == c.Width && m.Height == c.Height && !m.Interlaced && m.RefreshHz > 1
                        && (m.BitsPerPixel == c.BitsPerPixel || c.BitsPerPixel == 0))
            .OrderByDescending(m => m.RefreshHz)
            .FirstOrDefault();
    }

    internal IReadOnlyList<Plan> BuildPlan()
    {
        var plans = new List<Plan>();
        foreach (var d in _ctx.Displays.GetDisplays())
        {
            var best = BestMode(d);
            if (best is not null && best.RefreshHz - d.Current.RefreshHz >= MinGainHz)
            {
                plans.Add(new Plan(d, best with { BitsPerPixel = d.Current.BitsPerPixel }));
            }
        }
        return plans;
    }

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var displays = _ctx.Displays.GetDisplays();
        if (displays.Count == 0) return Task.FromResult(Unknown(L.T("Inga skärmar kunde läsas.", "No displays could be read.")));

        var plans = BuildPlan();
        var measured = string.Join("\n", displays.Select(d => $"{d.MonitorName}: {d.Current}"));
        var explanation =
            L.T("Uppdateringsfrekvensen (Hz) är hur många bilder per sekund skärmen visar. Många spelskärmar klarar 120–240 Hz, ", "The refresh rate (Hz) is how many images per second the display shows. Many gaming monitors handle 120–240 Hz, ") +
            L.T("men Windows står ofta kvar på 60 Hz efter installation eller byte av kabel. Högre frekvens ger mjukare bild och lägre fördröjning.", "but Windows often stays at 60 Hz after installation or after changing cable. A higher rate gives smoother motion and lower latency.");

        if (plans.Count == 0)
        {
            return Task.FromResult(Ok(L.T("Alla skärmar körs redan med högsta möjliga frekvens.", "All displays already run at the highest possible rate."), explanation, measured));
        }

        var expected = string.Join("\n", plans.Select(p => $"{p.Display.MonitorName}: {p.Target.RefreshHz} Hz"));
        var big = plans.Any(p => p.Display.Current.RefreshHz <= 75 && p.Target.RefreshHz >= 100);
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, big ? Severity.High : Severity.Medium,
            plans.Count == 1
                ? L.T($"{plans[0].Display.MonitorName} körs i {plans[0].Display.Current.RefreshHz} Hz men klarar {plans[0].Target.RefreshHz} Hz.", $"{plans[0].Display.MonitorName} runs at {plans[0].Display.Current.RefreshHz} Hz but supports {plans[0].Target.RefreshHz} Hz.")
                : L.T($"{plans.Count} skärmar körs lägre än de klarar.", $"{plans.Count} displays run lower than they support."),
            explanation, measured, expected, new[]
            {
                L.T("Klicka på \"Fixa automatiskt\" så ändrar NightSight detta åt dig och frågar om bilden ser bra ut.", "Click \"Fix automatically\" and NightSight changes this for you and asks whether the picture looks right."),
                L.T("Vill du göra det själv: Högerklicka på skrivbordet → Bildskärmsinställningar → Avancerad bildskärm.", "To do it yourself: Right-click the desktop → Display settings → Advanced display."),
                L.T("Välj skärmen och välj den högsta siffran under \"Välj en uppdateringsfrekvens\".", "Select the display and choose the highest number under \"Choose a refresh rate\"."),
            }));
    }

    public override Task<FixPreview?> PreviewFixAsync(CancellationToken ct = default)
    {
        var plans = BuildPlan();
        if (plans.Count == 0) return Task.FromResult<FixPreview?>(null);
        return Task.FromResult<FixPreview?>(new FixPreview(Id, Title,
            plans.Select(p => new FixPreviewItem(p.Display.MonitorName, $"{p.Display.Current.RefreshHz} Hz", $"{p.Target.RefreshHz} Hz")).ToList(),
            L.T("Du får 15 sekunder på dig att bekräfta att bilden ser bra ut. Annars återgår skärmen automatiskt.", "You get 15 seconds to confirm that the picture looks right. Otherwise the display reverts automatically.")));
    }

    public override async Task<ChangeRecord> FixAsync(FixContext context, CancellationToken ct = default)
    {
        var plans = BuildPlan();
        if (plans.Count == 0) throw new FixException(L.T("Det finns inget att ändra – skärmarna körs redan med högsta frekvens.", "There is nothing to change – the displays already run at the highest rate."));

        // Testa alla lägen innan något ändras.
        var tested = new List<Plan>();
        foreach (var p in plans)
        {
            var test = _ctx.Displays.TestMode(p.Display.DeviceName, p.Target);
            if (test == DisplayChangeResult.Success) tested.Add(p);
            else Log.Warning("CDS_TEST avvisade {Mode} för {Device}: {Result}", p.Target, p.Display.DeviceName, test);
        }
        if (tested.Count == 0) throw new FixException(L.T("Windows godkände inte den högre frekvensen. Inget ändrades.", "Windows did not accept the higher rate. Nothing was changed."));

        var original = tested.Select(p => new SavedMode(p.Display.DeviceName, p.Display.MonitorName, p.Display.Current.Width,
            p.Display.Current.Height, p.Display.Current.BitsPerPixel, p.Display.Current.RefreshHz)).ToList();
        var record = new ChangeRecord
        {
            CheckId = Id,
            Title = Title,
            Description = string.Join(", ", tested.Select(p => $"{p.Display.MonitorName}: {p.Display.Current.RefreshHz} → {p.Target.RefreshHz} Hz")),
            OriginalValue = JsonSerializer.Serialize(original, Json.Options),
            NewValue = JsonSerializer.Serialize(tested.Select(p => p.Target.RefreshHz), Json.Options),
            State = ChangeState.PendingConfirmation,
        };
        await context.PersistPendingAsync(record).ConfigureAwait(false);

        var applied = new List<SavedMode>();
        foreach (var p in tested)
        {
            var r = _ctx.Displays.ApplyMode(p.Display.DeviceName, p.Target);
            if (r == DisplayChangeResult.Success) applied.Add(original.First(o => o.Device == p.Display.DeviceName));
        }
        if (applied.Count == 0)
        {
            record.State = ChangeState.Failed;
            record.SetMessage(() => L.T("Windows kunde inte byta frekvens.", "Windows could not change the refresh rate."));
            return record;
        }

        bool keep;
        try
        {
            keep = await context.ConfirmKeepAsync(L.T("Ser bilden bra ut? Om skärmen blev svart eller flimrar, vänta så återställs den automatiskt.", "Does the picture look right? If the screen went black or flickers, just wait and it will be restored automatically."), 15).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Bekräftelsedialogen misslyckades");
            keep = false;
        }

        if (!keep)
        {
            Restore(applied);
            record.State = ChangeState.Undone;
            record.UndoneAt = DateTimeOffset.Now;
            record.SetMessage(() => L.T("Ändringen bekräftades inte och skärmen återställdes automatiskt.", "The change was not confirmed and the display was restored automatically."));
            return record;
        }

        record.State = ChangeState.Applied;
        record.OriginalValue = JsonSerializer.Serialize(applied, Json.Options);
        return record;
    }

    public override Task UndoAsync(ChangeRecord record, FixContext context, CancellationToken ct = default)
    {
        var saved = JsonSerializer.Deserialize<List<SavedMode>>(record.OriginalValue, Json.Options) ?? new();
        var failed = Restore(saved);
        if (failed.Count > 0)
        {
            throw new FixException(L.T($"Kunde inte återställa: {string.Join(", ", failed)}. Skärmen kan ha kopplats bort.", $"Could not restore: {string.Join(", ", failed)}. The display may have been disconnected."));
        }
        return Task.CompletedTask;
    }

    /// <summary>Återställer sparade lägen. Returnerar namn på skärmar som inte kunde återställas.</summary>
    public List<string> Restore(IEnumerable<SavedMode> saved)
    {
        var failed = new List<string>();
        foreach (var s in saved)
        {
            var r = _ctx.Displays.ApplyMode(s.Device, new DisplayMode(s.Width, s.Height, s.Bpp, s.Hz));
            if (r != DisplayChangeResult.Success) failed.Add(s.Monitor);
        }
        return failed;
    }
}
