using NightSight.Core.Models;
using NightSight.Core.Platform;

namespace NightSight.Core.Checks;

public sealed class LaptopGpuPreferenceCheck : CheckBase
{
    private readonly SystemContext _ctx;
    private readonly GameLibraryFinder _games;

    public LaptopGpuPreferenceCheck(SystemContext ctx, GameLibraryFinder games)
    {
        _ctx = ctx;
        _games = games;
    }

    public override string Id => "laptop-gpu-preference";
    public override string Category => Categories.Laptop;
    public override string Title => L.T("Grafikkort som används för spel", "Graphics card used for games");

    internal const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences";

    private static string Explanation =>
        L.T("Bärbara datorer med två grafikkort (inbyggd + separat) väljer automatiskt vilket som används. ", "Laptops with two graphics cards (integrated + separate) choose automatically which one is used. ") +
        L.T("I Windows grafikinställningar kan ett spel ha tvingats till det inbyggda, strömsnåla kortet – då går spelet mycket långsammare.", "In Windows graphics settings a game may have been forced to the integrated, power-saving card – then the game runs much slower.");

    internal static int? ParsePreference(string? data)
    {
        if (string.IsNullOrEmpty(data)) return null;
        foreach (var part in data.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim().Equals("GpuPreference", StringComparison.OrdinalIgnoreCase) && int.TryParse(kv[1], out var v)) return v;
        }
        return null;
    }

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        if (!_ctx.Machine.IsLaptop || !_ctx.Machine.IsHybridGraphics)
        {
            return Task.FromResult(NotApplicable(L.T("Gäller bara bärbara datorer med två grafikkort.", "Only applies to laptops with two graphics cards.")));
        }

        var libraries = _games.FindLibraries().Select(l => l.Path).ToList();
        var powerSaving = new List<string>();
        foreach (var name in _ctx.Registry.GetValueNames(RegHive.CurrentUser, Key))
        {
            if (name.Equals("DirectXUserGlobalSettings", StringComparison.OrdinalIgnoreCase)) continue;
            var pref = ParsePreference(_ctx.Registry.GetValue(RegHive.CurrentUser, Key, name) as string);
            if (pref != 1) continue;
            var isGame = libraries.Any(l => name.StartsWith(l, StringComparison.OrdinalIgnoreCase));
            if (isGame) powerSaving.Add(Path.GetFileNameWithoutExtension(name));
        }

        var dgpu = _ctx.Machine.Gpus.First(g => !g.IsIntegrated).Name;
        if (powerSaving.Count == 0)
        {
            return Task.FromResult(Ok(L.T($"Inga spel är tvingade till det inbyggda grafikkortet. Windows väljer {dgpu} automatiskt för spel.", $"No games are forced to the integrated graphics card. Windows picks {dgpu} automatically for games."), Explanation));
        }

        return Task.FromResult(Result(CheckStatus.Problem, Severity.High,
            L.T($"{powerSaving.Count} spel är inställda på att använda det strömsnåla grafikkortet.", $"{powerSaving.Count} game(s) are set to use the power-saving graphics card."), Explanation,
            string.Join("\n", powerSaving), L.T($"Hög prestanda ({dgpu})", $"High performance ({dgpu})"), new[]
            {
                L.T("Öppna Inställningar → System → Bildskärm → Grafik.", "Open Settings → System → Display → Graphics."),
                L.T($"Klicka på spelet ({string.Join(", ", powerSaving.Take(3))}) och välj \"Alternativ\".", $"Click the game ({string.Join(", ", powerSaving.Take(3))}) and choose \"Options\"."),
                L.T("Välj \"Hög prestanda\" och klicka på Spara.", "Choose \"High performance\" and click Save."),
            }));
    }
}

public sealed class LaptopPowerSourceCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public LaptopPowerSourceCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "laptop-power";
    public override string Category => Categories.Laptop;
    public override string Title => L.T("Batteri och energisparläge", "Battery and battery saver");

    private static readonly Guid BetterBattery = new("961cc777-2547-4f9d-8174-7d86181b8a7a");

    private static string Explanation =>
        L.T("På batteri sänker bärbara datorer processorns och grafikkortets prestanda kraftigt för att batteriet ska räcka längre. ", "On battery, laptops lower the processor's and graphics card's performance a lot so the battery lasts longer. ") +
        L.T("Energisparläget sänker det ännu mer. För bäst prestanda i spel ska laddaren vara ansluten.", "Battery saver lowers it even more. For the best gaming performance the charger should be connected.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        if (!_ctx.Machine.IsLaptop) return Task.FromResult(NotApplicable(L.T("Gäller bara bärbara datorer.", "Only applies to laptops.")));
        var s = _ctx.Power.GetStatus();
        if (!s.HasBattery) return Task.FromResult(NotApplicable(L.T("Inget batteri hittades.", "No battery found.")));

        if (s.BatterySaverOn)
        {
            return Task.FromResult(Result(CheckStatus.Problem, Severity.Medium, L.T("Energisparläget är på.", "Battery saver is on."), Explanation,
                L.T("Energisparläge på", "Battery saver on") + (s.BatteryPercent is { } p ? $" ({p} % {L.T("batteri", "battery")})" : ""), L.T("Energisparläge av", "Battery saver off"), new[]
                {
                    L.T("Anslut laddaren.", "Connect the charger."),
                    L.T("Öppna Inställningar → System → Ström och batteri → Energisparläge och stäng av det.", "Open Settings → System → Power & battery → Battery saver and turn it off."),
                }));
        }
        if (!s.OnAc)
        {
            return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Medium, L.T("Datorn körs på batteri.", "The PC is running on battery."), Explanation,
                L.T("Batteri", "Battery") + (s.BatteryPercent is { } p ? $" ({p} %)" : ""), L.T("Laddare ansluten", "Charger connected"), new[]
                {
                    L.T("Anslut laddaren när du spelar. Använd helst originalladdaren – en svagare USB-C-laddare kan också begränsa prestandan.", "Connect the charger when you play. Preferably use the original charger – a weaker USB-C charger can also limit performance."),
                }));
        }
        if (s.OverlayScheme == BetterBattery)
        {
            return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low, L.T("Energiläget är inställt på bättre batteritid.", "The power mode is set to better battery life."), Explanation,
                L.T("Bästa energieffektivitet", "Best power efficiency"), L.T("Balanserad eller Bästa prestanda", "Balanced or Best performance"), new[]
                {
                    L.T("Öppna Inställningar → System → Ström och batteri.", "Open Settings → System → Power & battery."),
                    L.T("Under \"Energiläge\", välj \"Bästa prestanda\" när laddaren är ansluten.", "Under \"Power mode\", choose \"Best performance\" when the charger is connected."),
                }));
        }
        return Task.FromResult(Ok(L.T("Laddaren är ansluten och energisparläget är av.", "The charger is connected and battery saver is off."), Explanation, L.T("Laddare ansluten", "Charger connected")));
    }
}
