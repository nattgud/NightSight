using NightSight.Core;
using System.Diagnostics;
using Serilog;
using NightSight.Core.Storage;

namespace NightSight.Updater;

public interface IRollbackPreparer
{
    /// <summary>Kopierar nuvarande version och startar vakten. Kastar <see cref="UpdateException"/> om det inte går.</summary>
    void Prepare(string fromVersion, string toVersion);
}

/// <summary>
/// Om en ny version inte startar korrekt inom 60 sekunder återställs den tidigare versionen.
///
/// Före installation kopieras programfilerna till %LOCALAPPDATA%\NightSightData\rollback\&lt;version&gt;\ och
/// en vakt startas från kopian. Vakten väntar tills den nya versionen har installerats och sedan på att den
/// skriver en "frisk"-markering. Kommer ingen markering återställs filerna och den gamla versionen startas.
/// </summary>
public sealed class RollbackGuard : IRollbackPreparer
{
    public const string WatchdogArg = "--rollback-watchdog";
    public const string RolledBackArg = "--rolled-back";
    public const string ExeName = "NightSight.App.exe";

    private readonly string _contentDir;

    public RollbackGuard(string contentDir) => _contentDir = contentDir;

    public static string HealthDir => Path.Combine(AppPaths.LocalDataDir, "health");

    public static string HealthMarker(string version) => Path.Combine(HealthDir, version + ".ok");

    /// <summary>Anropas av appen när den har startat färdigt.</summary>
    public static void MarkHealthy(string? version)
    {
        if (string.IsNullOrEmpty(version)) return;
        try
        {
            Directory.CreateDirectory(HealthDir);
            File.WriteAllText(HealthMarker(version), DateTimeOffset.Now.ToString("O"));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Kunde inte skriva startmarkering");
        }
    }

    /// <summary>Tar bort gamla återställningskopior när en uppdatering är helt klar.</summary>
    public static void CleanupOldCopies()
    {
        try
        {
            if (Directory.Exists(AppPaths.RollbackDir)) Directory.Delete(AppPaths.RollbackDir, true);
            if (Directory.Exists(HealthDir)) Directory.Delete(HealthDir, true);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Kunde inte städa återställningskopior");
        }
    }

    public void Prepare(string fromVersion, string toVersion)
    {
        try
        {
            CleanupOldCopies();
            var dest = Path.Combine(AppPaths.RollbackDir, fromVersion);
            CopyDirectory(_contentDir, dest);
            var exe = Path.Combine(dest, ExeName);
            if (!File.Exists(exe)) throw new FileNotFoundException(L.T("Programfilen saknas i kopian", "The program file is missing from the copy"), exe);

            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = dest,
            };
            psi.ArgumentList.Add(WatchdogArg);
            psi.ArgumentList.Add("--from");
            psi.ArgumentList.Add(fromVersion);
            psi.ArgumentList.Add("--to");
            psi.ArgumentList.Add(toVersion);
            psi.ArgumentList.Add("--parent");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add("--content-dir");
            psi.ArgumentList.Add(_contentDir);
            Process.Start(psi);
            Log.Information("Återställningsvakt startad för {From} → {To}", fromVersion, toVersion);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Kunde inte förbereda återställning");
            throw new UpdateException(L.T("Kunde inte spara en kopia av nuvarande version, så uppdateringen avbröts. Kontrollera att det finns ledigt diskutrymme.", "Could not save a copy of the current version, so the update was cancelled. Check that there is free disk space."), ex);
        }
    }

    internal static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var target = Path.Combine(dest, entry.Name);
            if (entry is DirectoryInfo d) CopyDirectory(d.FullName, target);
            else File.Copy(entry.FullName, target, true);
        }
    }

    // ---------------- vakten ----------------

    public sealed record WatchdogArgs(string From, string To, int ParentPid, string ContentDir);

    public static WatchdogArgs? ParseArgs(string[] args)
    {
        string? Get(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        var from = Get("--from");
        var to = Get("--to");
        var dir = Get("--content-dir");
        if (from is null || to is null || dir is null || !int.TryParse(Get("--parent"), out var pid)) return null;
        if (!AppVersion.TryParse(from, out _) || !AppVersion.TryParse(to, out _)) return null;
        return new WatchdogArgs(from, to, pid, dir);
    }

    /// <summary>Körs i en egen process från återställningskopian.</summary>
    public static int RunWatchdog(string[] args, Func<string, string?>? readInstalledVersion = null, TimeSpan? applyTimeout = null, TimeSpan? startupDeadline = null)
    {
        var a = ParseArgs(args);
        if (a is null) return 2;
        readInstalledVersion ??= InstalledVersion;
        var log = Log.ForContext("SourceContext", "Återställningsvakt");

        // 1. Vänta på att den gamla versionen avslutas.
        try
        {
            using var parent = Process.GetProcessById(a.ParentPid);
            parent.WaitForExit(TimeSpan.FromMinutes(10));
        }
        catch (ArgumentException)
        {
            // redan avslutad
        }

        // 2. Vänta på att Velopack har installerat den nya versionen.
        var deadline = DateTime.UtcNow + (applyTimeout ?? TimeSpan.FromMinutes(3));
        while (DateTime.UtcNow < deadline && !IsVersion(readInstalledVersion(a.ContentDir), a.To)) Thread.Sleep(1000);
        if (!IsVersion(readInstalledVersion(a.ContentDir), a.To))
        {
            log.Warning("Version {To} installerades aldrig – den gamla versionen finns kvar, ingen återställning behövs", a.To);
            return 0;
        }

        // 3. Ge den nya versionen 60 sekunder att starta och skriva sin markering.
        var marker = HealthMarker(a.To);
        var healthDeadline = DateTime.UtcNow + (startupDeadline ?? UpdaterConstants.StartupDeadline);
        while (DateTime.UtcNow < healthDeadline)
        {
            if (File.Exists(marker))
            {
                log.Information("Version {To} startade korrekt", a.To);
                return 0;
            }
            Thread.Sleep(1000);
        }

        // 4. Återställ.
        log.Error("Version {To} startade inte inom tidsgränsen – återställer {From}", a.To, a.From);
        try
        {
            Restore(a);
            var exe = Path.Combine(a.ContentDir, ExeName);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = a.ContentDir };
            psi.ArgumentList.Add(RolledBackArg);
            psi.ArgumentList.Add(a.To);
            Process.Start(psi);
            return 1;
        }
        catch (Exception ex)
        {
            log.Fatal(ex, "Återställningen misslyckades");
            return 3;
        }
    }

    private static void Restore(WatchdogArgs a)
    {
        var copy = Path.Combine(AppPaths.RollbackDir, a.From);
        if (!File.Exists(Path.Combine(copy, ExeName))) throw new DirectoryNotFoundException(L.T("Återställningskopian saknas: ", "The rollback copy is missing: ") + copy);
        var content = Path.GetFullPath(a.ContentDir);

        // Stäng den nya versionen om den hänger.
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                var path = p.MainModule?.FileName;
                if (path is not null && path.StartsWith(content, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(true);
                    p.WaitForExit(10_000);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Kunde inte stänga process {Pid}", p.Id);
            }
            finally
            {
                p.Dispose();
            }
        }

        // Byt ut programfilerna (med några försök om filer fortfarande är låsta).
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                foreach (var entry in new DirectoryInfo(content).EnumerateFileSystemInfos())
                {
                    if (entry is DirectoryInfo d && !d.Attributes.HasFlag(FileAttributes.ReparsePoint)) d.Delete(true);
                    else entry.Delete();
                }
                CopyDirectory(copy, content);
                return;
            }
            catch (Exception) when (attempt < 10)
            {
                Thread.Sleep(1000);
            }
        }
    }

    private static bool IsVersion(string? installed, string expected) =>
        AppVersion.TryParse(installed, out var v) && AppVersion.TryParse(expected, out var e) && v!.Equals(e!);

    /// <summary>Läser versionen ur den installerade programfilen.</summary>
    public static string? InstalledVersion(string contentDir)
    {
        try
        {
            var exe = Path.Combine(contentDir, ExeName);
            return File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).ProductVersion : null;
        }
        catch
        {
            return null;
        }
    }
}
