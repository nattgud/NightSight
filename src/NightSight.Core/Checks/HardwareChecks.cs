using System.Text.RegularExpressions;
using NightSight.Core.Fixes;
using NightSight.Core.Models;
using NightSight.Core.Platform;
using NightSight.Core.Storage;

namespace NightSight.Core.Checks;

public sealed class RamSpeedCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public RamSpeedCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "ram-speed";
    public override string Category => Categories.HardwareBios;
    public override string Title => L.T("RAM-minnets hastighet", "RAM speed");

    private static string Explanation =>
        L.T("RAM-minne är ofta märkt med en högre hastighet än den datorn startar med. För att få den hastigheten måste en profil ", "RAM is often labelled with a higher speed than the one the PC starts with. To get that speed, a profile ") +
        L.T("som heter XMP (Intel) eller EXPO (AMD) slås på i BIOS. Det är en inställning från minnestillverkaren och är normalt säker. ", "called XMP (Intel) or EXPO (AMD) must be enabled in the BIOS. It is a setting from the memory maker and is normally safe. ") +
        L.T("Snabbare minne ger ofta högre och jämnare bildfrekvens, särskilt med AMD Ryzen-processorer.", "Faster memory often gives a higher and steadier frame rate, especially with AMD Ryzen processors.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var modules = _ctx.Wmi.Query("SELECT Speed, ConfiguredClockSpeed, PartNumber FROM Win32_PhysicalMemory");
        if (modules.Count == 0) return Task.FromResult(Unknown(L.T("Minnesmodulerna kunde inte läsas.", "The memory modules could not be read.")));

        var rated = modules.Select(m => m.Long("Speed") ?? 0).Where(v => v > 0).DefaultIfEmpty(0).Min();
        var configured = modules.Select(m => m.Long("ConfiguredClockSpeed") ?? 0).Where(v => v > 0).DefaultIfEmpty(0).Min();
        if (rated <= 0 || configured <= 0) return Task.FromResult(Unknown(L.T("Minnets hastighet rapporteras inte av den här datorn.", "This PC does not report the memory speed.")));

        var measured = $"{configured} MHz";
        var expected = $"{rated} MHz";

        // Vissa system rapporterar ConfiguredClockSpeed som halva värdet (MHz i stället för MT/s).
        if (Math.Abs(configured * 2 - rated) <= rated * 0.02)
        {
            return Task.FromResult(Ok(L.T($"Minnet körs i {rated} MT/s.", $"Memory runs at {rated} MT/s."), Explanation, L.T($"{configured} MHz (= {configured * 2} MT/s)", $"{configured} MHz (= {configured * 2} MT/s)"), expected));
        }

        if (configured >= rated * 0.97)
        {
            return Task.FromResult(Ok(L.T($"Minnet körs i {configured} MHz, vilket är dess märkta hastighet.", $"Memory runs at {configured} MHz, which is its rated speed."), Explanation, measured, expected));
        }

        if (_ctx.Machine.IsLaptop)
        {
            return Task.FromResult(Result(CheckStatus.Ok, Severity.Info,
                L.T($"Minnet körs i {configured} MHz (märkt {rated} MHz).", $"Memory runs at {configured} MHz (rated {rated} MHz)."),
                Explanation + L.T(" På bärbara datorer styrs minnets hastighet av tillverkaren och går nästan aldrig att ändra. Det är inget fel.", " On laptops the memory speed is set by the manufacturer and can almost never be changed. That is not a fault."),
                measured, expected));
        }

        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Medium,
            L.T($"Ditt RAM körs i {configured} MHz men är märkt {rated} MHz.", $"Your RAM runs at {configured} MHz but is rated {rated} MHz."), Explanation, measured, expected,
            BiosGuide.XmpSteps(_ctx.Machine.Board)));
    }
}

public sealed class RamChannelCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public RamChannelCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "ram-channels";
    public override string Category => Categories.HardwareBios;
    public override string Title => L.T("RAM-minnets kanaler", "RAM channels");

    private static string Explanation =>
        L.T("Processorn kan prata med minnet via två kanaler samtidigt (dual channel). Med bara en minnesmodul, eller två moduler i ", "The processor can talk to memory over two channels at once (dual channel). With only one memory module, or two modules in ") +
        L.T("samma kanal, halveras minnets bandbredd. Det kan märkas tydligt i spel, särskilt med inbyggd grafik.", "the same channel, memory bandwidth is halved. That can be clearly noticeable in games, especially with integrated graphics.");

    private static readonly Regex[] ChannelPatterns =
    {
        new(@"CHANNEL\s*([A-H])\b", RegexOptions.IgnoreCase),
        new(@"\bChannel([A-H])\b", RegexOptions.IgnoreCase),
        new(@"\bDIMM[_\s-]?([A-H])\d\b", RegexOptions.IgnoreCase),
        new(@"\bCH(?:ANNEL)?[_\s-]?([A-H])\b", RegexOptions.IgnoreCase),
        new(@"^\s*([A-H])\d\s*$", RegexOptions.IgnoreCase),
        new(@"\bChannel\s*([0-7])\b", RegexOptions.IgnoreCase),
    };

    internal static string? ParseChannel(string? bankLabel, string? deviceLocator)
    {
        foreach (var text in new[] { bankLabel, deviceLocator })
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            foreach (var re in ChannelPatterns)
            {
                var m = re.Match(text);
                if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
            }
        }
        return null;
    }

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var modules = _ctx.Wmi.Query("SELECT BankLabel, DeviceLocator, FormFactor, Capacity FROM Win32_PhysicalMemory");
        if (modules.Count == 0) return Task.FromResult(Unknown(L.T("Minnesmodulerna kunde inte läsas.", "The memory modules could not be read.")));

        // Lödda minneskretsar (vanligt i bärbara) rapporteras konstigt – avgör inget då.
        var socketed = modules.All(m => m.Int("FormFactor") is 8 or 12);
        var measured = string.Join("\n", modules.Select(m => $"{m.Str("DeviceLocator")} ({m.Str("BankLabel")})"));

        if (modules.Count == 1)
        {
            if (!socketed || _ctx.Machine.IsLaptop)
            {
                return Task.FromResult(Result(CheckStatus.Undetermined, Severity.Info,
                    L.T("Datorn har en minnesmodul. På bärbara datorer kan resten av minnet vara fastlött, så kanalerna kan inte avgöras säkert.", "The PC has one memory module. On laptops the rest of the memory may be soldered, so the channels cannot be determined reliably."),
                    Explanation, measured));
            }
            return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Medium,
                L.T("Datorn har bara en minnesmodul och kör därför i single channel.", "The PC has only one memory module and therefore runs in single channel."), Explanation, L.T("1 modul (single channel)", "1 module (single channel)"), L.T("2 moduler (dual channel)", "2 modules (dual channel)"),
                new[]
                {
                    L.T("Köp en likadan modul till (samma storlek och hastighet, helst samma modell).", "Buy one more identical module (same size and speed, ideally the same model)."),
                    L.T("Stäng av datorn, dra ur strömsladden och håll in strömknappen i 5 sekunder.", "Shut down the PC, unplug the power cable and hold the power button for 5 seconds."),
                    L.T("Sätt modulerna i plats A2 och B2 – vanligtvis andra och fjärde platsen räknat från processorn. Kontrollera i moderkortets manual. Manualen hittar du genom att söka på moderkortets modell (knappen \"Moderkort\" eller \"Minnesmoduler\" nedan visar den) + \"manual\" på tillverkarens webbplats.", "Put the modules in slots A2 and B2 – usually the second and fourth slot counted from the processor. Check the motherboard manual. You find the manual by searching for the motherboard model (the \"Motherboard\" or \"Memory modules\" button below shows it) + \"manual\" on the maker's website."),
                }));
        }

        var channels = modules.Select(m => ParseChannel(m.Str("BankLabel"), m.Str("DeviceLocator"))).ToList();
        if (channels.Any(c => c is null))
        {
            return Task.FromResult(Result(CheckStatus.Undetermined, Severity.Info,
                L.T("Moduler hittades, men tillverkaren rapporterar inte vilken kanal de sitter i.", "Modules were found, but the manufacturer does not report which channel they are in."), Explanation, measured));
        }

        if (channels.Distinct().Count() == 1 && socketed && !_ctx.Machine.IsLaptop)
        {
            return Task.FromResult(Result(CheckStatus.Problem, Severity.Medium,
                L.T($"Alla {modules.Count} moduler sitter i samma kanal ({channels[0]}).", $"All {modules.Count} modules are in the same channel ({channels[0]})."), Explanation, measured, L.T("Moduler i både kanal A och B", "Modules in both channel A and B"),
                new[]
                {
                    L.T("Stäng av datorn, dra ur strömsladden och håll in strömknappen i 5 sekunder.", "Shut down the PC, unplug the power cable and hold the power button for 5 seconds."),
                    L.T("Flytta modulerna så att de sitter i A2 och B2 (vanligtvis andra och fjärde platsen räknat från processorn).", "Move the modules so they sit in A2 and B2 (usually the second and fourth slot counted from the processor)."),
                    L.T("Kontrollera i moderkortets manual – platserna är ofta märkta på kortet. Manualen hittar du genom att söka på moderkortets modell (knappen \"Moderkort\" eller \"Minnesmoduler\" nedan visar den) + \"manual\" på tillverkarens webbplats.", "Check the motherboard manual – the slots are often labelled on the board. You find the manual by searching for the motherboard model (the \"Motherboard\" or \"Memory modules\" button below shows it) + \"manual\" on the maker's website."),
                }));
        }

        return Task.FromResult(Ok(L.T($"{modules.Count} moduler i {channels.Distinct().Count()} kanaler.", $"{modules.Count} modules in {channels.Distinct().Count()} channels."), Explanation, measured));
    }
}

public sealed class DisplayOnIntegratedGpuCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public DisplayOnIntegratedGpuCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "display-on-igpu";
    public override string Category => Categories.HardwareBios;
    public override string Title => L.T("Skärmen sitter i rätt uttag", "Display is in the right port");

    private static string Explanation =>
        L.T("Om datorn har ett separat grafikkort ska skärmkabeln sitta i grafikkortet, inte i moderkortets uttag. ", "If the PC has a separate graphics card, the display cable should be in the graphics card, not in the motherboard's port. ") +
        L.T("Sitter den i moderkortet används den inbyggda grafiken, som är mycket svagare – spel kan gå flera gånger långsammare.", "If it is in the motherboard, the integrated graphics are used, which are much weaker – games can run several times slower.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var m = _ctx.Machine;
        if (m.IsLaptop) return Task.FromResult(NotApplicable(L.T("Gäller inte bärbara datorer.", "Does not apply to laptops.")));
        if (!m.HasDiscreteGpu || !m.HasIntegratedGpu)
        {
            return Task.FromResult(Ok(L.T("Datorn har bara ett grafikkort som används.", "The PC has only one graphics card in use."), Explanation));
        }

        var displays = _ctx.Displays.GetDisplays();
        if (displays.Count == 0) return Task.FromResult(Unknown(L.T("Skärmarna kunde inte läsas.", "The displays could not be read.")));

        bool OnIntegrated(DisplayInfo d) => m.Gpus.Any(g => g.IsIntegrated && Similar(g.Name, d.AdapterName))
                                            && !m.Gpus.Any(g => !g.IsIntegrated && Similar(g.Name, d.AdapterName));
        var onIgpu = displays.Where(OnIntegrated).ToList();
        var measured = string.Join("\n", displays.Select(d => $"{d.MonitorName} → {d.AdapterName}"));
        var discrete = m.Gpus.First(g => !g.IsIntegrated).Name;
        var steps = new[]
        {
            L.T("Stäng av datorn.", "Shut down the PC."),
            L.T("Titta på baksidan: grafikkortets uttag sitter lågt ner och liggande, moderkortets uttag sitter högre upp nära USB-uttagen.", "Look at the back: the graphics card's ports sit low down and horizontal, the motherboard's ports sit higher up near the USB ports."),
            L.T("Flytta skärmkabeln till ett uttag på grafikkortet.", "Move the display cable to a port on the graphics card."),
            L.T("Starta datorn och kör NightSight igen.", "Start the PC and run NightSight again."),
        };

        if (onIgpu.Count == 0) return Task.FromResult(Ok(L.T($"Skärmarna drivs av {discrete}.", $"The displays are driven by {discrete}."), Explanation, measured));
        var primaryOnIgpu = onIgpu.Any(d => d.IsPrimary);
        return Task.FromResult(Result(primaryOnIgpu ? CheckStatus.Problem : CheckStatus.ImprovementPossible,
            primaryOnIgpu ? Severity.High : Severity.Low,
            primaryOnIgpu
                ? L.T($"Huvudskärmen är ansluten till moderkortet trots att du har {discrete}.", $"The main display is connected to the motherboard even though you have {discrete}.")
                : L.T("En extra skärm är ansluten till moderkortet. Det fungerar, men spela på skärmen som sitter i grafikkortet.", "An extra display is connected to the motherboard. That works, but play on the display connected to the graphics card."),
            Explanation, measured, L.T($"Skärmar anslutna till {discrete}", $"Displays connected to {discrete}"), primaryOnIgpu ? steps : steps.Skip(1).ToArray()));
    }

    private static bool Similar(string a, string b) =>
        a.Equals(b, StringComparison.OrdinalIgnoreCase) || a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase);
}

public sealed class PcieLinkCheck : CheckBase
{
    private readonly SystemContext _ctx;
    private readonly Func<AppState> _state;

    public PcieLinkCheck(SystemContext ctx, Func<AppState> state)
    {
        _ctx = ctx;
        _state = state;
    }

    public override string Id => "pcie-link";
    public override string Category => Categories.HardwareBios;
    public override string Title => L.T("Grafikkortets PCIe-anslutning", "Graphics card PCIe connection");

    private static string Explanation =>
        L.T("Grafikkortet pratar med processorn via PCIe. Bredden (x16, x8 …) är antalet \"filer\" och generationen är hastigheten per fil. ", "The graphics card talks to the processor over PCIe. The width (x16, x8 …) is the number of \"lanes\" and the generation is the speed per lane. ") +
        L.T("I viloläge sänker kortet länken för att spara ström, så den måste mätas när grafikkortet arbetar. ", "At idle the card lowers the link to save power, so it must be measured while the graphics card is working. ") +
        L.T("NightSight sparar en mätning automatiskt när grafikkortet är belastat (t.ex. under spel) om övervakningen är på.", "NightSight saves a measurement automatically when the graphics card is under load (e.g. while gaming) if monitoring is on.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var gpu = _ctx.Machine.Gpus.FirstOrDefault(g => !g.IsIntegrated && g.PnpDeviceId is not null);
        if (gpu is null) return Task.FromResult(NotApplicable(L.T("Inget separat grafikkort.", "No separate graphics card.")));

        var obs = _state().PcieUnderLoad;
        var live = _ctx.Gpu.GetPcieLink(gpu.PnpDeviceId!);
        if (obs is null || obs.Time < _ctx.Clock.Now.AddDays(-30))
        {
            var liveText = live is null ? L.T("Kunde inte läsas", "Could not be read") : L.T($"Just nu (vila): PCIe {live.GenCurrent}.0 x{live.WidthCurrent}, max PCIe {live.GenMax}.0 x{live.WidthMax}", $"Right now (idle): PCIe {live.GenCurrent}.0 x{live.WidthCurrent}, max PCIe {live.GenMax}.0 x{live.WidthMax}");
            return Task.FromResult(Result(CheckStatus.Undetermined, Severity.Info,
                L.T("Ingen mätning under belastning ännu. Spela en stund med övervakningen påslagen och kör analysen igen.", "No measurement under load yet. Play for a while with monitoring on and run the analysis again."),
                Explanation, liveText));
        }

        var measured = L.T($"PCIe {obs.GenCurrent}.0 x{obs.WidthCurrent} (uppmätt {obs.Time:yyyy-MM-dd HH:mm} vid {obs.UtilizationPercent} % belastning)", $"PCIe {obs.GenCurrent}.0 x{obs.WidthCurrent} (measured {obs.Time:yyyy-MM-dd HH:mm} at {obs.UtilizationPercent} % load)");
        var expected = $"PCIe {obs.GenMax}.0 x{obs.WidthMax}";
        if (obs.WidthCurrent < obs.WidthMax)
        {
            return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Medium,
                L.T($"Grafikkortet körs med x{obs.WidthCurrent} i stället för x{obs.WidthMax}.", $"The graphics card runs at x{obs.WidthCurrent} instead of x{obs.WidthMax}."),
                Explanation + L.T(" Lägre bredd kan bero på att kortet sitter i fel plats, att en M.2-disk delar på samma filer, eller att kortet inte sitter i ordentligt.", " A lower width can be caused by the card being in the wrong slot, an M.2 drive sharing the same lanes, or the card not being seated properly."),
                measured, expected, new[]
                {
                    L.T("Kontrollera i moderkortets manual att grafikkortet sitter i den översta, långa PCIe-platsen (oftast märkt PCIE_1 eller PCIEX16_1). Manualen hittar du genom att söka på moderkortets modell (knappen \"Moderkort\" eller \"Minnesmoduler\" nedan visar den) + \"manual\" på tillverkarens webbplats.", "Check in the motherboard manual that the graphics card is in the top, long PCIe slot (usually labelled PCIE_1 or PCIEX16_1). You find the manual by searching for the motherboard model (the \"Motherboard\" or \"Memory modules\" button below shows it) + \"manual\" on the maker's website."),
                    L.T("Läs i manualen om någon M.2-plats delar filer med grafikkortet. Flytta i så fall disken till en annan M.2-plats.", "Read in the manual whether any M.2 slot shares lanes with the graphics card. If so, move the drive to another M.2 slot."),
                    L.T("Stäng av datorn, dra ur strömsladden och tryck fast grafikkortet ordentligt tills spärren klickar.", "Shut down the PC, unplug the power cable and push the graphics card firmly into place until the latch clicks."),
                }));
        }
        if (obs.GenCurrent < obs.GenMax)
        {
            return Task.FromResult(Result(CheckStatus.Ok, Severity.Info,
                L.T($"Grafikkortet körs med PCIe {obs.GenCurrent}.0 x{obs.WidthCurrent}. Kortet klarar {obs.GenMax}.0, men moderkortet eller processorn sätter oftast gränsen och skillnaden i spel är normalt liten.", $"The graphics card runs at PCIe {obs.GenCurrent}.0 x{obs.WidthCurrent}. The card supports {obs.GenMax}.0, but the motherboard or processor usually sets the limit and the difference in games is normally small."),
                Explanation, measured, expected));
        }
        return Task.FromResult(Ok(L.T($"Grafikkortet körs med full länk (PCIe {obs.GenCurrent}.0 x{obs.WidthCurrent}).", $"The graphics card runs at full link (PCIe {obs.GenCurrent}.0 x{obs.WidthCurrent})."), Explanation, measured, expected));
    }
}

public sealed class ResizableBarCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public ResizableBarCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "resizable-bar";
    public override string Category => Categories.HardwareBios;
    public override string Title => "Resizable BAR";

    private static string Explanation =>
        L.T("Resizable BAR (AMD kallar det Smart Access Memory) låter processorn nå hela grafikminnet på en gång. ", "Resizable BAR (AMD calls it Smart Access Memory) lets the processor reach all graphics memory at once. ") +
        L.T("I vissa spel ger det några procent högre bildfrekvens. Det kräver stöd i både grafikkort, moderkort och BIOS.", "In some games it gives a few percent higher frame rate. It needs support in the graphics card, motherboard and BIOS.");

    private static readonly Regex SupportedNvidia = new(@"RTX\s*(30|40|50)\d\d|RTX\s*A\d{4}|RTX\s*\d{4}\s*Ada", RegexOptions.IgnoreCase);

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var dgpu = _ctx.Machine.Gpus.FirstOrDefault(g => !g.IsIntegrated);
        if (dgpu is null) return Task.FromResult(NotApplicable(L.T("Inget separat grafikkort.", "No separate graphics card.")));
        if (dgpu.Vendor != GpuVendor.Nvidia)
        {
            return Task.FromResult(Unknown(L.T("Status kan bara läsas för NVIDIA-kort.", "Status can only be read for NVIDIA cards."), Explanation,
                dgpu.Vendor == GpuVendor.Amd
                    ? new[] { L.T("Öppna AMD Software → Prestanda → Inställning (Tuning) och se om \"Smart Access Memory\" är aktiverat.", "Open AMD Software → Performance → Tuning and see whether \"Smart Access Memory\" is enabled.") }
                    : new[] { L.T("Öppna Intel Graphics Software och se om Resizable BAR visas som aktiverat.", "Open Intel Graphics Software and see whether Resizable BAR is shown as enabled.") }));
        }

        var nv = _ctx.Gpu.GetNvidiaGpus().FirstOrDefault();
        if (nv?.Bar1TotalBytes is not { } bar1 || nv.VramTotalBytes is not { } vram || vram <= 0)
        {
            return Task.FromResult(Unknown(L.T("Status kunde inte läsas från NVIDIA-drivrutinen.", "Status could not be read from the NVIDIA driver."), Explanation,
                new[] { L.T("Öppna NVIDIA Kontrollpanel → Hjälp → Systeminformation och leta efter \"Resizable BAR\".", "Open NVIDIA Control Panel → Help → System Information and look for \"Resizable BAR\".") }));
        }

        var measured = L.T($"BAR1: {bar1 / (1024 * 1024)} MB, grafikminne: {vram / (1024 * 1024)} MB", $"BAR1: {bar1 / (1024 * 1024)} MB, graphics memory: {vram / (1024 * 1024)} MB");
        if (bar1 >= vram * 0.9)
        {
            return Task.FromResult(Ok(L.T("Resizable BAR är på.", "Resizable BAR is on."), Explanation, measured, L.T("På", "On")));
        }
        if (!SupportedNvidia.IsMatch(nv.Name))
        {
            return Task.FromResult(Ok(L.T($"{nv.Name} stöder inte Resizable BAR. Inget att göra.", $"{nv.Name} does not support Resizable BAR. Nothing to do."), Explanation, measured));
        }
        if (_ctx.Machine.IsLaptop)
        {
            return Task.FromResult(Result(CheckStatus.Ok, Severity.Info,
                L.T("Resizable BAR är av. På bärbara datorer styrs det av tillverkaren och går sällan att ändra.", "Resizable BAR is off. On laptops it is controlled by the manufacturer and can rarely be changed."), Explanation, measured, L.T("På", "On")));
        }
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low, L.T("Resizable BAR är avstängt.", "Resizable BAR is off."), Explanation, measured, L.T("På", "On"),
            BiosGuide.ResizableBarSteps(_ctx.Machine.Board)));
    }
}

public sealed class DisplayConnectionCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public DisplayConnectionCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "display-connection";
    public override string Category => Categories.HardwareBios;
    public override string Title => L.T("Skärmkabel och anslutning", "Display cable and connection");

    private static string Explanation =>
        L.T("Skärmen talar om vilka frekvenser den klarar (EDID). Om Windows inte erbjuder de högsta frekvenserna beror det ofta på kabeln ", "The display reports which refresh rates it supports (EDID). If Windows does not offer the highest rates, it is often due to the cable ") +
        L.T("eller porten, t.ex. en äldre HDMI-kabel (HDMI 1.4/2.0) som inte orkar med hög upplösning och hög frekvens samtidigt.", "or port, e.g. an older HDMI cable (HDMI 1.4/2.0) that cannot handle high resolution and high refresh rate at the same time.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var displays = _ctx.Displays.GetDisplays();
        if (displays.Count == 0) return Task.FromResult(Unknown(L.T("Skärmarna kunde inte läsas.", "The displays could not be read.")));

        var findings = new List<(DisplayInfo D, int Offered, int Edid)>();
        var readable = 0;
        foreach (var d in displays)
        {
            if (d.Connection == L.T("Inbyggd skärm", "Built-in display")) continue;
            var edid = EdidInfo.Parse(d.Edid);
            if (edid is null) continue;
            readable++;
            var offered = RefreshRateCheck.BestMode(d)?.RefreshHz ?? d.Current.RefreshHz;
            // Jämför bara i skärmens egen upplösning för att undvika falsklarm.
            if (edid.PreferredWidth != d.Current.Width || edid.PreferredHeight != d.Current.Height) continue;
            var edidMax = (int)Math.Round(Math.Max(edid.RangeMaxHz ?? 0, edid.MaxDetailedRefreshAtPreferred));
            if (edidMax >= offered + 10) findings.Add((d, offered, edidMax));
        }

        if (readable == 0) return Task.FromResult(Unknown(L.T("Skärmens information (EDID) kunde inte läsas.", "The display information (EDID) could not be read.")));
        var measured = string.Join("\n", displays.Select(d => L.T($"{d.MonitorName}: {d.Connection ?? "okänd anslutning"}, max {RefreshRateCheck.BestMode(d)?.RefreshHz ?? d.Current.RefreshHz} Hz erbjuds", $"{d.MonitorName}: {d.Connection ?? "unknown connection"}, max {RefreshRateCheck.BestMode(d)?.RefreshHz ?? d.Current.RefreshHz} Hz offered")));
        if (findings.Count == 0) return Task.FromResult(Ok(L.T("Anslutningen erbjuder skärmens högsta frekvens.", "The connection offers the display's highest refresh rate."), Explanation, measured));

        var f = findings[0];
        var steps = new List<string>();
        if (f.D.Connection == "HDMI")
        {
            steps.Add(L.T("Använd en DisplayPort-kabel om både skärmen och grafikkortet har DisplayPort – det är oftast enklast.", "Use a DisplayPort cable if both the display and the graphics card have DisplayPort – it is usually easiest."));
            steps.Add(L.T("Annars: köp en certifierad \"Ultra High Speed\" HDMI-kabel (HDMI 2.1) och använd skärmens HDMI 2.1-port om den har en.", "Otherwise: buy a certified \"Ultra High Speed\" HDMI cable (HDMI 2.1) and use the display's HDMI 2.1 port if it has one."));
        }
        else
        {
            steps.Add(L.T("Byt till en certifierad DisplayPort-kabel (DP 1.4 eller nyare, VESA-certifierad).", "Switch to a certified DisplayPort cable (DP 1.4 or newer, VESA certified)."));
        }
        steps.Add(L.T("Anslut kabeln direkt till grafikkortet, utan adapter eller dockningsstation.", "Connect the cable directly to the graphics card, without an adapter or docking station."));
        steps.Add(L.T("Kontrollera i skärmens egen meny att eventuell överklockning eller \"DP 1.2/1.4\"-läge är rätt inställt.", "Check in the display's own menu that any overclocking or \"DP 1.2/1.4\" mode is set correctly."));
        steps.Add(L.T("Kör NightSight igen och låt \"Fixa automatiskt\" välja den högsta frekvensen.", "Run NightSight again and let \"Fix automatically\" choose the highest refresh rate."));
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Medium,
            L.T($"{f.D.MonitorName} anger upp till {f.Edid} Hz, men anslutningen ({f.D.Connection ?? "okänd"}) erbjuder bara {f.Offered} Hz.", $"{f.D.MonitorName} reports up to {f.Edid} Hz, but the connection ({f.D.Connection ?? "unknown"}) only offers {f.Offered} Hz."),
            Explanation, measured, $"{f.Edid} Hz", steps));
    }
}

public sealed class VariableRefreshCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public VariableRefreshCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "vrr";
    public override string Category => Categories.HardwareBios;
    public override string Title => "G-Sync / FreeSync";

    private static string Explanation =>
        L.T("G-Sync och FreeSync låter skärmen följa spelets bildfrekvens. Det tar bort \"tearing\" (bilden delas) och hackighet utan ", "G-Sync and FreeSync let the display follow the game's frame rate. That removes \"tearing\" (the picture splits) and stutter without ") +
        L.T("den fördröjning som vanlig V-Sync ger. Om skärmen stöder det bör det vara påslaget.", "the latency that regular V-Sync adds. If the display supports it, it should be turned on.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var displays = _ctx.Displays.GetDisplays();
        var capable = new List<string>();
        foreach (var d in displays)
        {
            var e = EdidInfo.Parse(d.Edid);
            if (e is null) continue;
            var wideRange = e.RangeMinHz is { } min && e.RangeMaxHz is { } max && max - min >= 30 && min <= 60;
            if (e.HasAmdFreeSyncBlock || e.HasHdmiVrr || wideRange)
            {
                capable.Add(e.RangeMinHz is not null ? $"{d.MonitorName} ({e.RangeMinHz}–{e.RangeMaxHz} Hz)" : d.MonitorName);
            }
        }

        var vendor = _ctx.Machine.Gpus.FirstOrDefault(g => !g.IsIntegrated)?.Vendor ?? _ctx.Machine.Gpus.FirstOrDefault()?.Vendor ?? GpuVendor.Unknown;
        IReadOnlyList<string> steps = vendor switch
        {
            GpuVendor.Nvidia => new[]
            {
                L.T("Slå på FreeSync/Adaptive Sync i skärmens egen meny.", "Turn on FreeSync/Adaptive Sync in the display's own menu."),
                L.T("Öppna NVIDIA Kontrollpanel → Visning → Konfigurera G-SYNC.", "Open NVIDIA Control Panel → Display → Set up G-SYNC."),
                L.T("Kryssa i \"Aktivera G-SYNC, G-SYNC Compatible\" och välj \"Aktivera för helskärmsläge\".", "Tick \"Enable G-SYNC, G-SYNC Compatible\" and choose \"Enable for full screen mode\"."),
            },
            GpuVendor.Amd => new[]
            {
                L.T("Slå på FreeSync/Adaptive Sync i skärmens egen meny.", "Turn on FreeSync/Adaptive Sync in the display's own menu."),
                L.T("Öppna AMD Software → Inställningar (kugghjulet) → Bildskärm.", "Open AMD Software → Settings (the gear) → Display."),
                L.T("Slå på \"AMD FreeSync\".", "Turn on \"AMD FreeSync\"."),
            },
            _ => new[]
            {
                L.T("Slå på FreeSync/Adaptive Sync i skärmens egen meny.", "Turn on FreeSync/Adaptive Sync in the display's own menu."),
                L.T("Öppna Inställningar → System → Bildskärm → Grafik och slå på \"Variabel uppdateringsfrekvens\" om det finns.", "Open Settings → System → Display → Graphics and turn on \"Variable refresh rate\" if it is there."),
            },
        };

        if (capable.Count == 0)
        {
            return Task.FromResult(Result(CheckStatus.Undetermined, Severity.Info,
                L.T("Kunde inte se om skärmen stöder G-Sync/FreeSync.", "Could not tell whether the display supports G-Sync/FreeSync."), Explanation, steps: steps));
        }
        return Task.FromResult(Result(CheckStatus.Undetermined, Severity.Info,
            L.T($"Skärmen stöder troligen variabel frekvens: {string.Join(", ", capable)}. Om det är påslaget kan inte läsas – kontrollera med stegen nedan.", $"The display probably supports variable refresh rate: {string.Join(", ", capable)}. Whether it is turned on cannot be read – check with the steps below."),
            Explanation, string.Join("\n", capable), L.T("Påslaget", "On"), steps));
    }
}
