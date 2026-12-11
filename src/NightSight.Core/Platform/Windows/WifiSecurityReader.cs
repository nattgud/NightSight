using System.Runtime.InteropServices;
using System.Xml.Linq;
using Serilog;

namespace NightSight.Core.Platform.Windows;

/// <summary>Krypteringen på det anslutna och de sparade trådlösa nätverken. Lösenord läses aldrig.</summary>
internal static class WifiSecurityReader
{
    public static WifiSecurityInfo Read()
    {
        WifiNetwork? current = null;
        var saved = new List<WifiNetwork>();
        var handle = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out handle) != 0) return new(null, saved);
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out var list) != 0) return new(null, saved);
            try
            {
                var n = Marshal.ReadInt32(list);
                for (var i = 0; i < n; i++)
                {
                    var item = list + 8 + i * 532;
                    var guid = Marshal.PtrToStructure<Guid>(item);
                    if (Marshal.ReadInt32(item, 16 + 512) == 1) current ??= Current(handle, guid);
                    ReadProfiles(handle, guid, saved);
                }
            }
            finally
            {
                WlanFreeMemory(list);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Wi-Fi-krypteringen kunde inte läsas");
        }
        finally
        {
            if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
        }
        return new(current, saved.DistinctBy(w => w.Name).ToList());
    }

    private static WifiNetwork? Current(IntPtr handle, Guid guid)
    {
        if (WlanQueryInterface(handle, ref guid, 7, IntPtr.Zero, out _, out var p, out _) != 0) return null; // t.ex. platsbehörighet saknas
        try
        {
            var name = Marshal.PtrToStringUni(p + 8, 256).Split('\0')[0];
            return new WifiNetwork(name, FromCodes(Marshal.ReadInt32(p, 596), Marshal.ReadInt32(p, 600)), true);
        }
        finally
        {
            WlanFreeMemory(p);
        }
    }

    private static void ReadProfiles(IntPtr handle, Guid guid, List<WifiNetwork> saved)
    {
        if (WlanGetProfileList(handle, ref guid, IntPtr.Zero, out var list) != 0) return;
        try
        {
            var n = Marshal.ReadInt32(list);
            for (var i = 0; i < n; i++)
            {
                var name = Marshal.PtrToStringUni(list + 8 + i * 516, 256).Split('\0')[0];
                var flags = 0;
                if (WlanGetProfile(handle, ref guid, name, IntPtr.Zero, out var xml, ref flags, IntPtr.Zero) != 0) continue;
                try
                {
                    if (FromProfile(name, Marshal.PtrToStringUni(xml) ?? "") is { } w) saved.Add(w);
                }
                finally
                {
                    WlanFreeMemory(xml);
                }
            }
        }
        finally
        {
            WlanFreeMemory(list);
        }
    }

    internal static WifiNetwork? FromProfile(string name, string xml)
    {
        try
        {
            var all = XDocument.Parse(xml).Descendants().ToList();
            string Value(string tag) => all.FirstOrDefault(e => e.Name.LocalName == tag)?.Value.Trim() ?? "";
            var auth = Value("authentication").ToUpperInvariant();
            var enc = Value("encryption").ToUpperInvariant();
            var kind = enc == "WEP" ? WifiEncryption.Wep
                : auth is "WPA" or "WPAPSK" || enc == "TKIP" ? WifiEncryption.OldWpa
                : auth == "OPEN" && enc == "NONE" ? WifiEncryption.Open
                : auth.StartsWith("WPA2", StringComparison.Ordinal) || auth.StartsWith("WPA3", StringComparison.Ordinal) || auth == "OWE" ? WifiEncryption.Good
                : WifiEncryption.Unknown;
            return new WifiNetwork(name, kind, Value("connectionMode") == "auto");
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>DOT11_AUTH_ALGORITHM och DOT11_CIPHER_ALGORITHM.</summary>
    internal static WifiEncryption FromCodes(int auth, int cipher) => cipher switch
    {
        1 or 5 or 0x101 => WifiEncryption.Wep,
        2 => WifiEncryption.OldWpa,
        _ => auth switch
        {
            1 => cipher == 0 ? WifiEncryption.Open : WifiEncryption.Unknown,
            2 => WifiEncryption.Wep,
            3 or 4 => WifiEncryption.OldWpa,
            >= 6 and <= 11 => WifiEncryption.Good,
            _ => WifiEncryption.Unknown,
        },
    };

    [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanQueryInterface(IntPtr handle, ref Guid guid, int opCode, IntPtr reserved, out int size, out IntPtr data, out int type);
    [DllImport("wlanapi.dll")] private static extern int WlanGetProfileList(IntPtr handle, ref Guid guid, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)] private static extern int WlanGetProfile(IntPtr handle, ref Guid guid, string name, IntPtr reserved, out IntPtr xml, ref int flags, IntPtr access);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
}
