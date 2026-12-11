using System.Net;
using Microsoft.Win32;
using NightSight.Core.Checks;
using NightSight.Core.Fixes;
using NightSight.Core.Models;
using NightSight.Core.Monitoring;
using NightSight.Core.Platform;
using NightSight.Core.Platform.Windows;
using NightSight.Core.Storage;
using Xunit;

namespace NightSight.Core.Tests;

public class ExposureTests : SwedishTest
{
    private static readonly IPAddress Public = IPAddress.Parse("93.184.216.34");

    private static IReadOnlyList<ThreatFinding> Traffic(string name, string path, int port, SignatureState sig, IPAddress? to = null, int count = 1) =>
        ExposureRules.Traffic(Enumerable.Range(0, count).Select(i => new TcpConnection(7, count == 1 ? to ?? Public : IPAddress.Parse($"93.184.216.{i + 1}"), port)).ToList(),
            [new ProcDetail(7, 1, name, path, null)], [@"C:\Users\a\Downloads"], @"C:\NightSight", _ => sig);

    [Fact]
    public void Trafik_larmar_bara_om_det_ar_tydligt()
    {
        Assert.Empty(Traffic("chrome.exe", @"C:\Program Files\chrome.exe", 443, SignatureState.Signed));
        Assert.Empty(Traffic("game.exe", @"D:\Games\game.exe", 7777, SignatureState.Unsigned));
        Assert.Empty(Traffic("mshta.exe", @"C:\Windows\System32\mshta.exe", 80, SignatureState.Signed, IPAddress.Parse("192.168.1.5")));
        Assert.True(Assert.Single(Traffic("mshta.exe", @"C:\Windows\System32\mshta.exe", 80, SignatureState.Signed)).Strong);
        Assert.False(Assert.Single(Traffic("x.exe", @"C:\Users\a\Downloads\x.exe", 443, SignatureState.Unsigned)).Strong);
        Assert.False(Assert.Single(Traffic("m.exe", @"D:\m.exe", 3333, SignatureState.Unsigned)).Strong);
        Assert.True(Assert.Single(Traffic("w.exe", @"D:\w.exe", 445, SignatureState.Signed, count: 12)).Strong);
    }

    [Theory]
    [InlineData("192.168.1.1", true, false)]   // router
    [InlineData("1.1.1.1", true, false)]       // känd
    [InlineData("93.184.216.34", false, false)] // operatören via routern
    [InlineData("93.184.216.34", true, true)]  // okänd, inskriven
    [InlineData("2001:4860:4860::8888", true, false)]
    [InlineData("fd00::1", true, false)]
    public void Dns(string address, bool manual, bool odd) =>
        Assert.Equal(odd ? CheckStatus.ImprovementPossible : CheckStatus.Ok, new DnsServersCheck(Fake.Context()).Evaluate([new(IPAddress.Parse(address), "Wi-Fi", manual)]).Status);

    [Theory]
    [InlineData("WPAPSK", "TKIP", WifiEncryption.OldWpa)]
    [InlineData("WPA2PSK", "AES", WifiEncryption.Good)]
    [InlineData("WPA3SAE", "AES", WifiEncryption.Good)]
    [InlineData("open", "none", WifiEncryption.Open)]
    [InlineData("open", "WEP", WifiEncryption.Wep)]
    public void Wifi_profil(string auth, string enc, WifiEncryption expected)
    {
        var xml = $"<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\"><connectionMode>auto</connectionMode><MSM><security><authEncryption><authentication>{auth}</authentication><encryption>{enc}</encryption></authEncryption></security></MSM></WLANProfile>";
        Assert.Equal(new WifiNetwork("n", expected, true), WifiSecurityReader.FromProfile("n", xml));
    }

    [Fact]
    public void Dalig_kryptering_ar_problem_men_kafe_ar_rad()
    {
        var c = new WifiSecurityCheck(Fake.Context());
        CheckStatus S(int auth, int cipher) => c.Evaluate(new(new("n", WifiSecurityReader.FromCodes(auth, cipher), true), [])).Status;
        Assert.Equal(CheckStatus.Problem, S(1, 1));
        Assert.Equal(CheckStatus.Problem, S(4, 2));
        Assert.Equal(CheckStatus.Problem, S(7, 2));
        Assert.Equal(CheckStatus.ImprovementPossible, S(1, 0));
        Assert.Equal(CheckStatus.Ok, S(7, 4));
        Assert.Equal(CheckStatus.Ok, S(9, 4));
    }

    [Fact]
    public void Fjarratkomst_hittas_men_inte_spel_vpn()
    {
        Assert.Equal("AnyDesk", ExposureRules.RemoteTool("AnyDesk Service"));
        Assert.Null(ExposureRules.RemoteTool("LogMeIn Hamachi Tunneling Engine"));
        Assert.Null(ExposureRules.RemoteTool("Radmin VPN Control Service"));
    }

    [Fact]
    public void Router_svar_tolkas_och_varderas()
    {
        var root = new Uri("http://192.168.1.1:5000/root.xml");
        string Desc(string url) => $"<root xmlns=\"urn:schemas-upnp-org:device-1-0\"><service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><controlURL>{url}</controlURL></service></root>";
        Assert.Equal("http://192.168.1.1:5000/ctl", RouterProbe.FindControl(Desc("/ctl"), root)!.Value.Url.ToString());
        Assert.Null(RouterProbe.FindControl(Desc("http://evil.example/ctl"), root));

        var m = RouterProbe.ParseMapping("<e><NewExternalPort>40000</NewExternalPort><NewProtocol>TCP</NewProtocol><NewInternalPort>3389</NewInternalPort><NewInternalClient>192.168.1.5</NewInternalClient><NewEnabled>1</NewEnabled><NewPortMappingDescription>x</NewPortMappingDescription></e>")!;
        var c = new ExposureTestCheck(Fake.Context());
        (string, SiteTrust)[] good = [("a", SiteTrust.Genuine)];
        Assert.Equal(CheckStatus.Problem, c.Evaluate(new(true, [m], null), good).Status);
        Assert.Equal(CheckStatus.ImprovementPossible, c.Evaluate(new(true, [m with { InternalPort = 25565 }], null), good).Status);
        Assert.Equal(CheckStatus.Ok, c.Evaluate(new(false, [], null), good).Status);
        Assert.Equal(CheckStatus.Problem, c.Evaluate(new(false, [], null), [("a", SiteTrust.Fake)]).Status);
        Assert.Equal(CheckStatus.Undetermined, c.Evaluate(new(false, [], null), [("a", SiteTrust.NoAnswer)]).Status);
    }

    [Fact]
    public void Ssd_slitage()
    {
        var c = new SsdWearCheck(Fake.Context());
        CheckStatus S(int? wear, double gbPerDay) => c.Evaluate([new(0, "X", wear, 1, (long)(gbPerDay * 1e10))], TimeSpan.FromDays(10)).Status;
        Assert.Equal(CheckStatus.Ok, S(6, 74));
        Assert.Equal(CheckStatus.Problem, S(97, 1));
        Assert.Equal(CheckStatus.ImprovementPossible, S(85, 1));
        Assert.Equal(CheckStatus.ImprovementPossible, S(6, 300));
        Assert.Equal(CheckStatus.Undetermined, S(null, 1));
    }

    private static int WriteAlerts(double gbPerHour, int hours, double ssdShare = 1.1, string name = "logger")
    {
        var e = new MonitorEngine(() => new MonitorSettings());
        var t = DateTimeOffset.Now;
        var n = 0;
        for (var m = 0; m <= 24 * 60; m++)
        {
            var b = (long)(Math.Min(m / 60.0, hours) * gbPerHour * 1e9);
            n += e.EvaluateWrites(t.AddMinutes(m), [new(5, 1, name, 900_000_000_000 + b)], (long)(b * ssdShare)).Count;
        }
        return n;
    }

    [Fact]
    public void Skrivningar_larmar_en_gang_och_bara_vid_ihallande()
    {
        Assert.Equal(1, WriteAlerts(20, 24));
        Assert.Equal(0, WriteAlerts(4, 24));        // normalt
        Assert.Equal(0, WriteAlerts(100, 3));       // stor installation
        Assert.Equal(0, WriteAlerts(20, 24, 0.1));  // nådde aldrig SSD:n
        Assert.Equal(0, WriteAlerts(20, 24, name: "steam"));
    }

    [Fact]
    public void Chrome_policy_ror_bara_egen_andring()
    {
        var path = @"Software\NightSightTest-" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(path);
        try
        {
            ChromeAiPolicy.Block(root);
            using (var k = root.OpenSubKey(ChromeAiPolicy.Key)) Assert.Equal(1, k!.GetValue(ChromeAiPolicy.Value));
            ChromeAiPolicy.Restore(root);
            Assert.Null(root.OpenSubKey(ChromeAiPolicy.Key));

            using (var k = root.CreateSubKey(ChromeAiPolicy.Key)) k.SetValue(ChromeAiPolicy.Value, 1); // arbetsgivarens
            Assert.Throws<InvalidOperationException>(() => ChromeAiPolicy.Block(root));
            ChromeAiPolicy.Restore(root);
            using (var k = root.OpenSubKey(ChromeAiPolicy.Key)) Assert.Equal(1, k!.GetValue(ChromeAiPolicy.Value));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path);
        }
    }
}
