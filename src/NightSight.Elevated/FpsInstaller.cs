using System.Diagnostics;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using NightSight.Core;
using NightSight.Core.Monitoring;

namespace NightSight.Elevated;

/// <summary>
/// Installerar eller tar bort FPS-mätaren. Mätaren kopieras till %ProgramFiles%\NightSight (bara administratörer
/// kan skriva där), så att den schemalagda uppgiften aldrig startar en fil som ett vanligt program kan byta ut.
/// </summary>
internal static class FpsInstaller
{
    public static void Install()
    {
        var source = Path.Combine(AppContext.BaseDirectory, FpsHelper.ExeName);
        if (!File.Exists(source)) throw new FileNotFoundException(L.T("FPS-mätaren saknas", "The FPS meter is missing"), source);

        var dir = FpsHelper.InstallDir;
        if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(L.T("Installationsmappen är en kopplingspunkt", "The installation folder is a junction"));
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
        sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(sec);

        StopRunning();
        var target = FpsHelper.InstalledExe;
        var temp = target + ".new";
        File.Copy(source, temp, true);
        File.Move(temp, target, true);

        // Uppgiften skapas från en XML-fil i den skyddade mappen, så att ingen annan process hinner ändra den.
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var xmlPath = Path.Combine(dir, "task.xml");
        File.WriteAllText(xmlPath, TaskXml(sid, target), System.Text.Encoding.Unicode);
        try
        {
            var code = Schtasks($"/create /tn \"{FpsHelper.TaskName}\" /xml \"{xmlPath}\" /f");
            if (code != 0) throw new InvalidOperationException($"schtasks /create: {code}");
        }
        finally
        {
            File.Delete(xmlPath);
        }
    }

    public static void Remove()
    {
        Schtasks($"/delete /tn \"{FpsHelper.TaskName}\" /f");
        StopRunning();
        try
        {
            if (File.Exists(FpsHelper.InstalledExe)) File.Delete(FpsHelper.InstalledExe);
            if (Directory.Exists(FpsHelper.InstallDir) && !Directory.EnumerateFileSystemEntries(FpsHelper.InstallDir).Any())
            {
                Directory.Delete(FpsHelper.InstallDir);
            }
        }
        catch
        {
            // Filen tas bort vid nästa försök; uppgiften är redan borta så den startas aldrig.
        }
    }

    private static void StopRunning()
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(FpsHelper.ExeName)))
        {
            using (p)
            {
                try
                {
                    if (string.Equals(p.MainModule?.FileName, FpsHelper.InstalledExe, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch
                {
                    // Kunde inte stoppas – kopieringen misslyckas då och rapporteras.
                }
            }
        }
    }

    private static int Schtasks(string args)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit(15_000);
        return p.ExitCode;
    }

    /// <summary>
    /// Ingen utlösare: uppgiften startas bara av NightSight. Körs som den inloggade användaren med högsta behörighet,
    /// lägre prioritet, högst 6 timmar, och bara en instans åt gången.
    /// </summary>
    private static string TaskXml(string sid, string exe) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>{L.T("NightSight: mäter bilder per sekund i spel. Startas bara av NightSight.", "NightSight: measures frames per second in games. Only started by NightSight.")}</Description>
          </RegistrationInfo>
          <Principals>
            <Principal id="Author">
              <UserId>{SecurityElement.Escape(sid)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>false</StartWhenAvailable>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>true</Hidden>
            <ExecutionTimeLimit>PT6H</ExecutionTimeLimit>
            <Priority>7</Priority>
            <IdleSettings>
              <StopOnIdleEnd>false</StopOnIdleEnd>
              <RestartOnIdle>false</RestartOnIdle>
            </IdleSettings>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{SecurityElement.Escape(exe)}</Command>
            </Exec>
          </Actions>
        </Task>
        """;
}
