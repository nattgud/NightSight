using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Serilog;

namespace NightSight.Core.Platform.Windows;

/// <summary>
/// Frågar routern (UPnP) vilka portar som är öppna, och kontrollerar att välkända sajter är äkta.
/// Körs bara när användaren startar testet. Frågar bara – öppnar, stänger eller ändrar aldrig något i routern.
/// </summary>
public sealed class RouterProbe : IRouterProbe
{
    private const int MaxMappings = 100;

    public async Task<RouterPorts> GetOpenPortsAsync(CancellationToken ct)
    {
        foreach (var (local, gateway) in Gateways())
        {
            try
            {
                if (await DiscoverAsync(local, gateway, ct).ConfigureAwait(false) is not { } location) continue;
                using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
                {
                    Timeout = TimeSpan.FromSeconds(5),
                    MaxResponseContentBufferSize = 512 * 1024,
                };
                if (FindControl(await http.GetStringAsync(location, ct).ConfigureAwait(false), location) is not { } control) continue;
                return new RouterPorts(true, await ReadMappingsAsync(http, control.Url, control.Service, ct).ConfigureAwait(false), local);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Log.Debug(ex, "Routern kunde inte frågas om öppna portar");
            }
        }
        return new RouterPorts(false, [], null);
    }

    private static List<(IPAddress Local, IPAddress Gateway)> Gateways()
    {
        var list = new List<(IPAddress, IPAddress)>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            var ip = ni.GetIPProperties();
            var gw = ip.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            var local = ip.UnicastAddresses.Select(u => u.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (gw is not null && local is not null) list.Add((local, gw));
        }
        return list;
    }

    private static async Task<Uri?> DiscoverAsync(IPAddress local, IPAddress gateway, CancellationToken ct)
    {
        using var udp = new UdpClient(new IPEndPoint(local, 0));
        var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        foreach (var v in new[] { 1, 2 })
        {
            var msg = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:{v}\r\n\r\n");
            await udp.SendAsync(msg, target, ct).ConfigureAwait(false);
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            while (true)
            {
                var r = await udp.ReceiveAsync(limit.Token).ConfigureAwait(false);
                if (!r.RemoteEndPoint.Address.Equals(gateway)) continue; // bara routern själv
                var line = Encoding.ASCII.GetString(r.Buffer).Split("\r\n").FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
                if (line is not null && Uri.TryCreate(line[9..].Trim(), UriKind.Absolute, out var u) && u.Scheme == "http" && u.Host == gateway.ToString()) return u;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static XDocument Parse(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    internal static (Uri Url, string Service)? FindControl(string xml, Uri location)
    {
        foreach (var s in Parse(xml).Descendants().Where(e => e.Name.LocalName == "service"))
        {
            string Value(string tag) => s.Elements().FirstOrDefault(e => e.Name.LocalName == tag)?.Value.Trim() ?? "";
            var type = Value("serviceType");
            if (type is not ("urn:schemas-upnp-org:service:WANIPConnection:1" or "urn:schemas-upnp-org:service:WANIPConnection:2" or "urn:schemas-upnp-org:service:WANPPPConnection:1")) continue;
            if (Uri.TryCreate(location, Value("controlURL"), out var url) && url.Scheme == "http" && url.Host == location.Host) return (url, type);
        }
        return null;
    }

    private static async Task<List<PortMapping>> ReadMappingsAsync(HttpClient http, Uri url, string service, CancellationToken ct)
    {
        var list = new List<PortMapping>();
        for (var i = 0; i < MaxMappings; i++)
        {
            var body = $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:GetGenericPortMappingEntry xmlns:u=\"{service}\"><NewPortMappingIndex>{i}</NewPortMappingIndex></u:GetGenericPortMappingEntry></s:Body></s:Envelope>";
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{service}#GetGenericPortMappingEntry\"");
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) break; // slut på listan
            if (ParseMapping(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) is not { } m) break;
            if (m.Enabled) list.Add(m);
        }
        return list;
    }

    internal static PortMapping? ParseMapping(string xml)
    {
        var all = Parse(xml).Descendants().ToList();
        string Value(string tag) => all.FirstOrDefault(e => e.Name.LocalName == tag)?.Value.Trim() ?? "";
        if (!int.TryParse(Value("NewExternalPort"), out var port)) return null;
        var text = new string(Value("NewPortMappingDescription").Where(c => !char.IsControl(c)).Take(60).ToArray());
        return new PortMapping(port, int.TryParse(Value("NewInternalPort"), out var inner) ? inner : port, Value("NewProtocol"), Value("NewInternalClient"), text, Value("NewEnabled") != "0");
    }

    public async Task<SiteTrust> CheckSiteAsync(string host, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        var errors = SslPolicyErrors.None;
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, 443, limit.Token).ConfigureAwait(false);
            // Certifikatet granskas bara; anslutningen avbryts alltid om det inte är giltigt.
            await using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, e) => { errors = e; return e == SslPolicyErrors.None; });
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, limit.Token).ConfigureAwait(false);
            return SiteTrust.Genuine;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Debug(ex, "Kontrollen av {Host} misslyckades", host);
            return errors is SslPolicyErrors.None or SslPolicyErrors.RemoteCertificateNotAvailable ? SiteTrust.NoAnswer : SiteTrust.Fake;
        }
    }
}
