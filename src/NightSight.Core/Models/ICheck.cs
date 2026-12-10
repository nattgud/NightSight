using Serilog;

namespace NightSight.Core.Models;

/// <summary>
/// Gemensamt gränssnitt för alla kontroller. Kontroller som inte kan åtgärdas automatiskt
/// har CanAutoFix = false och kastar NotSupportedException från Fix/Undo.
/// </summary>
public interface ICheck
{
    string Id { get; }
    string Category { get; }
    string Title { get; }
    bool CanAutoFix { get; }

    /// <summary>Sant för tester som användaren själv måste starta (t.ex. nätverksmätningar).</summary>
    bool RequiresUserStart { get; }

    Task<CheckResult> RunAsync(CancellationToken ct = default);
    Task<FixPreview?> PreviewFixAsync(CancellationToken ct = default);
    Task<ChangeRecord> FixAsync(FixContext context, CancellationToken ct = default);
    Task UndoAsync(ChangeRecord record, FixContext context, CancellationToken ct = default);
}

/// <summary>Det användargränssnittet tillhandahåller när en åtgärd körs.</summary>
public sealed class FixContext
{
    /// <summary>Visar "Behåll ändringarna?" med nedräkning. Returnerar true om användaren bekräftar.</summary>
    public Func<string, int, Task<bool>> ConfirmKeepAsync { get; init; } = (_, _) => Task.FromResult(false);

    /// <summary>Körs innan en ändring verkställs så att ursprungsvärdet är sparat först.</summary>
    public Func<ChangeRecord, Task> PersistPendingAsync { get; init; } = _ => Task.CompletedTask;

    public IProgress<string>? Progress { get; init; }
}

/// <summary>Basklass som garanterar att en kontroll aldrig kraschar programmet.</summary>
public abstract class CheckBase : ICheck
{
    public abstract string Id { get; }
    public abstract string Category { get; }
    public abstract string Title { get; }
    public virtual bool CanAutoFix => false;
    public virtual bool RequiresUserStart => false;

    public async Task<CheckResult> RunAsync(CancellationToken ct = default)
    {
        try
        {
            return await Task.Run(() => RunCoreAsync(ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Kontrollen {CheckId} misslyckades", Id);
            return CheckResult.Undetermined(this, L.T("Kunde inte avgöras.", "Could not be determined."));
        }
    }

    protected abstract Task<CheckResult> RunCoreAsync(CancellationToken ct);

    public virtual Task<FixPreview?> PreviewFixAsync(CancellationToken ct = default) => Task.FromResult<FixPreview?>(null);

    public virtual Task<ChangeRecord> FixAsync(FixContext context, CancellationToken ct = default) =>
        throw new NotSupportedException(L.T("Den här kontrollen kan inte åtgärdas automatiskt.", "This check cannot be fixed automatically."));

    public virtual Task UndoAsync(ChangeRecord record, FixContext context, CancellationToken ct = default) =>
        throw new NotSupportedException(L.T("Den här kontrollen kan inte ångras.", "This check cannot be undone."));

    protected CheckResult Result(CheckStatus status, Severity severity, string summary, string explanation,
        string? measured = null, string? expected = null, IReadOnlyList<string>? steps = null,
        string? link = null, string? linkText = null) => new()
    {
        CheckId = Id,
        Category = Category,
        Title = Title,
        Status = status,
        Severity = status == CheckStatus.Ok ? Severity.Info : severity,
        Summary = summary,
        Explanation = explanation,
        Measured = measured,
        Expected = expected,
        FixSteps = steps ?? Array.Empty<string>(),
        Shortcuts = status is CheckStatus.ImprovementPossible or CheckStatus.Problem || steps is { Count: > 0 }
            ? ShortcutCatalog.For(Id)
            : Array.Empty<Shortcut>(),
        LinkUrl = link,
        LinkText = linkText,
        AutoFixAvailable = CanAutoFix && status is CheckStatus.ImprovementPossible or CheckStatus.Problem,
    };

    protected CheckResult Ok(string summary, string explanation, string? measured = null, string? expected = null) =>
        Result(CheckStatus.Ok, Severity.Info, summary, explanation, measured, expected);

    protected CheckResult NotApplicable(string why) => Result(CheckStatus.Ok, Severity.Info, why, why) with { Hidden = true };

    protected CheckResult Unknown(string summary, string? explanation = null, IReadOnlyList<string>? steps = null) =>
        Result(CheckStatus.Undetermined, Severity.Info, summary,
            explanation ?? L.T("NightSight kunde inte läsa den här informationen på din dator. Det betyder inte att något är fel.", "NightSight could not read this information on your PC. That does not mean anything is wrong."),
            steps: steps);
}
