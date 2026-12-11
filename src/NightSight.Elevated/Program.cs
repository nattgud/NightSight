using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Serilog;
using NightSight.Core;
using NightSight.Core.Fixes;
using NightSight.Core.Storage;

namespace NightSight.Elevated;

/// <summary>
/// Minimal hjälpprocess som körs med administratörsbehörighet efter UAC-godkännande.
/// Den tar bara emot ett av några fasta kommandon, ett GUID och språket ("sv" eller "en"). Inga sökvägar eller andra argument accepteras.
///   clean-windows-temp   &lt;guid&gt;  – flyttar gamla, olåsta filer i C:\Windows\Temp till skyddad karantän
///   restore-windows-temp &lt;guid&gt;  – flyttar tillbaka dem
///   install-fps          &lt;guid&gt;  – installerar FPS-mätaren i %ProgramFiles%\NightSight och dess schemalagda uppgift
///   remove-fps           &lt;guid&gt;  – tar bort dem
///   chrome-ai-off        &lt;guid&gt;  – stänger av Chromes lokala AI-modell via Googles egen policy
///   chrome-ai-restore    &lt;guid&gt;  – tar bort policyn igen, om det var NightSight som satte den
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        AppLog.Configure("elevated");
        try
        {
            if (args.Length is < 2 or > 3 || !Guid.TryParseExact(args[1], "D", out var opId))
            {
                return 2;
            }
            if (args.Length == 3 && args[2] is not (L.Swedish or L.English)) return 2;
            L.Set(args.Length == 3 ? args[2] : L.Swedish);

            var windowsTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
            var root = EnsureSecureQuarantineRoot();
            var opDir = Path.Combine(root, opId.ToString("D"));

            switch (args[0])
            {
                case "clean-windows-temp":
                {
                    if (Directory.Exists(opDir)) return 3;
                    var manifest = TempCleaner.MoveToQuarantine(windowsTemp, opDir, DateTime.UtcNow);
                    WriteResult(opDir, new ElevatedResult
                    {
                        Success = true,
                        Files = manifest.Files.Count,
                        Bytes = manifest.Bytes,
                        SizeBefore = manifest.SizeBefore,
                        SizeAfter = manifest.SizeAfter,
                        Message = L.T($"{manifest.Files.Count} filer flyttades till karantän.", $"{manifest.Files.Count} files were moved to quarantine."),
                    });
                    return 0;
                }
                case "restore-windows-temp":
                {
                    if (!Directory.Exists(opDir)) return 4;
                    var (restored, skipped) = TempCleaner.Restore(opDir, windowsTemp);
                    WriteResult(opDir, new ElevatedResult
                    {
                        Success = true,
                        Files = restored,
                        Message = skipped > 0 ? L.T($"{restored} filer återställdes, {skipped} hoppades över.", $"{restored} files were restored, {skipped} were skipped.") : L.T($"{restored} filer återställdes.", $"{restored} files were restored."),
                    });
                    return 0;
                }
                case "install-fps":
                {
                    FpsInstaller.Install();
                    WriteResult(opDir, new ElevatedResult { Success = true, Message = L.T("FPS-mätningen är aktiverad.", "FPS measurement is enabled.") });
                    return 0;
                }
                case "remove-fps":
                {
                    FpsInstaller.Remove();
                    WriteResult(opDir, new ElevatedResult { Success = true, Message = L.T("FPS-mätningen är avstängd.", "FPS measurement is turned off.") });
                    return 0;
                }
                case "chrome-ai-off" or "chrome-ai-restore":
                {
                    using var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
                    if (args[0] == "chrome-ai-off") ChromeAiPolicy.Block(machine);
                    else ChromeAiPolicy.Restore(machine);
                    WriteResult(opDir, new ElevatedResult { Success = true, Message = L.T("Chromes inställning är ändrad.", "Chrome's setting has been changed.") });
                    return 0;
                }
                default:
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Hjälpprocessen misslyckades");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    private static void WriteResult(string opDir, ElevatedResult result)
    {
        Directory.CreateDirectory(opDir);
        File.WriteAllText(Path.Combine(opDir, "result.json"), JsonSerializer.Serialize(result, Json.Options));
    }

    /// <summary>
    /// Skapar %ProgramData%\NightSight\quarantine med skyddad behörighet: SYSTEM och administratörer har full
    /// kontroll, vanliga användare får bara läsa och ta bort (så att appen kan tömma karantänen efter 7 dagar).
    /// Om mappen redan finns återställs ägare och behörighet, och kopplingspunkter avvisas.
    /// </summary>
    private static string EnsureSecureQuarantineRoot()
    {
        var baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NightSight");
        var root = Path.Combine(baseDir, "quarantine");
        foreach (var dir in new[] { baseDir, root })
        {
            if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(L.T("Karantänmappen är en kopplingspunkt och används inte.", "The quarantine folder is a junction and is not used."));
            }
            var info = Directory.CreateDirectory(dir);
            var sec = new DirectorySecurity();
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.SetOwner(admins);
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(users,
                FileSystemRights.ReadAndExecute | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles,
                inherit, PropagationFlags.None, AccessControlType.Allow));
            info.SetAccessControl(sec);
        }
        return root;
    }
}
