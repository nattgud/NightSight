using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Serilog;

namespace NightSight.Core.Platform.Windows;

public sealed class NetworkApi : INetworkApi
{
    /// <summary>Neutral server för belastning under bufferbloat-testet (samma operatör som 1.1.1.1).</summary>
    public const string LoadDownloadUrl = "https://speed.cloudflare.com/__down?bytes=25000000";
    public const string LoadUploadUrl = "https://speed.cloudflare.com/__up";

    private readonly IWmi _wmi;

    private readonly IRegistry _registry;

    public NetworkApi(IWmi wmi, IRegistry registry)
    {
        _wmi = wmi;
        _registry = registry;
    }

    public WifiSecurityInfo GetWifiSecurity() => WifiSecurityReader.Read();
    public IReadOnlyList<DnsServer> GetDnsServers() => ConnectionReader.Dns(_registry);
    public IReadOnlyList<TcpConnection> GetConnections() => ConnectionReader.Tcp();

    public IReadOnlyList<NetAdapter> GetActiveAdapters()
    {
        var list = new List<NetAdapter>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var desc = ni.Description ?? "";
                if (desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("VPN", StringComparison.OrdinalIgnoreCase) || desc.Contains("TAP-", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)) continue;
                var gw = ni.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any));
                list.Add(new NetAdapter(ni.Name, desc, ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, ni.Speed, gw));
            }
            catch
            {
                // gränssnitt kan försvinna under uppräkning
            }
        }
        return list;
    }

    public bool? IsGigabitCapable(NetAdapter adapter)
    {
        var rows = _wmi.Query("SELECT InterfaceDescription, ValidRegistryValues FROM MSFT_NetAdapterAdvancedPropertySettingData WHERE RegistryKeyword='*SpeedDuplex'", @"root\StandardCimv2");
        foreach (var r in rows)
        {
            if (!string.Equals(r.Str("InterfaceDescription"), adapter.Description, StringComparison.OrdinalIgnoreCase)) continue;
            var values = r.StrArray("ValidRegistryValues").Select(v => int.TryParse(v, out var i) ? i : -1).ToList();
            if (values.Count == 0) break;
            return values.Any(v => v >= 5);
        }
        return NameSuggestsGigabit(adapter.Description);
    }

    internal static bool? NameSuggestsGigabit(string description)
    {
        var d = description.ToUpperInvariant();
        string[] gigabit = { "GIGABIT", "GBE", "2.5G", "2.5 G", "5G ", "10G", "I210", "I211", "I219", "I225", "I226", "RTL8111", "RTL8125", "RTL8126", "KILLER E", "AQC", "AQUANTIA", "MARVELL", "1000" };
        if (gigabit.Any(d.Contains)) return true;
        if (d.Contains("FAST ETHERNET") || d.Contains("10/100 ") || d.Contains("RTL8139")) return false;
        return null;
    }

    public async Task<PingStats> PingAsync(string host, int count, TimeSpan interval, CancellationToken ct)
    {
        using var ping = new Ping();
        var times = new List<double>();
        var sent = 0;
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            sent++;
            try
            {
                var reply = await ping.SendPingAsync(host, 1000).ConfigureAwait(false);
                if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime);
            }
            catch (PingException)
            {
                // räknas som förlorat paket
            }
            await Task.Delay(interval, ct).ConfigureAwait(false);
        }
        return Stats(sent, times);
    }

    internal static PingStats Stats(int sent, IReadOnlyList<double> times)
    {
        if (times.Count == 0) return new PingStats(sent, 0, 0, 0, 0, 0);
        double jitter = 0;
        for (var i = 1; i < times.Count; i++) jitter += Math.Abs(times[i] - times[i - 1]);
        jitter = times.Count > 1 ? jitter / (times.Count - 1) : 0;
        return new PingStats(sent, times.Count, times.Average(), jitter, times.Min(), times.Max());
    }

    public async Task GenerateLoadAsync(bool upload, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NightSight-natverkstest");
        var payload = new byte[8 * 1024 * 1024];
        Random.Shared.NextBytes(payload);
        var tasks = Enumerable.Range(0, 4).Select(async _ =>
        {
            var buffer = new byte[81920];
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (upload)
                    {
                        using var content = new ByteArrayContent(payload);
                        using var resp = await http.PostAsync(LoadUploadUrl, content, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        using var resp = await http.GetAsync(LoadDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        while (await s.ReadAsync(buffer, ct).ConfigureAwait(false) > 0) { }
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "Belastningsström avbröts");
                    try { await Task.Delay(500, ct).ConfigureAwait(false); } catch { return; }
                }
            }
        }).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public WifiInfo? GetWifiInfo()
    {
        IntPtr handle = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out handle) != 0) return null;
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out var listPtr) != 0) return null;
            try
            {
                var count = Marshal.ReadInt32(listPtr, 0);
                for (var i = 0; i < count; i++)
                {
                    var itemPtr = listPtr + 8 + i * 532;
                    var guid = Marshal.PtrToStructure<Guid>(itemPtr);
                    var state = Marshal.ReadInt32(itemPtr, 16 + 512);
                    if (state != 1) continue; // wlan_interface_state_connected
                    return QueryConnection(handle, guid);
                }
            }
            finally
            {
                WlanFreeMemory(listPtr);
            }
        }
        catch (DllNotFoundException)
        {
            return null; // ingen WLAN-tjänst
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "WLAN-frågan misslyckades");
        }
        finally
        {
            if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
        }
        return null;
    }

    private static WifiInfo? QueryConnection(IntPtr handle, Guid guid)
    {
        var rc = WlanQueryInterface(handle, ref guid, 7, IntPtr.Zero, out _, out var p, out _);
        if (rc == 5) return WifiInfo.Denied; // ERROR_ACCESS_DENIED: platsbehörighet saknas
        if (rc != 0) return null;
        string? ssid;
        byte[] bssid = new byte[6];
        int phy, quality;
        uint rx, tx;
        try
        {
            var ssidLen = Math.Clamp(Marshal.ReadInt32(p, 520), 0, 32);
            var ssidBytes = new byte[ssidLen];
            Marshal.Copy(p + 524, ssidBytes, 0, ssidLen);
            ssid = System.Text.Encoding.UTF8.GetString(ssidBytes);
            Marshal.Copy(p + 560, bssid, 0, 6);
            phy = Marshal.ReadInt32(p, 568);
            quality = Marshal.ReadInt32(p, 576);
            rx = (uint)Marshal.ReadInt32(p, 580);
            tx = (uint)Marshal.ReadInt32(p, 584);
        }
        finally
        {
            WlanFreeMemory(p);
        }

        int? channel = null;
        if (WlanQueryInterface(handle, ref guid, 8, IntPtr.Zero, out _, out var cp, out _) == 0)
        {
            channel = Marshal.ReadInt32(cp);
            WlanFreeMemory(cp);
        }

        int? rssi = null;
        double? freq = null;
        if (WlanGetNetworkBssList(handle, ref guid, IntPtr.Zero, 3, false, IntPtr.Zero, out var bp) == 0)
        {
            try
            {
                var n = Marshal.ReadInt32(bp, 4);
                for (var i = 0; i < n; i++)
                {
                    var e = bp + 8 + i * 360;
                    var b = new byte[6];
                    Marshal.Copy(e + 40, b, 0, 6);
                    if (!b.AsSpan().SequenceEqual(bssid)) continue;
                    rssi = Marshal.ReadInt32(e, 56);
                    var khz = (uint)Marshal.ReadInt32(e, 92);
                    if (khz > 0) freq = khz / 1_000_000.0;
                    break;
                }
            }
            finally
            {
                WlanFreeMemory(bp);
            }
        }

        freq ??= BandFromChannel(channel, phy);
        return new WifiInfo(ssid, freq, quality, rssi, rx / 1000.0, tx / 1000.0, PhyName(phy));
    }

    internal static double? BandFromChannel(int? channel, int phy)
    {
        if (channel is null) return null;
        var c = channel.Value;
        var heOrNewer = phy >= 10;
        if (c is >= 1 and <= 14)
        {
            if (heOrNewer && (c - 1) % 4 == 0) return null; // kan vara 6 GHz
            return 2.4;
        }
        if (c is >= 32 and <= 177) return heOrNewer ? null : 5.0;
        return null;
    }

    private static string? PhyName(int phy) => phy switch
    {
        4 => "Wi-Fi 1/2 (802.11a/b)",
        5 => "802.11b",
        6 => "Wi-Fi 3 (802.11g)",
        7 => "Wi-Fi 4 (802.11n)",
        8 => "Wi-Fi 5 (802.11ac)",
        9 => "Wi-Fi 4 (802.11n)",
        10 => "Wi-Fi 6/6E (802.11ax)",
        11 => "Wi-Fi 7 (802.11be)",
        _ => null,
    };

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport("wlanapi.dll")]
    private static extern int WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved, out int dataSize, out IntPtr data, out int opcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern int WlanGetNetworkBssList(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr dot11Ssid, int dot11BssType, bool securityEnabled, IntPtr reserved, out IntPtr wlanBssList);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);
}
