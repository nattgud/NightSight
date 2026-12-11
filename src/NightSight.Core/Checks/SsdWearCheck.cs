using NightSight.Core.Models;
using NightSight.Core.Platform;

namespace NightSight.Core.Checks;

public sealed class SsdWearCheck : CheckBase
{
    private readonly SystemContext _ctx;
    public SsdWearCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "ssd-wear";
    public override string Category => Categories.Storage;
    public override string Title => L.T("SSD-slitage", "SSD wear");

    private const double HighPerDayGb = 150;

    private static string Explanation => L.T(
        "En SSD tål en viss mängd skrivningar. Disken räknar själv hur stor del av livslängden som är förbrukad. Vid vanlig användning räcker den oftast längre än resten av datorn. NightSight säger också till om ett program skriver onormalt mycket ett helt dygn.",
        "An SSD can take a certain amount of writes. The disk itself counts how much of its lifetime is used. With normal use it usually outlasts the rest of the PC. NightSight also tells you if a program writes abnormally much for a whole day.");

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct) => Task.FromResult(Evaluate(_ctx.Ssd?.Read() ?? [], _ctx.Clock.Uptime));

    internal CheckResult Evaluate(IReadOnlyList<SsdInfo> disks, TimeSpan uptime)
    {
        if (disks.Count == 0) return NotApplicable(L.T("Ingen SSD hittades.", "No SSD was found."));
        double? PerDay(SsdInfo d) => d.WrittenSinceBoot is { } b && uptime >= TimeSpan.FromDays(2) ? b / 1e9 / uptime.TotalDays : null;
        var measured = string.Join("\n", disks.Select(d => d.Name + ": " + string.Join(" · ", new[]
        {
            d.WearPercent is { } w ? L.T($"{w} % av livslängden använd", $"{w} % of lifetime used") : L.T("disken rapporterar inte slitage", "the disk does not report wear"),
            d.WrittenTb is { } t ? L.T($"{t:0.0} TB skrivet totalt", $"{t:0.0} TB written in total") : null,
            PerDay(d) is { } g ? L.T($"cirka {g:0} GB per dag sedan datorn startade", $"about {g:0} GB per day since the PC started") : null,
        }.OfType<string>())));
        var expected = L.T("Under 80 % använt", "Below 80 % used");
        var worst = disks.MaxBy(d => d.WearPercent ?? -1)!;
        string[] backup =
        [
            L.T("Säkerhetskopiera viktiga filer till en annan disk eller molntjänst.", "Back up important files to another disk or cloud service."),
            L.T("Planera för att byta disken.", "Plan to replace the disk."),
        ];
        if (worst.WearPercent >= 95) return Result(CheckStatus.Problem, Severity.High, L.T($"{worst.Name} är nästan utsliten.", $"{worst.Name} is almost worn out."), Explanation, measured, expected, backup);
        if (worst.WearPercent >= 80) return Result(CheckStatus.ImprovementPossible, Severity.Medium, L.T($"{worst.Name} har använt {worst.WearPercent} % av sin livslängd.", $"{worst.Name} has used {worst.WearPercent} % of its lifetime."), Explanation, measured, expected, backup);
        if (disks.FirstOrDefault(d => PerDay(d) >= HighPerDayGb) is { } busy)
        {
            return Result(CheckStatus.ImprovementPossible, Severity.Low, L.T($"{busy.Name} tar emot ovanligt mycket skrivningar.", $"{busy.Name} receives unusually many writes."), Explanation, measured, L.T($"Under {HighPerDayGb:0} GB per dag", $"Below {HighPerDayGb:0} GB per day"),
            [
                L.T("Öppna Aktivitetshanteraren → Prestanda → Öppna Resursövervakaren → Disk och sortera på Skriva.", "Open Task Manager → Performance → Open Resource Monitor → Disk and sort by Write."),
                L.T("Vanliga orsaker är ständig skärminspelning, loggning eller för lite arbetsminne.", "Common causes are constant screen recording, logging or too little memory."),
            ]);
        }
        return worst.WearPercent is { } ok
            ? Ok(L.T($"Lite slitage: högst {ok} % av livslängden är använd.", $"Little wear: at most {ok} % of the lifetime is used."), Explanation, measured, expected)
            : Unknown(L.T("Diskarna rapporterar inte slitage på ett sätt som går att läsa här.", "The disks do not report wear in a way that can be read here."));
    }
}
