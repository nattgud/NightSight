using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Serilog;
using NightSight.Core.Models;
using NightSight.Core.Storage;

namespace NightSight.Core.Fixes;

public sealed class ElevatedResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public int Files { get; set; }
    public long Bytes { get; set; }
    public long SizeBefore { get; set; }
    public long SizeAfter { get; set; }
}

public enum ElevationOutcome { Success, Cancelled, Failed }

public interface IElevatedRunner
{
    Task<(ElevationOutcome Outcome, ElevatedResult? Result)> RunAsync(string command, Guid operationId, CancellationToken ct);
}

/// <summary>
/// Startar den minimala hjälpprocessen NightSight.Elevated.exe med UAC. Den tar bara emot ett fast kommando
/// och ett operations-ID (GUID) – aldrig sökvägar – och skriver resultatet i sin skyddade karantänmapp.
/// </summary>
public sealed class ElevatedRunner : IElevatedRunner
{
    public const string ExeName = "NightSight.Elevated.exe";

    public async Task<(ElevationOutcome, ElevatedResult?)> RunAsync(string command, Guid operationId, CancellationToken ct)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, ExeName);
        if (!File.Exists(exe)) return (ElevationOutcome.Failed, new ElevatedResult { Message = L.T("Hjälpprogrammet saknas i installationen.", "The helper program is missing from the installation.") });
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, $"{command} {operationId:D} {L.Current}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p is null) return (ElevationOutcome.Failed, null);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            var resultFile = Path.Combine(AppPaths.MachineQuarantineDir, operationId.ToString("D"), "result.json");
            ElevatedResult? result = null;
            if (File.Exists(resultFile))
            {
                result = JsonSerializer.Deserialize<ElevatedResult>(File.ReadAllText(resultFile), Json.Options);
            }
            return (p.ExitCode == 0 && result?.Success == true ? ElevationOutcome.Success : ElevationOutcome.Failed, result);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (ElevationOutcome.Cancelled, null); // användaren tackade nej i UAC
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Hjälpprocessen kunde inte köras");
            return (ElevationOutcome.Failed, null);
        }
    }
}

/// <summary>Fas 1: rensar %TEMP% och C:\Windows\Temp (filer äldre än 7 dagar som inte är låsta).</summary>
public sealed class TempFilesCheck : CheckBase
{
    private readonly IElevatedRunner _elevated;
    private readonly Func<string> _userTemp;
    private readonly string _windowsTemp;

    /// <summary>Under denna storlek visas inget fynd.</summary>
    public const long ThresholdBytes = 500L * 1024 * 1024;

    public TempFilesCheck(IElevatedRunner elevated, Func<string>? userTemp = null, string? windowsTemp = null)
    {
        _elevated = elevated;
        _userTemp = userTemp ?? (() => Path.GetTempPath());
        _windowsTemp = windowsTemp ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
    }

    public override string Id => "temp-files";
    public override string Category => Categories.Settings;
    public override string Title => L.T("Tillfälliga filer", "Temporary files");
    public override bool CanAutoFix => true;

    public sealed record Saved(Guid OperationId, string UserRoot, string UserQuarantine, bool MachineCleaned,
        long UserBefore, long UserAfter, long MachineBefore, long MachineAfter);

    private static string Explanation =>
        L.T("Program och Windows sparar tillfälliga filer som ofta blir kvar. De gör inte datorn långsammare i sig, men kan ta mycket plats. ", "Programs and Windows save temporary files that are often left behind. They do not slow the PC down by themselves, but can take a lot of space. ") +
        L.T("NightSight rensar bara filer som är äldre än 7 dagar och som inte används. Dina egna mappar, papperskorgen och spelens shader-cache rörs aldrig. ", "NightSight only cleans files older than 7 days that are not in use. Your own folders, the Recycle Bin and the games' shader cache are never touched. ") +
        L.T("Filerna sparas i 7 dagar så att du kan ångra rensningen.", "The files are kept for 7 days so you can undo the cleanup.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var user = TempCleaner.Estimate(_userTemp(), now, ct);
        var machine = TempCleaner.Estimate(_windowsTemp, now, ct);
        var total = user.Bytes + machine.Bytes;
        var measured = L.T($"{Format(total)} kan rensas", $"{Format(total)} can be cleaned") + (machine.Partial ? L.T(" (C:\\Windows\\Temp kan innehålla mer, kräver administratör)", " (C:\\Windows\\Temp may contain more, requires administrator)") : "");
        if (total < ThresholdBytes)
        {
            return Task.FromResult(Ok(L.T($"Bara {Format(total)} gamla tillfälliga filer.", $"Only {Format(total)} of old temporary files."), Explanation, measured));
        }
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
            L.T($"{Format(total)} gamla tillfälliga filer kan rensas.", $"{Format(total)} of old temporary files can be cleaned."), Explanation, measured, L.T("Under ", "Under ") + Format(ThresholdBytes), new[]
            {
                L.T("Klicka på \"Fixa automatiskt\". Windows frågar om lov (UAC) för att rensa C:\\Windows\\Temp.", "Click \"Fix automatically\". Windows asks for permission (UAC) to clean C:\\Windows\\Temp."),
                L.T("Vill du göra det själv: Inställningar → System → Lagring → Tillfälliga filer.", "To do it yourself: Settings → System → Storage → Temporary files."),
            }));
    }

    public override Task<FixPreview?> PreviewFixAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var user = TempCleaner.Estimate(_userTemp(), now, ct);
        var machine = TempCleaner.Estimate(_windowsTemp, now, ct);
        if (user.Files == 0 && machine.Files == 0 && !machine.Partial) return Task.FromResult<FixPreview?>(null);
        var items = new List<FixPreviewItem>
        {
            new(L.T("Din Temp-mapp (%TEMP%)", "Your Temp folder (%TEMP%)"), L.T($"{user.Files} filer, {Format(user.Bytes)}", $"{user.Files} files, {Format(user.Bytes)}"), L.T("Flyttas till karantän i 7 dagar", "Moved to quarantine for 7 days")),
            new("C:\\Windows\\Temp", machine.Partial ? L.T("Kräver administratör", "Requires administrator") : L.T($"{machine.Files} filer, {Format(machine.Bytes)}", $"{machine.Files} files, {Format(machine.Bytes)}"), L.T("Flyttas till karantän i 7 dagar", "Moved to quarantine for 7 days")),
        };
        return Task.FromResult<FixPreview?>(new FixPreview(Id, Title, items, L.T("Endast filer äldre än 7 dagar som inte används.", "Only files older than 7 days that are not in use."), RequiresAdmin: true));
    }

    public override async Task<ChangeRecord> FixAsync(FixContext context, CancellationToken ct = default)
    {
        var opId = Guid.NewGuid();
        var userRoot = _userTemp();
        var quarantine = Path.Combine(AppPaths.UserQuarantineDir, opId.ToString("D"));
        context.Progress?.Report(L.T("Rensar din Temp-mapp…", "Cleaning your Temp folder…"));
        var manifest = await Task.Run(() => TempCleaner.MoveToQuarantine(userRoot, quarantine, DateTime.UtcNow, ct), ct).ConfigureAwait(false);

        context.Progress?.Report(L.T("Väntar på godkännande för C:\\Windows\\Temp…", "Waiting for approval for C:\\Windows\\Temp…"));
        var (outcome, machine) = await _elevated.RunAsync("clean-windows-temp", opId, ct).ConfigureAwait(false);
        var machineCleaned = outcome == ElevationOutcome.Success && machine is not null;

        var saved = new Saved(opId, userRoot, quarantine, machineCleaned, manifest.SizeBefore, manifest.SizeAfter,
            machine?.SizeBefore ?? 0, machine?.SizeAfter ?? 0);
        var freed = manifest.Bytes + (machineCleaned ? machine!.Bytes : 0);
        string Describe()
        {
            var desc = L.T($"Temp-filer: {Format(manifest.SizeBefore)} → {Format(manifest.SizeAfter)} (din Temp-mapp)", $"Temp files: {Format(manifest.SizeBefore)} → {Format(manifest.SizeAfter)} (your Temp folder)");
            if (machineCleaned) desc += $", {Format(machine!.SizeBefore)} → {Format(machine.SizeAfter)} (C:\\Windows\\Temp)";
            return desc + L.T($". Frigör {Format(freed)} när karantänen töms om 7 dagar.", $". Frees {Format(freed)} when the quarantine is emptied in 7 days.");
        }
        string? Message() => outcome switch
        {
            ElevationOutcome.Cancelled => L.T("C:\\Windows\\Temp rensades inte eftersom administratörsgodkännandet avbröts.", "C:\\Windows\\Temp was not cleaned because the administrator approval was cancelled."),
            ElevationOutcome.Failed => L.T("C:\\Windows\\Temp kunde inte rensas. ", "C:\\Windows\\Temp could not be cleaned. ") + (machine?.Message ?? ""),
            _ => null,
        };
        var record = new ChangeRecord
        {
            CheckId = Id,
            Title = Title,
            OriginalValue = JsonSerializer.Serialize(saved, Json.Options),
            NewValue = JsonSerializer.Serialize(new { freed }, Json.Options),
            UndoExpires = DateTimeOffset.Now.Add(TempCleaner.KeepQuarantine),
        }.Describe(Describe);
        if (Message() is not null) record.SetMessage(() => Message()!);
        return record;
    }

    public override async Task UndoAsync(ChangeRecord record, FixContext context, CancellationToken ct = default)
    {
        var saved = JsonSerializer.Deserialize<Saved>(record.OriginalValue, Json.Options) ?? throw new FixException(L.T("Ursprungsvärdet saknas.", "The original value is missing."));
        var expectedQuarantine = Path.Combine(AppPaths.UserQuarantineDir, saved.OperationId.ToString("D"));
        if (!string.Equals(Path.GetFullPath(saved.UserQuarantine), Path.GetFullPath(expectedQuarantine), StringComparison.OrdinalIgnoreCase))
        {
            throw new FixException(L.T("Karantänens sökväg stämmer inte. Ångra avbröts.", "The quarantine path does not match. Undo was cancelled."));
        }
        if (Directory.Exists(saved.UserQuarantine))
        {
            TempCleaner.Restore(saved.UserQuarantine, saved.UserRoot);
            TempCleaner.Purge(saved.UserQuarantine);
        }
        if (saved.MachineCleaned)
        {
            var (outcome, result) = await _elevated.RunAsync("restore-windows-temp", saved.OperationId, ct).ConfigureAwait(false);
            if (outcome != ElevationOutcome.Success)
            {
                throw new FixException(outcome == ElevationOutcome.Cancelled
                    ? L.T("Din Temp-mapp återställdes, men C:\\Windows\\Temp kräver administratörsgodkännande. Försök igen.", "Your Temp folder was restored, but C:\\Windows\\Temp requires administrator approval. Try again.")
                    : L.T("Din Temp-mapp återställdes, men C:\\Windows\\Temp kunde inte återställas. ", "Your Temp folder was restored, but C:\\Windows\\Temp could not be restored. ") + result?.Message);
            }
        }
    }

    /// <summary>Tar bort karantäner vars ångra-tid har gått ut. Körs vid start.</summary>
    public static void PurgeExpired(ChangeHistory history)
    {
        foreach (var r in history.Changes.Where(c => c.CheckId == "temp-files" && c.State == ChangeState.Applied && c.UndoExpires <= DateTimeOffset.Now))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<Saved>(r.OriginalValue, Json.Options);
                if (saved is null) continue;
                TempCleaner.Purge(Path.Combine(AppPaths.UserQuarantineDir, saved.OperationId.ToString("D")));
                if (saved.MachineCleaned)
                {
                    // Användaren har borttagningsrätt i den skyddade karantänen.
                    TempCleaner.Purge(Path.Combine(AppPaths.MachineQuarantineDir, saved.OperationId.ToString("D")));
                }
                r.State = ChangeState.Expired;
                r.SetMessage(() => L.T("Karantänen tömdes efter 7 dagar. Ändringen kan inte längre ångras.", "The quarantine was emptied after 7 days. The change can no longer be undone."));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Kunde inte tömma karantän {Id}", r.Id);
            }
        }
    }

    public static string Format(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} kB",
        _ => $"{bytes} byte",
    };
}
