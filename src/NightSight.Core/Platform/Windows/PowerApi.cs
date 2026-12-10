using System.Runtime.InteropServices;
using Serilog;

namespace NightSight.Core.Platform.Windows;

public sealed class PowerApi : IPowerApi
{
    public Guid? GetActiveScheme()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0) return null;
            try { return Marshal.PtrToStructure<Guid>(ptr); }
            finally { LocalFree(ptr); }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "PowerGetActiveScheme misslyckades");
            return null;
        }
    }

    public IReadOnlyList<PowerScheme> GetSchemes()
    {
        var list = new List<PowerScheme>();
        try
        {
            var size = (uint)Marshal.SizeOf<Guid>();
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                for (uint i = 0; ; i++)
                {
                    var s = size;
                    if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ACCESS_SCHEME, i, buffer, ref s) != 0) break;
                    var guid = Marshal.PtrToStructure<Guid>(buffer);
                    list.Add(new PowerScheme(guid, ReadName(guid)));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "PowerEnumerate misslyckades");
        }
        return list;
    }

    private static string ReadName(Guid scheme)
    {
        uint size = 0;
        if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size) != 0 || size == 0) return scheme.ToString();
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return scheme.ToString();
            return Marshal.PtrToStringUni(buf) ?? scheme.ToString();
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    public bool SetActiveScheme(Guid scheme)
    {
        try
        {
            return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "PowerSetActiveScheme misslyckades");
            return false;
        }
    }

    public PowerStatus GetStatus()
    {
        Guid? overlay = null;
        try
        {
            if (PowerGetEffectiveOverlayScheme(out var g) == 0) overlay = g;
        }
        catch
        {
            // finns inte i äldre Windows
        }

        if (!GetSystemPowerStatus(out var s)) return new PowerStatus(true, false, false, null, overlay);
        var hasBattery = s.BatteryFlag != 128 && s.BatteryFlag != 255;
        return new PowerStatus(
            OnAc: s.ACLineStatus != 0,
            HasBattery: hasBattery,
            BatterySaverOn: s.SystemStatusFlag == 1,
            BatteryPercent: s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : null,
            OverlayScheme: overlay);
    }

    private const uint ACCESS_SCHEME = 16;

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupOfPowerSettingsGuid, uint accessFlags, uint index, IntPtr buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupOfPowerSettingsGuid, IntPtr powerSettingGuid, IntPtr buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
