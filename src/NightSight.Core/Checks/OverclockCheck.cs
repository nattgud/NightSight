using NightSight.Core.Hardware;
using NightSight.Core.Models;
using NightSight.Core.Platform;

namespace NightSight.Core.Checks;

/// <summary>
/// Är grafikkortet överklockat, och finns det tecken på att det är instabilt? Endast läsning –
/// NightSight ändrar aldrig klockfrekvenser.
/// </summary>
public sealed class GpuOverclockCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public GpuOverclockCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "gpu-overclock";
    public override string Category => Categories.HardwareBios;
    public override string Title => L.T("Överklockning av grafikkortet", "Graphics card overclock");

    /// <summary>Kända överklockningsprogram (processnamn utan .exe).</summary>
    public static readonly IReadOnlyDictionary<string, string> Tools = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["MSIAfterburner"] = "MSI Afterburner",
        ["PrecisionX_x64"] = "EVGA Precision X1",
        ["GPUTweakII"] = "ASUS GPU Tweak II",
        ["GPUTweakIII"] = "ASUS GPU Tweak III",
        ["nvidiaInspector"] = "NVIDIA Inspector",
        ["AorusEngine"] = "Aorus Engine",
        ["ThunderMaster"] = "Palit ThunderMaster",
        ["FireStorm"] = "Zotac FireStorm",
    };

    private static string Explanation =>
        L.T("Överklockning betyder att grafikkortet körs snabbare än fabriksinställningen. Det ger lite mer prestanda men kan göra spel instabila: ",
            "Overclocking means the graphics card runs faster than the factory setting. It gives a bit more performance but can make games unstable: ") +
        L.T("krascher till skrivbordet, svarta skärmar eller att grafikdrivrutinen startar om. NightSight ändrar aldrig klockfrekvenser.",
            "crashes to desktop, black screens or the graphics driver restarting. NightSight never changes clock speeds.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var gpus = _ctx.Gpu.GetNvidiaGpus();
        var tools = _ctx.Processes.GetProcesses().Select(p => Tools.TryGetValue(p.Name, out var n) ? n : null)
            .Where(n => n is not null).Distinct().ToList();
        var clocks = gpus.Select(g => (g.Name, g.Clocks)).Where(x => x.Clocks is not null).ToList();
        var offset = clocks.FirstOrDefault(x => x.Clocks!.IsOffset);

        var measured = string.Join("\n", clocks.Select(x => $"{x.Name}: {HardwareInventory.OffsetText(x.Clocks!)}"));
        if (tools.Count > 0) measured += (measured.Length > 0 ? "\n" : "") + L.T("Körs nu: ", "Running now: ") + string.Join(", ", tools);

        if (offset.Clocks is null)
        {
            if (clocks.Count == 0 && tools.Count == 0) return Task.FromResult(NotApplicable(L.T("Klockfrekvenserna kan bara läsas på NVIDIA-kort.", "Clock speeds can only be read on NVIDIA cards.")));
            return Task.FromResult(Ok(tools.Count > 0
                    ? L.T($"Ingen klockoffset hittades, men {string.Join(", ", tools)} körs och kan ändra klockorna.", $"No clock offset was found, but {string.Join(", ", tools)} is running and can change the clocks.")
                    : L.T("Grafikkortet körs med fabriksinställningar.", "The graphics card runs at factory settings."),
                Explanation, measured));
        }

        // Överklockat. Problem bara om det finns tecken på instabilitet.
        var window = TimeSpan.FromDays(30);
        int resets = 0, crashes = 0;
        try
        {
            resets = EventQueries.Read(_ctx.EventLog, EventQueries.DisplayReset, window).Count;
            crashes = EventQueries.Read(_ctx.EventLog, EventQueries.BugCheck, window).Count;
        }
        catch
        {
            // Händelseloggen är bara en bonus här.
        }
        var tool = tools.FirstOrDefault() ?? L.T("överklockningsprogrammet", "the overclocking program");
        var steps = new[]
        {
            L.T($"Öppna {tool} och klicka på knappen för att återställa (oftast ett runt pil-ikon eller \"Reset\"). Klicka sedan på \"Apply\"/\"Verkställ\".",
                $"Open {tool} and click the reset button (usually a circular arrow icon or \"Reset\"). Then click \"Apply\"."),
            L.T("Spela som vanligt i några dagar. Försvinner krascherna var det överklockningen.", "Play as usual for a few days. If the crashes go away, it was the overclock."),
            L.T("Vill du behålla överklockningen: sänk kärnans offset med 25–50 MHz i taget tills spelen är stabila.", "If you want to keep the overclock: lower the core offset by 25–50 MHz at a time until games are stable."),
            L.T("Starta inte överklockningsprogrammet med Windows om du vill att datorn ska vara stabil (Inställningar → Appar → Start).", "Do not start the overclocking program with Windows if you want the PC to be stable (Settings → Apps → Startup)."),
        };
        if (resets + crashes > 0)
        {
            measured += "\n" + L.T($"Senaste 30 dagarna: {resets} drivrutinsomstarter, {crashes} blåskärmar", $"Last 30 days: {resets} driver resets, {crashes} blue screens");
            return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Medium,
                L.T("Grafikkortet är överklockat och datorn har haft krascher – överklockningen kan vara orsaken.", "The graphics card is overclocked and the PC has had crashes – the overclock may be the cause."),
                Explanation, measured, L.T("Fabriksinställning eller stabil överklockning", "Factory settings or a stable overclock"), steps));
        }
        return Task.FromResult(Ok(L.T("Grafikkortet är överklockat, och inga krascher har loggats. Det ser stabilt ut.", "The graphics card is overclocked and no crashes have been logged. It looks stable."),
            Explanation, measured));
    }
}
