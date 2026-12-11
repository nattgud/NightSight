using System.Diagnostics;
using Serilog;
using NightSight.Core;
using NightSight.App.Dialogs;
using NightSight.Core.Models;

namespace NightSight.App.Services;

/// <summary>
/// Öppnar genvägar. Bara mål som <see cref="Shortcut.IsAllowedTarget"/> godkänner startas,
/// och Windows-verktyg startas alltid från den fasta listan i <see cref="WindowsTools"/>.
/// </summary>
public static class ShortcutLauncher
{
    /// <summary>Genvägar inom NightSight ("nightsight:..."). Hanteras av huvudfönstrets vy-modell.</summary>
    public static event Action<string>? InternalRequested;

    public static void Open(string? target)
    {
        if (string.IsNullOrEmpty(target) || !Shortcut.IsAllowedTarget(target))
        {
            Log.Warning("Okänd genväg ignorerades: {Target}", target);
            return;
        }
        if (target.StartsWith("nightsight:", StringComparison.Ordinal))
        {
            InternalRequested?.Invoke(target["nightsight:".Length..]);
            return;
        }
        try
        {
            ProcessStartInfo psi;
            if (target.StartsWith("tool:", StringComparison.Ordinal))
            {
                var tool = WindowsTools.Find(target[5..])!;
                psi = tool.Args is null ? new ProcessStartInfo(tool.File) : new ProcessStartInfo(tool.File, tool.Args);
            }
            else if (target.StartsWith("app:", StringComparison.Ordinal))
            {
                // Installerade program startas via Windows applista – samma som att klicka i Start-menyn.
                var launch = VendorApps.Installed[target[4..]];
                psi = new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + launch);
            }
            else
            {
                psi = new ProcessStartInfo(Shortcut.WebAddress(target) ?? target);
            }
            psi.UseShellExecute = true;
            Process.Start(psi);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // Användaren tackade nej i UAC-rutan. Inget att visa.
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Genvägen {Target} kunde inte öppnas", target);
            DialogHost.Message(L.T("Kunde inte öppna", "Could not open"),
                L.T("Windows kunde inte öppna det här verktyget. Det kan saknas i din version av Windows.",
                    "Windows could not open this tool. It may be missing in your version of Windows."), MessageKind.Error);
        }
    }
}
