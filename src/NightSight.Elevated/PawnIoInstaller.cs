using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;
using Serilog;
using NightSight.Core;
using NightSight.Core.Fixes;
using NightSight.Core.Monitoring;

namespace NightSight.Elevated;

/// <summary>
/// Installerar och tar bort drivrutinen PawnIO. Filen hämtas från en fast adress till en mapp där vanliga
/// program inte kan skriva, och körs bara om kontrollsumman stämmer exakt.
/// </summary>
internal static class PawnIoInstaller
{
    private const int NeedsRestart = 3010;

    /// <summary>Returnerar true om Windows behöver startas om.</summary>
    public static bool Install(string protectedDir)
    {
        if (PawnIo.InstalledVersion() is { } existing)
        {
            // Någon annans drivrutin används som den är och tas aldrig bort av NightSight.
            if (existing.Major < 2) throw new HelperException(L.T("En äldre version av drivrutinen PawnIO finns redan. Uppdatera programmet som använder den (t.ex. FanControl) och försök igen.", "An older version of the PawnIO driver is already installed. Update the program that uses it (e.g. FanControl) and try again."));
            return false;
        }

        // PawnIO 2.1 kunde krascha på Windows 10 före version 2004. Det är rättat i 2.2, men där tar vi ingen risk.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            throw new HelperException(L.T("Din Windows-version är för gammal för drivrutinen. Uppdatera Windows och försök igen.", "Your Windows version is too old for the driver. Update Windows and try again."));
        }

        var file = Path.Combine(protectedDir, "PawnIO_setup.exe");
        try
        {
            Download(file);
            int code;
            // Filen hålls öppen så att den inte kan bytas ut mellan kontrollen och starten.
            using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (Convert.ToHexString(SHA256.HashData(locked)) != PawnIo.Sha256)
                {
                    throw new HelperException(L.T("Drivrutinen stämmer inte med den godkända versionen och installerades inte.", "The driver does not match the approved version and was not installed."));
                }
                code = Run(file, "-install -silent");
            }
            Log.Information("PawnIO installerades med kod {Code}", code);
            if (PawnIo.InstalledVersion() is not null)
            {
                // Markeras även vid en avbruten installation, så att "ta bort" kan städa.
                using var machine = Machine();
                using var marker = machine.CreateSubKey(ChromeAiPolicy.MarkerKey);
                marker.SetValue(PawnIo.Marker, 1, RegistryValueKind.DWord);
                if (code is 0 or NeedsRestart) return code == NeedsRestart;
            }
            using (var hklm = Machine())
            using (var service = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"))
            {
                // Nyligen borttagen: Windows raderar den gamla tjänsten först vid omstart.
                if (service?.GetValue("DeleteFlag") is 1)
                {
                    throw new HelperException(L.T("Drivrutinen togs nyligen bort. Starta om datorn och försök igen.", "The driver was recently removed. Restart the PC and try again."));
                }
            }
            throw new HelperException(L.T("Windows tillät inte att drivrutinen installerades. Det händer till exempel på datorer som styrs av ett företag eller en skola.", "Windows did not allow the driver to be installed. This happens for example on PCs managed by a company or school."));
        }
        finally
        {
            try { File.Delete(file); } catch { /* ligger i skyddad mapp */ }
        }
    }

    /// <summary>Tar bara bort drivrutinen om NightSight installerade den.</summary>
    public static void Remove()
    {
        using var machine = Machine();
        using var marker = machine.OpenSubKey(ChromeAiPolicy.MarkerKey, true);
        if (marker?.GetValue(PawnIo.Marker) is null) return;
        if (PawnIo.InstalledVersion() is not null)
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO");
            var exe = new[] { "uninstall.exe", "PawnIO_setup.exe" }.Select(x => Path.Combine(dir, x)).FirstOrDefault(File.Exists);
            var code = exe is null ? -1 : Run(exe, "-uninstall -silent");
            Log.Information("PawnIO avinstallerades med kod {Code}", code);
            if (code is not (0 or NeedsRestart))
            {
                throw new HelperException(L.T("Läsningen är avstängd, men drivrutinen PawnIO kunde inte tas bort. Ta bort den i Windows under Installerade appar.", "The reading is turned off, but the PawnIO driver could not be removed. Remove it in Windows under Installed apps."));
            }
        }
        RemovePackage(machine);
        marker.DeleteValue(PawnIo.Marker, false);
    }

    /// <summary>
    /// PawnIO:s avinstallation lämnar med avsikt den inaktiva drivrutinsfilen kvar i Windows. Här tas även den bort.
    /// Paketets namn (oemNN.inf) läses från PawnIO:s egen tjänst, så att ingen annan drivrutin kan träffas.
    /// </summary>
    private static void RemovePackage(RegistryKey machine)
    {
        try
        {
            string[] owners;
            using (var service = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"))
            {
                owners = service?.GetValue("Owners") as string[] ?? [];
            }
            foreach (var inf in owners.Where(PawnIo.IsDriverPackageName))
            {
                var code = Run(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), $"/delete-driver {inf} /uninstall");
                Log.Information("Drivrutinspaketet {Inf} togs bort med kod {Code}", inf, code);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Det vilande drivrutinspaketet kunde inte tas bort"); // ofarligt, Windows laddar det inte
        }
    }

    private static RegistryKey Machine() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    private static void Download(string file)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = 20 * 1024 * 1024 };
            File.WriteAllBytes(file, http.GetByteArrayAsync(PawnIo.Url).GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Warning(ex, "PawnIO kunde inte hämtas");
            throw new HelperException(L.T("Drivrutinen kunde inte hämtas. Kontrollera internetanslutningen och försök igen.", "The driver could not be downloaded. Check the internet connection and try again."));
        }
    }

    private static int Run(string exe, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory })!;
        return p.WaitForExit(180_000) ? p.ExitCode : -1;
    }
}

/// <summary>Ett fel med en text som kan visas för användaren.</summary>
internal sealed class HelperException(string message) : Exception(message);
