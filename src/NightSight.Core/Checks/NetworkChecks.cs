using NightSight.Core.Models;
using NightSight.Core.Platform;

namespace NightSight.Core.Checks;

public sealed class ConnectionTypeCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public ConnectionTypeCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "connection-type";
    public override string Category => Categories.Network;
    public override string Title => L.T("Anslutningstyp", "Connection type");

    private static string Explanation =>
        L.T("Nätverkskabel (Ethernet) ger lägre och jämnare fördröjning än Wi-Fi, som påverkas av väggar, avstånd och grannarnas nätverk. ", "A network cable (Ethernet) gives lower and steadier latency than Wi-Fi, which is affected by walls, distance and the neighbours' networks. ") +
        L.T("För onlinespel är kabel nästan alltid bättre.", "For online games a cable is almost always better.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var adapters = _ctx.Network.GetActiveAdapters().Where(a => a.HasGateway).ToList();
        if (adapters.Count == 0) return Task.FromResult(Unknown(L.T("Ingen aktiv internetanslutning hittades.", "No active internet connection was found.")));
        if (adapters.Any(a => !a.IsWireless))
        {
            return Task.FromResult(Ok(L.T("Datorn är ansluten med kabel.", "The PC is connected by cable."), Explanation, string.Join("\n", adapters.Select(a => a.Description)), L.T("Kabel", "Cable")));
        }
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, _ctx.Machine.IsLaptop ? Severity.Info : Severity.Low,
            L.T("Datorn är ansluten via Wi-Fi.", "The PC is connected via Wi-Fi."), Explanation, "Wi-Fi", L.T("Kabel", "Cable"), new[]
            {
                L.T("Dra en nätverkskabel (Cat 5e eller bättre) från routern till datorn om det går.", "Run a network cable (Cat 5e or better) from the router to the PC if possible."),
                L.T("Om det inte går: placera routern fritt och högt, och använd 5 GHz- eller 6 GHz-nätet.", "If that is not possible: place the router in the open and up high, and use the 5 GHz or 6 GHz network."),
                L.T("Ett alternativ är ett mesh-system eller ström-nätverksadaptrar (Powerline).", "An alternative is a mesh system or powerline network adapters."),
            }));
    }
}

public sealed class WifiQualityCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public WifiQualityCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "wifi-quality";
    public override string Category => Categories.Network;
    public override string Title => L.T("Wi-Fi: band och signal", "Wi-Fi: band and signal");

    private static string Explanation =>
        L.T("2,4 GHz når längre men är långsamt och störs av grannar, Bluetooth och mikrovågsugnar. 5 och 6 GHz är mycket snabbare. ", "2.4 GHz reaches further but is slow and is disturbed by neighbours, Bluetooth and microwave ovens. 5 and 6 GHz are much faster. ") +
        L.T("Signalstyrkan anges i dBm: -50 är utmärkt, -67 är bra för spel, under -70 blir det ostabilt.", "Signal strength is given in dBm: -50 is excellent, -67 is good for gaming, below -70 it gets unstable.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var adapters = _ctx.Network.GetActiveAdapters();
        if (!adapters.Any(a => a.IsWireless && a.HasGateway)) return Task.FromResult(NotApplicable(L.T("Ingen Wi-Fi-anslutning används.", "No Wi-Fi connection is in use.")));
        var w = _ctx.Network.GetWifiInfo();
        if (w is null) return Task.FromResult(Unknown(L.T("Wi-Fi-informationen kunde inte läsas.", "The Wi-Fi information could not be read.")));
        if (w.AccessDenied)
        {
            return Task.FromResult(Unknown(
                L.T("Windows tillåter inte att program läser Wi-Fi-band och signal utan platsbehörighet.", "Windows does not let programs read the Wi-Fi band and signal without location permission."),
                L.T("I Windows 11 räknas Wi-Fi-information som platsdata. NightSight sparar eller skickar ingen platsinformation – den används bara för att visa band och signalstyrka. Du behöver inte ändra något; kontrollen hoppas då bara över.", "In Windows 11, Wi-Fi information counts as location data. NightSight does not save or send any location information – it is only used to show band and signal strength. You do not need to change anything; the check is then simply skipped."),
                new[]
                {
                    L.T("Vill du att NightSight ska kunna läsa Wi-Fi-signalen: öppna Inställningar → Sekretess och säkerhet → Plats.", "If you want NightSight to be able to read the Wi-Fi signal: open Settings → Privacy & security → Location."),
                    L.T("Slå på \"Platstjänster\" och \"Låt skrivbordsappar komma åt din plats\".", "Turn on \"Location services\" and \"Let desktop apps access your location\"."),
                    L.T("Kör analysen igen.", "Run the analysis again."),
                }));
        }

        var band = w.FrequencyGHz is { } f ? (f < 3 ? L.T("2,4 GHz", "2.4 GHz") : f < 5.9 ? "5 GHz" : "6 GHz") : L.T("okänt band", "unknown band");
        var signal = w.RssiDbm is { } r ? $"{r} dBm" : L.T("okänd", "unknown");
        var measured = L.T($"Band: {band}\nSignal: {signal} ({w.SignalQuality} %)\nLänkhastighet: {w.RxMbps:0} Mbit/s", $"Band: {band}\nSignal: {signal} ({w.SignalQuality} %)\nLink speed: {w.RxMbps:0} Mbit/s")
                       + (w.PhyType is null ? "" : $"\nStandard: {w.PhyType}");
        var weak = w.RssiDbm is { } rssi ? rssi < -70 : w.SignalQuality is < 50;
        var on24 = w.FrequencyGHz is < 3;

        if (weak)
        {
            return Task.FromResult(Result(CheckStatus.Problem, Severity.Medium, L.T("Wi-Fi-signalen är svag.", "The Wi-Fi signal is weak."), Explanation, measured, L.T("Starkare än -67 dBm", "Stronger than -67 dBm"), new[]
            {
                L.T("Flytta datorn närmare routern eller ta bort hinder (väggar, metall, akvarier).", "Move the PC closer to the router or remove obstacles (walls, metal, aquariums)."),
                L.T("Placera routern fritt och högt, inte i ett skåp.", "Place the router in the open and up high, not in a cabinet."),
                L.T("Överväg kabel, ett mesh-system eller Powerline-adaptrar.", "Consider a cable, a mesh system or powerline adapters."),
            }));
        }
        if (on24)
        {
            return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low, L.T("Datorn är ansluten till 2,4 GHz-nätet.", "The PC is connected to the 2.4 GHz network."), Explanation, measured, L.T("5 eller 6 GHz", "5 or 6 GHz"), new[]
            {
                L.T("Klicka på Wi-Fi-ikonen i aktivitetsfältet och se om ditt nätverk finns i en 5 GHz-variant (ofta med \"5G\" i namnet).", "Click the Wi-Fi icon in the taskbar and see whether your network exists in a 5 GHz variant (often with \"5G\" in the name)."),
                L.T("Om routern har samma namn för båda banden: logga in i routern och dela upp dem i två namn, eller aktivera \"band steering\".", "If the router uses the same name for both bands: log in to the router and split them into two names, or enable \"band steering\"."),
                L.T("Under Enhetshanteraren → Nätverkskort → Wi-Fi-kortet → Avancerat kan \"Föredraget band\" sättas till 5 GHz på många kort.", "Under Device Manager → Network adapters → the Wi-Fi adapter → Advanced, \"Preferred band\" can be set to 5 GHz on many adapters."),
            }));
        }
        return Task.FromResult(Ok(L.T($"Wi-Fi på {band} med bra signal.", $"Wi-Fi on {band} with a good signal."), Explanation, measured));
    }
}

public sealed class EthernetSpeedCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public EthernetSpeedCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "ethernet-speed";
    public override string Category => Categories.Network;
    public override string Title => L.T("Kabelanslutningens hastighet", "Wired connection speed");

    private static string Explanation =>
        L.T("Ett gigabit-nätverkskort ska ansluta i 1000 Mbit/s. Om det bara ansluter i 100 Mbit/s beror det nästan alltid på en skadad ", "A gigabit network adapter should connect at 1000 Mbit/s. If it only connects at 100 Mbit/s, it is almost always due to a damaged ") +
        L.T("kabel, en kabel med bara fyra ledare eller ett glappande kontaktdon – inte på datorn.", "cable, a cable with only four wires or a loose connector – not the PC.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var wired = _ctx.Network.GetActiveAdapters().Where(a => !a.IsWireless && a.HasGateway).ToList();
        if (wired.Count == 0) return Task.FromResult(NotApplicable(L.T("Ingen kabelanslutning används.", "No wired connection is in use.")));
        var a = wired[0];
        var mbit = a.SpeedBitsPerSecond / 1_000_000;
        var measured = $"{a.Description}: {mbit} Mbit/s";
        if (mbit >= 1000) return Task.FromResult(Ok(L.T($"Kabeln ansluter i {mbit} Mbit/s.", $"The cable connects at {mbit} Mbit/s."), Explanation, measured, L.T("1000 Mbit/s eller mer", "1000 Mbit/s or more")));
        if (mbit is > 0 and <= 100)
        {
            var capable = _ctx.Network.IsGigabitCapable(a);
            if (capable == true)
            {
                return Task.FromResult(Result(CheckStatus.Problem, Severity.Medium,
                    L.T($"Nätverkskortet klarar 1000 Mbit/s men ansluter bara i {mbit} Mbit/s.", $"The network adapter supports 1000 Mbit/s but only connects at {mbit} Mbit/s."), Explanation, measured, "1000 Mbit/s", new[]
                    {
                        L.T("Tryck in kabeln ordentligt i båda ändar tills den klickar.", "Push the cable in firmly at both ends until it clicks."),
                        L.T("Byt till en ny kabel märkt Cat 5e, Cat 6 eller bättre.", "Switch to a new cable labelled Cat 5e, Cat 6 or better."),
                        L.T("Prova en annan port i routern eller switchen.", "Try another port on the router or switch."),
                        L.T("Om routern/switchen är gammal kan den själv vara begränsad till 100 Mbit/s.", "If the router/switch is old, it may itself be limited to 100 Mbit/s."),
                    }));
            }
            return Task.FromResult(Result(CheckStatus.Undetermined, Severity.Info,
                L.T($"Kabeln ansluter i {mbit} Mbit/s. Det gick inte att avgöra om kortet klarar mer.", $"The cable connects at {mbit} Mbit/s. It could not be determined whether the adapter supports more."), Explanation, measured));
        }
        return Task.FromResult(Ok(L.T($"Kabeln ansluter i {mbit} Mbit/s.", $"The cable connects at {mbit} Mbit/s."), Explanation, measured));
    }
}

/// <summary>Ping, jitter och paketförlust – körs bara när användaren startar testet.</summary>
public sealed class PingTestCheck : CheckBase
{
    public const string Target = "1.1.1.1";
    private readonly SystemContext _ctx;
    public PingTestCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "ping-test";
    public override string Category => Categories.Network;
    public override string Title => L.T("Ping, jitter och paketförlust", "Ping, jitter and packet loss");
    public override bool RequiresUserStart => true;

    private static string Explanation =>
        L.T("Ping är hur lång tid det tar för data att nå en server och tillbaka. Jitter är hur mycket pingen varierar – hög jitter ", "Ping is how long it takes for data to reach a server and back. Jitter is how much the ping varies – high jitter ") +
        L.T("känns som hack och \"rubber banding\". Paketförlust betyder att data försvinner på vägen. Testet skickar 40 små paket till ", "feels like stutter and \"rubber banding\". Packet loss means data disappears on the way. The test sends 40 small packets to ") + Target + " (Cloudflare).";

    protected override async Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var s = await _ctx.Network.PingAsync(Target, 40, TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
        return Evaluate(s);
    }

    internal CheckResult Evaluate(PingStats s)
    {
        if (s.Received == 0)
        {
            return Result(CheckStatus.Problem, Severity.High, L.T($"Inget svar från {Target}.", $"No reply from {Target}."), Explanation, L.T("100 % förlust", "100 % loss"), L.T("Svar på alla paket", "Reply to all packets"), new[]
            {
                L.T("Kontrollera att datorn är ansluten till internet.", "Check that the PC is connected to the internet."),
                L.T("Starta om routern (dra ur strömmen i 30 sekunder).", "Restart the router (unplug the power for 30 seconds)."),
                L.T("Om du har en brandvägg eller VPN kan den blockera ping – prova att stänga av VPN tillfälligt.", "If you have a firewall or VPN, it may block ping – try turning the VPN off temporarily."),
            });
        }
        var measured = L.T($"Ping: {s.AverageMs:0} ms (min {s.MinMs:0}, max {s.MaxMs:0})\nJitter: {s.JitterMs:0.0} ms\nPaketförlust: {s.LossPercent:0.#} %", $"Ping: {s.AverageMs:0} ms (min {s.MinMs:0}, max {s.MaxMs:0})\nJitter: {s.JitterMs:0.0} ms\nPacket loss: {s.LossPercent:0.#} %");
        var expected = L.T("Ping under 40 ms, jitter under 5 ms, ingen förlust", "Ping below 40 ms, jitter below 5 ms, no loss");
        var steps = new[]
        {
            L.T("Använd kabel i stället för Wi-Fi om möjligt.", "Use a cable instead of Wi-Fi if possible."),
            L.T("Stäng nedladdningar och strömmar på andra enheter och testa igen.", "Stop downloads and streams on other devices and test again."),
            L.T("Starta om routern.", "Restart the router."),
            L.T("Om problemet finns kvar med kabel: kontakta din internetleverantör och berätta om paketförlust/jitter.", "If the problem remains with a cable: contact your internet provider and tell them about the packet loss/jitter."),
        };
        if (s.LossPercent >= 2) return Result(CheckStatus.Problem, Severity.High, L.T($"{s.LossPercent:0.#} % paketförlust.", $"{s.LossPercent:0.#} % packet loss."), Explanation, measured, expected, steps);
        if (s.JitterMs >= 10) return Result(CheckStatus.Problem, Severity.Medium, L.T($"Hög jitter ({s.JitterMs:0} ms).", $"High jitter ({s.JitterMs:0} ms)."), Explanation, measured, expected, steps);
        if (s.LossPercent > 0 || s.JitterMs >= 5) return Result(CheckStatus.ImprovementPossible, Severity.Low, L.T("Lite ojämn anslutning.", "A slightly uneven connection."), Explanation, measured, expected, steps);
        if (s.AverageMs >= 60) return Result(CheckStatus.ImprovementPossible, Severity.Info, L.T($"Pingen är {s.AverageMs:0} ms.", $"The ping is {s.AverageMs:0} ms."), Explanation + L.T(" Hög ping beror ofta på avståndet till servern eller typen av internetuppkoppling.", " High ping is often due to the distance to the server or the type of internet connection."), measured, expected);
        return Ok(L.T($"Stabil anslutning: {s.AverageMs:0} ms ping, {s.JitterMs:0.0} ms jitter.", $"Stable connection: {s.AverageMs:0} ms ping, {s.JitterMs:0.0} ms jitter."), Explanation, measured, expected);
    }
}

/// <summary>Bufferbloat: latens i vila jämfört med under belastning. Startas av användaren.</summary>
public sealed class BufferbloatCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public BufferbloatCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "bufferbloat";
    public override string Category => Categories.Network;
    public override string Title => L.T("Bufferbloat (fördröjning under belastning)", "Bufferbloat (latency under load)");
    public override bool RequiresUserStart => true;

    private static string Explanation =>
        L.T("När någon laddar ner eller laddar upp något fyller routern sina köer och pingen kan rusa – det kallas bufferbloat. ", "When someone downloads or uploads something, the router fills its queues and the ping can shoot up – that is called bufferbloat. ") +
        L.T("Testet mäter pingen i vila och sedan medan internetlinjen belastas med nedladdning och uppladdning från speed.cloudflare.com ", "The test measures the ping at rest and then while the internet line is loaded with downloads and uploads from speed.cloudflare.com ") +
        L.T("(cirka 30 sekunder, kan använda flera hundra MB data). Lösningen är SQM/QoS i routern.", "(about 30 seconds, may use several hundred MB of data). The fix is SQM/QoS in the router.");

    public IProgress<string>? Progress { get; set; }

    protected override async Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        Progress?.Report(L.T("Mäter ping i vila…", "Measuring ping at rest…"));
        var idle = await _ctx.Network.PingAsync(PingTestCheck.Target, 20, TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);

        Progress?.Report(L.T("Mäter ping under nedladdning…", "Measuring ping during download…"));
        var down = await MeasureUnderLoad(false, ct).ConfigureAwait(false);

        Progress?.Report(L.T("Mäter ping under uppladdning…", "Measuring ping during upload…"));
        var up = await MeasureUnderLoad(true, ct).ConfigureAwait(false);
        return Evaluate(idle, down, up);
    }

    private async Task<PingStats> MeasureUnderLoad(bool upload, CancellationToken ct)
    {
        using var loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var load = _ctx.Network.GenerateLoadAsync(upload, loadCts.Token);
        try
        {
            await Task.Delay(2000, ct).ConfigureAwait(false); // låt belastningen komma igång
            return await _ctx.Network.PingAsync(PingTestCheck.Target, 32, TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
        }
        finally
        {
            loadCts.Cancel();
            try { await load.ConfigureAwait(false); } catch { /* avbruten belastning */ }
        }
    }

    internal CheckResult Evaluate(PingStats idle, PingStats down, PingStats up)
    {
        if (idle.Received == 0) return Unknown(L.T("Inget svar på ping i vila, så testet kunde inte göras.", "No reply to ping at rest, so the test could not be done."));
        var dInc = down.Received > 0 ? down.AverageMs - idle.AverageMs : double.NaN;
        var uInc = up.Received > 0 ? up.AverageMs - idle.AverageMs : double.NaN;
        var worst = new[] { dInc, uInc }.Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Max();
        var noReply = L.T("inget svar", "no reply");
        var downText = double.IsNaN(dInc) ? noReply : $"{down.AverageMs:0} ms (+{dInc:0})";
        var upText = double.IsNaN(uInc) ? noReply : $"{up.AverageMs:0} ms (+{uInc:0})";
        var measured = L.T($"I vila: {idle.AverageMs:0} ms\nUnder nedladdning: {downText}\nUnder uppladdning: {upText}",
                           $"At rest: {idle.AverageMs:0} ms\nDuring download: {downText}\nDuring upload: {upText}");
        var expected = L.T("Ökning under 30 ms", "Increase below 30 ms");
        var steps = new[]
        {
            L.T("Logga in i routerns inställningar (adressen står ofta på en etikett under routern, t.ex. 192.168.1.1).", "Log in to the router's settings (the address is often on a label under the router, e.g. 192.168.1.1)."),
            L.T("Leta efter \"SQM\", \"Smart Queue\", \"QoS\", \"Adaptive QoS\" eller \"Bandwidth control\".", "Look for \"SQM\", \"Smart Queue\", \"QoS\", \"Adaptive QoS\" or \"Bandwidth control\"."),
            L.T("Slå på det och ange din hastighet ner och upp, ungefär 90 % av vad du mäter i ett hastighetstest.", "Turn it on and enter your download and upload speed, about 90 % of what you measure in a speed test."),
            L.T("Om routern saknar funktionen: många nyare routrar (t.ex. med OpenWrt, Ubiquiti, ASUS, Eero) har det.", "If the router lacks the feature: many newer routers (e.g. with OpenWrt, Ubiquiti, ASUS, Eero) have it."),
            L.T("Kör testet igen för att se skillnaden.", "Run the test again to see the difference."),
        };
        if (double.IsNaN(worst) || worst >= 100)
        {
            return Result(CheckStatus.Problem, Severity.Medium, L.T("Kraftig bufferbloat – pingen rusar när linjen används.", "Severe bufferbloat – the ping shoots up when the line is in use."), Explanation, measured, expected, steps);
        }
        if (worst >= 30)
        {
            return Result(CheckStatus.ImprovementPossible, Severity.Low, L.T($"Pingen ökar med {worst:0} ms när linjen används.", $"The ping increases by {worst:0} ms when the line is in use."), Explanation, measured, expected, steps);
        }
        return Ok(L.T($"Ingen märkbar bufferbloat (+{Math.Max(0, worst):0} ms).", $"No noticeable bufferbloat (+{Math.Max(0, worst):0} ms)."), Explanation, measured, expected);
    }
}
