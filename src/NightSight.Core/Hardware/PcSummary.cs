using NightSight.Core.Models;
using NightSight.Core.Platform;
using Serilog;

namespace NightSight.Core.Hardware;

/// <summary>En rad i översiktens "Datorn"-ruta. Key kopplar raden till analysens kontroller.</summary>
public sealed record SummaryRow(string Key, string Label, string Value);

/// <summary>Kort sammanfattning av datorn: modell, processor, minne, grafik, diskar och Windows.</summary>
public static class PcSummary
{
    public const string Model = "model", Cpu = "cpu", Memory = "memory", Gpu = "gpu", Disks = "disks", Windows = "windows";

    /// <summary>Vilka kontroller som säger något om respektive del.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Checks = new Dictionary<string, string[]>
    {
        [Model] = ["chipset-driver", "laptop-power"],
        [Cpu] = ["events-whea"],
        [Memory] = ["ram-speed", "ram-channels", "pagefile"],
        [Gpu] = ["gpu-driver", "events-display-reset", "display-on-igpu", "pcie-link", "resizable-bar", "gpu-overclock", "laptop-gpu-preference"],
        [Disks] = ["disk-health", "events-disk", "disk-space", "games-on-hdd", "cleanable-space"],
        [Windows] = ["events-bugcheck", "pending-reboot", "uptime", "memory-integrity", "defender-threats", "antivirus", "startup-programs"],
    };

    /// <summary>
    /// Sämsta synliga resultatet för en del, och kontrollen som gav det. Null om analysen inte sagt något om delen.
    /// Ordning: Problem, Kan förbättras, OK, Kunde inte avgöras.
    /// </summary>
    public static (CheckStatus Status, string CheckId)? StatusFor(string key, IEnumerable<CheckResult> results)
    {
        if (!Checks.TryGetValue(key, out var ids)) return null;
        static int Rank(CheckStatus s) => s switch { CheckStatus.Problem => 0, CheckStatus.ImprovementPossible => 1, CheckStatus.Ok => 2, _ => 3 };
        var worst = results.Where(r => !r.Hidden && ids.Contains(r.CheckId)).OrderBy(r => Rank(r.Status)).FirstOrDefault();
        return worst is null ? null : (worst.Status, worst.CheckId);
    }

    public static IReadOnlyList<SummaryRow> Collect(SystemContext ctx)
    {
        var rows = new List<SummaryRow>();
        void Add(string key, string label, Func<string?> value)
        {
            string? v = null;
            try { v = value(); }
            catch (Exception ex) { Log.Debug(ex, "Sammanfattningen för {Key} kunde inte läsas", key); }
            rows.Add(new(key, label, string.IsNullOrWhiteSpace(v) ? HardwareInventory.Unreadable : v));
        }

        var laptop = SafeLaptop(ctx);
        // På bärbara säger modellnamnet mest. På stationära är moderkortet det man behöver för BIOS och drivrutiner.
        if (laptop) Add(Model, L.T("Modell", "Model"), () => ModelText(ctx.Wmi));
        else Add(Model, L.T("Moderkort", "Motherboard"), () => Value(HardwareInventory.Board(ctx.Wmi), 0));
        Add(Cpu, L.T("Processor", "Processor"), () => CpuText(ctx.Wmi));
        Add(Memory, L.T("Minne", "Memory"), () => MemoryText(ctx.Wmi));
        Add(Gpu, L.T("Grafik", "Graphics"), () => GpuText(ctx));
        Add(Disks, L.T("Diskar", "Drives"), () => DiskText(ctx.Wmi));
        Add(Windows, "Windows", () => HardwareInventory.Computer(ctx.Wmi).FirstOrDefault(r => r.Label == "Windows")?.Value);
        return rows;
    }

    private static bool SafeLaptop(SystemContext ctx)
    {
        try { return ctx.Machine.IsLaptop; } catch { return false; }
    }

    private static string? Value(List<HardwareRow> rows, int index) => rows.Count > index ? rows[index].Value : null;

    /// <summary>Kort modellnamn, t.ex. "ASUS TUF Gaming A15" i stället för "ASUSTeK COMPUTER INC. … FA507NVR_FA507NVR".</summary>
    internal static string? ModelText(IWmi wmi)
    {
        var cs = wmi.Query("SELECT Manufacturer, Model, SystemFamily FROM Win32_ComputerSystem").FirstOrDefault();
        if (cs is null) return null;
        var maker = ShortMaker(cs.Str("Manufacturer"));
        var family = Clean(cs.Str("SystemFamily"));
        var model = Clean(cs.Str("Model"));
        // SystemFamily är oftast det namn som står på datorn; Model är ofta en intern kod.
        var name = !IsJunk(family) ? family : model;
        if (IsJunk(name)) return maker.Length > 0 ? maker : null;
        return maker.Length > 0 && !name.Contains(maker, StringComparison.OrdinalIgnoreCase) ? $"{maker} {name}" : name;
    }

    private static string Clean(string? s) => string.IsNullOrWhiteSpace(s) ? "" : System.Text.RegularExpressions.Regex.Replace(s.Trim(), @"\s{2,}", " ");

    private static bool IsJunk(string? s) => string.IsNullOrWhiteSpace(s)
        || s.Trim() is "To Be Filled By O.E.M." or "Default string" or "System Product Name" or "System manufacturer" or "Not Specified" or "Unknown" or "None";

    internal static string ShortMaker(string? maker)
    {
        var m = Clean(maker);
        if (IsJunk(m)) return "";
        var map = new (string Match, string Name)[]
        {
            ("ASUSTeK", "ASUS"), ("Micro-Star", "MSI"), ("Hewlett-Packard", "HP"), ("HP", "HP"), ("Dell", "Dell"), ("LENOVO", "Lenovo"),
            ("Acer", "Acer"), ("Gigabyte", "Gigabyte"), ("Razer", "Razer"), ("Microsoft", "Microsoft"), ("Samsung", "Samsung"), ("Alienware", "Alienware"),
        };
        foreach (var (match, name) in map)
            if (m.StartsWith(match, StringComparison.OrdinalIgnoreCase)) return name;
        return m;
    }

    internal static string? CpuText(IWmi wmi)
    {
        var rows = HardwareInventory.Cpu(wmi);
        var model = rows.FirstOrDefault()?.Value;
        if (model is null) return null;
        var cores = rows.FirstOrDefault(r => r.Label == L.T("Kärnor / trådar", "Cores / threads"))?.Value.Split('/')[0].Trim();
        return cores is null ? model : $"{model} · {cores} {L.T("kärnor", "cores")}";
    }

    internal static string? MemoryText(IWmi wmi)
    {
        var rows = HardwareInventory.Memory(wmi);
        if (rows.Count < 2) return null;
        var total = rows[0].Value.Split('·')[0].Trim();
        // Typ och hastighet från första modulen, t.ex. "DDR5 · 4800 MT/s".
        var parts = rows[1].Value.Split('·').Select(p => p.Trim()).ToList();
        var type = parts.FirstOrDefault(p => p.StartsWith("DDR") || p.StartsWith("LPDDR"));
        var speed = parts.FirstOrDefault(p => p.Contains("MT/s"))?.Split('(')[0].Trim();
        return string.Join(" · ", new[] { total, type, speed }.Where(x => !string.IsNullOrEmpty(x)));
    }

    internal static string? GpuText(SystemContext ctx)
    {
        var lines = HardwareInventory.Gpus(ctx).Where(r => !r.Label.StartsWith(' '))
            .Select(r => r.Value.Split('·')[0].Trim() is { } first && first.EndsWith("VRAM") ? $"{r.Label} · {first.Replace(" VRAM", "")}" : r.Label)
            .ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    internal static string? DiskText(IWmi wmi)
    {
        var lines = HardwareInventory.Disks(wmi).Select(r =>
        {
            var name = r.Label.Contains('·') ? r.Label[(r.Label.IndexOf('·') + 1)..].Trim() : r.Label;
            var parts = r.Value.Split('·').Select(p => p.Trim()).ToList();
            var healthy = L.T("Frisk", "Healthy");
            // "Frisk" utelämnas – statusikonen visar det. Andra hälsolägen står kvar.
            var info = string.Join(" · ", parts.Where(p => p != healthy));
            return info.Length == 0 ? name : $"{name} · {info}";
        }).ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }
}
