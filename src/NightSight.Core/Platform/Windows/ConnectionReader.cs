using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace NightSight.Core.Platform.Windows;

/// <summary>Vilka DNS-servrar som används och vilka program som är anslutna just nu. Läser bara Windows egna tabeller.</summary>
internal static class ConnectionReader
{
    public static IReadOnlyList<DnsServer> Dns(IRegistry registry)
    {
        var list = new List<DnsServer>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var ip = ni.GetIPProperties();
                if (ip.GatewayAddresses.Count == 0) continue;
                var manual = new[] { "Tcpip", "Tcpip6" }
                    .Select(s => registry.GetValue(RegHive.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{s}\Parameters\Interfaces\{ni.Id}", "NameServer") as string ?? "")
                    .SelectMany(s => s.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                list.AddRange(ip.DnsAddresses.Select(a => new DnsServer(a, ni.Name, manual.Contains(a.ToString()))));
            }
            catch (NetworkInformationException)
            {
                // gränssnitt kan försvinna under uppräkning
            }
        }
        return list;
    }

    public static IReadOnlyList<TcpConnection> Tcp()
    {
        var list = new List<TcpConnection>();
        Read(2, 24, p => Add(p, 0, 12, 4, 16, 20));
        Read(23, 56, p => Add(p, 48, 24, 16, 44, 52));
        return list;

        void Add(IntPtr row, int state, int address, int length, int port, int pid)
        {
            if (Marshal.ReadInt32(row, state) is not (3 or 5)) return; // ansluter eller ansluten
            var b = new byte[length];
            Marshal.Copy(row + address, b, 0, length);
            list.Add(new TcpConnection(Marshal.ReadInt32(row, pid), new IPAddress(b), Marshal.ReadByte(row, port) << 8 | Marshal.ReadByte(row, port + 1)));
        }
    }

    private static void Read(int family, int rowSize, Action<IntPtr> row)
    {
        var size = 64 * 1024;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var rc = GetExtendedTcpTable(buf, ref size, false, family, 4 /* TCP_TABLE_OWNER_PID_CONNECTIONS */, 0);
                if (rc == 122) { size += 16 * 1024; continue; } // för liten buffert
                if (rc != 0) return;
                var n = Marshal.ReadInt32(buf);
                for (var i = 0; i < n; i++) row(buf + 4 + i * rowSize);
                return;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, int reserved);
}
