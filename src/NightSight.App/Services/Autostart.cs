using NightSight.Core;
using Microsoft.Win32;
using Serilog;

namespace NightSight.App.Services;

/// <summary>Start med Windows via HKCU\...\Run (ingen administratör behövs).</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NightSight";
    public const string MinimizedArg = "--minimized";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        catch
        {
            return false;
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (enabled)
            {
                var exe = Environment.ProcessPath ?? throw new InvalidOperationException(L.T("Programmets sökväg är okänd", "The program path is unknown"));
                key.SetValue(ValueName, $"\"{exe}\" {MinimizedArg}", RegistryValueKind.String);
            }
            else if (key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName, false);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Kunde inte ändra autostart");
            throw new InvalidOperationException(L.T("Kunde inte ändra inställningen för start med Windows.", "Could not change the setting for starting with Windows."), ex);
        }
    }

    /// <summary>Tar bort autostart (vid avinstallation). Kastar aldrig.</summary>
    public static void Remove()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            key?.DeleteValue(ValueName, false);
        }
        catch
        {
            // avinstallationen får inte stoppas av detta
        }
    }
}
