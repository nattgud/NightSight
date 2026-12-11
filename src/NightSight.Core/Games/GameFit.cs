using System.Globalization;
using System.Text.RegularExpressions;
using NightSight.Core.Platform;

namespace NightSight.Core.Games;

public sealed record GameSpec(string? Cpu, string? Gpu, double? RamGb, double? DiskGb);

public sealed record GameInfo(string Title, DateTime? Released, int? SteamId, string? WikiPage, string? Image, GameSpec? Min, GameSpec? Rec);

/// <summary>Datorns delar i en form som går att jämföra med spelkrav.</summary>
public sealed record PcSpec(string CpuName, string GpuName, double? RamGb, double? FreeDiskGb)
{
    public static PcSpec Read(SystemContext ctx)
    {
        var cpu = ctx.Wmi.Query("SELECT Name FROM Win32_Processor").FirstOrDefault()?.Str("Name")?.Trim() ?? "";
        var gpu = ctx.Machine.Gpus.OrderByDescending(g => PartScore.Gpus(g.Name).FirstOrDefault()?.Score ?? 0).FirstOrDefault()?.Name ?? "";
        var ram = ctx.Wmi.Query("SELECT Capacity FROM Win32_PhysicalMemory").Sum(m => m.Long("Capacity") ?? 0) / 1073741824.0;
        double? disk = null;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d is { DriveType: DriveType.Fixed, IsReady: true }) disk = Math.Max(disk ?? 0, d.AvailableFreeSpace / 1073741824.0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return new PcSpec(cpu, gpu, ram > 0 ? ram : null, disk);
    }
}

public enum Fit { Unsure, Yes, No }

public enum Verdict { Unsure, Great, Playable, Below }

public sealed record FitRow(string Name, string Have, string? Min, string? Rec, Fit MinFit, Fit RecFit);

public sealed record GameVerdict(Verdict Verdict, IReadOnlyList<FitRow> Rows, string Summary)
{
    public string Text => Verdict switch
    {
        Verdict.Great => L.T("BÖR FLYTA BRA", "SHOULD RUN WELL"),
        Verdict.Playable => L.T("BÖR GÅ ATT SPELA", "SHOULD BE PLAYABLE"),
        Verdict.Below => L.T("UNDER KRAVEN", "BELOW REQUIREMENTS"),
        _ => L.T("KAN INTE AVGÖRAS", "CANNOT TELL"),
    };
}

/// <summary>Jämför ett spels krav med datorn. Osäkra fall blir alltid "kan inte avgöras", aldrig en gissning.</summary>
public static partial class GameFit
{
    private const double Margin = 1.10;
    // Inom samma märke är uppskattningarna säkrare.
    private const double SameBrandMargin = 1.03;

    internal static Fit Compare(Part? have, IReadOnlyList<Part> need)
    {
        if (have is null || need.Count == 0) return Fit.Unsure;
        var same = need.Where(n => n.Brand == have.Brand).ToList();
        var options = same.Count > 0 ? same : need;
        var high = options.Max(n => n.Score);
        var low = options.Min(n => n.Score);
        // Alla kort i kravet har ray tracing men inte datorns: spelet kan kräva det.
        var missingRayTracing = need.All(n => n.RayTracing) && !have.RayTracing;
        if (!missingRayTracing && !options.Any(n => n.Floor) && (have.Score >= high * (same.Count > 0 ? SameBrandMargin : Margin) || (same.Count > 0 && have.Score == high))) return Fit.Yes;
        return !have.Floor && have.Score * Margin <= low ? Fit.No : Fit.Unsure;
    }

    internal static Fit Amount(double? have, double? need) =>
        have is null || need is null ? Fit.Unsure : have >= need * 0.93 ? Fit.Yes : Fit.No;

    public static GameVerdict Judge(GameInfo game, PcSpec pc)
    {
        var cpu = PartScore.Cpus(pc.CpuName).FirstOrDefault();
        var gpu = PartScore.Gpus(pc.GpuName).FirstOrDefault();
        var rows = new List<FitRow>
        {
            new(L.T("Grafikkort", "Graphics card"), Or(pc.GpuName), game.Min?.Gpu, game.Rec?.Gpu,
                Compare(gpu, PartScore.Gpus(game.Min?.Gpu)), Compare(gpu, PartScore.Gpus(game.Rec?.Gpu))),
            new("Processor", Or(pc.CpuName), game.Min?.Cpu, game.Rec?.Cpu,
                Compare(cpu, PartScore.Cpus(game.Min?.Cpu)), Compare(cpu, PartScore.Cpus(game.Rec?.Cpu))),
            new(L.T("Minne", "Memory"), Gb(pc.RamGb) ?? "?", Gb(game.Min?.RamGb), Gb(game.Rec?.RamGb),
                Amount(pc.RamGb, game.Min?.RamGb), Amount(pc.RamGb, game.Rec?.RamGb)),
        };
        var min = Level(rows, r => r.Min, r => r.MinFit);
        var rec = Level(rows, r => r.Rec, r => r.RecFit);
        var verdict = min == Fit.No ? Verdict.Below : rec == Fit.Yes ? Verdict.Great : min == Fit.Yes ? Verdict.Playable : Verdict.Unsure;
        var summary = verdict switch
        {
            Verdict.Great => L.T("Datorn klarar de rekommenderade kraven.", "The PC meets the recommended requirements."),
            Verdict.Playable => L.T("Datorn klarar minimikraven. Du kan behöva sänka grafiken.", "The PC meets the minimum requirements. You may need to lower the graphics settings."),
            Verdict.Below => L.T("Under minimikraven: ", "Below the minimum: ") + string.Join(", ", rows.Where(r => r.MinFit == Fit.No).Select(r => r.Name.ToLowerInvariant())) + ".",
            _ when game.Min is null && game.Rec is null => L.T("Spelets krav är inte angivna.", "The game's requirements are not listed."),
            _ => L.T("Datorn ligger nära gränsen, eller så är kraven otydliga. Jämför själv nedan.", "The PC is close to the limit, or the requirements are unclear. Compare for yourself below."),
        };
        if ((game.Rec?.DiskGb ?? game.Min?.DiskGb) is { } disk)
        {
            rows.Add(new(L.T("Ledigt utrymme", "Free space"), Gb(pc.FreeDiskGb) ?? "?", Gb(game.Min?.DiskGb), Gb(game.Rec?.DiskGb),
                Amount(pc.FreeDiskGb, game.Min?.DiskGb), Amount(pc.FreeDiskGb, game.Rec?.DiskGb)));
            // Utrymme går att frigöra och påverkar därför inte omdömet.
            if (pc.FreeDiskGb < disk) summary += " " + L.T($"Du behöver frigöra utrymme: spelet tar {disk:0} GB.", $"You need to free up space: the game takes {disk:0} GB.");
        }
        return new GameVerdict(verdict, rows, summary);
    }

    /// <summary>Nej om något ligger under. Ja bara om grafikkort, processor och minne alla klarar kravet.</summary>
    private static Fit Level(IReadOnlyList<FitRow> rows, Func<FitRow, string?> need, Func<FitRow, Fit> fit)
    {
        if (rows.Any(r => fit(r) == Fit.No)) return Fit.No;
        return rows.All(r => fit(r) == Fit.Yes || (r == rows[2] && need(r) is null)) ? Fit.Yes : Fit.Unsure;
    }

    private static string Or(string s) => s.Length > 0 ? s : "?";
    private static string? Gb(double? v) => v is { } x ? $"{x:0} GB" : null;

    internal static double? ParseGb(string? s)
    {
        if (s is null || Size().Match(s) is not { Success: true } m) return null;
        var v = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        return m.Groups[2].Value.ToUpperInvariant() switch { "T" => v * 1024, "M" => v / 1024, _ => v };
    }

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*([TGM])B", RegexOptions.IgnoreCase)]
    private static partial Regex Size();
}
