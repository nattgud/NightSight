using System.Diagnostics;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using NightSight.Core;
using NightSight.Core.Monitoring;

namespace NightSight.Elevated;

/// <summary>
/// Installerar eller tar bort ett hjälpprogram (FPS-mätaren eller sensorläsaren). Det kopieras till %ProgramFiles%\NightSight (bara administratörer
/// kan skriva där), så att den schemalagda uppgiften aldrig startar en fil som ett vanligt program kan byta ut.
/// </summary>
internal sealed record HelperInstaller(string ExeName, string TaskName, string Description)
{
    // Egenskaper (inte fält), så att språket hinner väljas först.
    public static HelperInstaller Fps => new(FpsHelper.ExeName, FpsHelper.TaskName,
        L.T("NightSight: mäter bilder per sekund i spel. Startas bara av NightSight.", "NightSight: measures frames per second in games. Only started by NightSight."));

    public static HelperInstaller Sensors => new(SensorsHelper.ExeName, SensorsHelper.TaskName,
        L.T("NightSight: läser datorns sensorer. Startas bara av NightSight.", "NightSight: reads the PC's sensors. Only started by NightSight."));

    private string InstalledExe => Path.Combine(FpsHelper.InstallDir, ExeName);

    public void Install()
    {
        var source = Path.Combine(AppContext.BaseDirectory, ExeName);
        if (!File.Exists(source)) throw new FileNotFoundException(L.T("Hjälpprogrammet saknas", "The helper program is missing"), source);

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
        var target = InstalledExe;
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
            var code = Schtasks($"/create /tn \"{TaskName}\" /xml \"{xmlPath}\" /f");
            if (code != 0) throw new InvalidOperationException($"schtasks /create: {code}");
        }
        finally
        {
            File.Delete(xmlPath);
        }
    }

    public void Remove()
    {
        Schtasks($"/delete /tn \"{TaskName}\" /f");
        StopRunning();
        try
        {
            if (File.Exists(InstalledExe)) File.Delete(InstalledExe);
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

    private void StopRunning()
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
        {
            using (p)
            {
                try
                {
                    if (string.Equals(p.MainModule?.FileName, InstalledExe, StringComparison.OrdinalIgnoreCase))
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
    private string TaskXml(string sid, string exe) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>{SecurityElement.Escape(Description)}</Description>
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
