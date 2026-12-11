using Microsoft.Win32;
using NightSight.Core.Models;
using NightSight.Core.Platform;
using NightSight.Core.Storage;

namespace NightSight.Core.Fixes;

/// <summary>
/// Chromes officiella policy för den lokala AI-modellen. Skrivs bara av hjälpprocessen (administratör).
/// En markering visar att värdet är vårt, så att en arbetsgivares policy aldrig rörs.
/// </summary>
public static class ChromeAiPolicy
{
    public const string Key = @"SOFTWARE\Policies\Google\Chrome";
    public const string Value = "GenAILocalFoundationalModelSettings";
    public const string MarkerKey = @"SOFTWARE\NightSight";
    public const string Marker = "ChromeAiPolicySet";

    public static void Block(RegistryKey machine)
    {
        using var key = machine.CreateSubKey(Key);
        if (key.GetValue(Value) is not null) throw new InvalidOperationException(L.T("Inställningen styrs redan av någon annan och ändras inte.", "The setting is already controlled by someone else and is not changed."));
        using var marker = machine.CreateSubKey(MarkerKey);
        marker.SetValue(Marker, 1, RegistryValueKind.DWord);
        key.SetValue(Value, 1, RegistryValueKind.DWord);
    }

    public static void Restore(RegistryKey machine)
    {
        using (var marker = machine.OpenSubKey(MarkerKey, true))
        {
            if (marker?.GetValue(Marker) is null) return; // inte vår ändring
            using (var key = machine.OpenSubKey(Key, true))
            {
                if (key?.GetValue(Value) is 1) key.DeleteValue(Value, false);
            }
            marker.DeleteValue(Marker, false);
        }
        // En tom policynyckel räcker för att Chrome ska visa "Hanteras av din organisation".
        using (var key = machine.OpenSubKey(Key))
        {
            if (key is null || key.ValueCount > 0 || key.SubKeyCount > 0) return;
        }
        machine.DeleteSubKey(Key, false);
    }
}

/// <summary>Låter användaren välja om Chromes lokala AI-modell (flera GB) ska finnas kvar.</summary>
public sealed class ChromeAiCheck : CheckBase
{
    private readonly SystemContext _ctx;
    private readonly Func<AppSettings> _settings;
    private readonly IElevatedRunner _elevated;

    public ChromeAiCheck(SystemContext ctx, Func<AppSettings> settings, IElevatedRunner elevated)
    {
        _ctx = ctx;
        _settings = settings;
        _elevated = elevated;
    }

    public override string Id => "chrome-ai";
    public override string Category => Categories.Storage;
    public override string Title => L.T("Chromes lokala AI-modell", "Chrome's local AI model");
    public override bool CanAutoFix => true;

    private const long Present = 100L * 1024 * 1024;

    private static string Explanation => L.T(
        "Chrome kan ladda ner en AI-modell på flera GB till datorn. Den används för vissa AI-funktioner i webbläsaren. Den är inte farlig, men tar plats. Tar man bara bort filerna laddar Chrome ner dem igen – därför används Googles egen inställning.",
        "Chrome can download an AI model of several GB to the PC. It is used for some AI features in the browser. It is not dangerous, but takes up space. If you only delete the files, Chrome downloads them again – so Google's own setting is used.");

    private string? UserData => _ctx.Env("LOCALAPPDATA") is { } l ? Path.Combine(l, @"Google\Chrome\User Data") : null;
    private int? Policy() => _ctx.Registry.GetValue(RegHive.LocalMachine, ChromeAiPolicy.Key, ChromeAiPolicy.Value) is int i ? i : null;
    private bool Ours() => _ctx.Registry.GetValue(RegHive.LocalMachine, ChromeAiPolicy.MarkerKey, ChromeAiPolicy.Marker) is not null;
    private long ModelBytes(CancellationToken ct) => _ctx.Files.GetDirectorySize(Path.Combine(UserData!, "OptGuideOnDeviceModel"), ct).Bytes;

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        if (UserData is null || !_ctx.Files.DirectoryExists(UserData)) return Task.FromResult(NotApplicable(L.T("Chrome är inte installerat.", "Chrome is not installed.")));
        var bytes = ModelBytes(ct);
        var measured = bytes >= Present ? TempFilesCheck.Format(bytes) : L.T("Inte nedladdad", "Not downloaded");
        if (Policy() is { } p)
        {
            return Task.FromResult(Ok(p != 1 ? L.T("Styrs av en policy på datorn.", "Controlled by a policy on the PC.")
                : bytes >= Present ? L.T("Avstängd. Chrome tar bort modellen nästa gång webbläsaren startas om.", "Turned off. Chrome removes the model the next time the browser restarts.")
                : L.T("Avstängd. Chrome laddar inte ner modellen.", "Turned off. Chrome does not download the model."), Explanation, measured));
        }
        if (bytes < Present) return Task.FromResult(Ok(L.T("Modellen finns inte på datorn.", "The model is not on the PC."), Explanation, measured));
        if (_settings().KeepChromeAi) return Task.FromResult(Ok(L.T($"Du har valt att behålla modellen ({measured}).", $"You have chosen to keep the model ({measured})."), Explanation, measured));
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
            L.T($"Modellen tar {measured}. Välj om du vill behålla eller ta bort den.", $"The model takes {measured}. Choose whether to keep or remove it."), Explanation, measured, null,
            [
                L.T("Öppna \"Fixa automatiskt\" och välj Behåll eller Förhandsgranska.", "Open \"Fix automatically\" and choose Keep or Preview."),
                L.T("Vill du göra det själv: Chrome → Inställningar → System → stäng av AI på enheten.", "To do it yourself: Chrome → Settings → System → turn off On-device AI."),
            ]));
    }

    public override Task<FixPreview?> PreviewFixAsync(CancellationToken ct = default)
    {
        if (UserData is null || !_ctx.Files.DirectoryExists(UserData) || Policy() is not null) return Task.FromResult<FixPreview?>(null);
        var bytes = ModelBytes(ct);
        return Task.FromResult<FixPreview?>(new FixPreview(Id, Title,
            [new(Title, bytes >= Present ? TempFilesCheck.Format(bytes) : L.T("Får laddas ner", "May be downloaded"), L.T("Tas bort av Chrome och laddas inte ner igen", "Removed by Chrome and not downloaded again"))],
            L.T("Chrome kan visa \"Hanteras av din organisation\", och AI-funktioner som behöver modellen slutar fungera. Ångrar du får Chrome ladda ner modellen igen.",
                "Chrome may show \"Managed by your organization\", and AI features that need the model stop working. If you undo, Chrome may download the model again."), RequiresAdmin: true));
    }

    public override async Task<ChangeRecord> FixAsync(FixContext context, CancellationToken ct = default)
    {
        await RunAsync("chrome-ai-off", ct).ConfigureAwait(false);
        return new ChangeRecord { CheckId = Id, Title = Title, OriginalValue = "{}", NewValue = "{}" }
            .Describe(() => L.T("Chromes lokala AI-modell: tillåten → avstängd. Starta om Chrome så tar den bort filerna.", "Chrome's local AI model: allowed → turned off. Restart Chrome and it removes the files."));
    }

    public override Task UndoAsync(ChangeRecord record, FixContext context, CancellationToken ct = default) =>
        Ours() ? RunAsync("chrome-ai-restore", ct) : Task.CompletedTask;

    private async Task RunAsync(string command, CancellationToken ct)
    {
        var (outcome, result) = await _elevated.RunAsync(command, Guid.NewGuid(), ct).ConfigureAwait(false);
        if (outcome == ElevationOutcome.Success) return;
        throw new FixException(outcome == ElevationOutcome.Cancelled
            ? L.T("Administratörsgodkännandet avbröts. Inget ändrades.", "The administrator approval was cancelled. Nothing was changed.")
            : L.T("Inställningen kunde inte ändras. ", "The setting could not be changed. ") + result?.Message);
    }
}
