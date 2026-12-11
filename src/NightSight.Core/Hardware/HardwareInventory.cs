using System.Globalization;
using Serilog;
using NightSight.Core.Platform;

namespace NightSight.Core.Hardware;

public sealed record HardwareRow(string Label, string Value);

public sealed record HardwareSection(string Key, string Title, IReadOnlyList<HardwareRow> Rows);

/// <summary>
/// Vad som sitter i datorn, läst från WMI och NVML. Körs bara när användaren öppnar hårdvarusidan
/// (inte i bakgrunden), och endast läsning. Det som inte går att läsa utelämnas eller visas som "Kunde inte läsas".
/// </summary>
public static class HardwareInventory
{
    public static string Unreadable => L.T("Kunde inte läsas", "Could not be read");

    public static IReadOnlyList<HardwareSection> Collect(SystemContext ctx)
    {
        var sections = new List<HardwareSection>();
        void Add(string key, string title, Func<List<HardwareRow>> rows)
        {
            try
            {
                var r = rows();
                sections.Add(new HardwareSection(key, title, r.Count > 0 ? r : [new HardwareRow(title, Unreadable)]));
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Hårdvarusektionen {Key} kunde inte läsas", key);
                sections.Add(new HardwareSection(key, title, [new HardwareRow(title, Unreadable)]));
            }
        }

        Add("system", L.T("Datorn", "Computer"), () => Computer(ctx.Wmi));
        Add("cpu", L.T("Processor", "Processor"), () => Cpu(ctx.Wmi));
        Add("board", L.T("Moderkort och BIOS", "Motherboard and BIOS"), () => Board(ctx.Wmi));
        Add("memory", L.T("Minnesmoduler (RAM)", "Memory modules (RAM)"), () => Memory(ctx.Wmi));
        Add("gpu", L.T("Grafikkort", "Graphics cards"), () => Gpus(ctx));
        Add("displays", L.T("Skärmar", "Displays"), () => Displays(ctx));
        Add("disks", L.T("Diskar", "Drives"), () => Disks(ctx.Wmi));
        Add("network", L.T("Nätverkskort", "Network adapters"), () => Network(ctx.Wmi));
        Add("audio", L.T("Ljud", "Audio"), () => Audio(ctx.Wmi));
        if (ctx.Machine.IsLaptop) Add("battery", L.T("Batteri", "Battery"), () => Battery(ctx.Wmi));
        return sections;
    }

    private static string Gb(double bytes) => (bytes / 1073741824.0).ToString(bytes >= 10737418240 ? "0" : "0.#", L.Culture) + " GB";

    private static string Clean(string? s) => string.IsNullOrWhiteSpace(s) ? "" : System.Text.RegularExpressions.Regex.Replace(s.Trim(), @"\s{2,}", " ");

    private static bool Junk(string? s) => string.IsNullOrWhiteSpace(s)
        || s.Trim() is "To Be Filled By O.E.M." or "Default string" or "System Product Name" or "System manufacturer" or "Not Specified" or "Unknown" or "None" or "0";

    internal static List<HardwareRow> Computer(IWmi wmi)
    {
        var rows = new List<HardwareRow>();
        var cs = wmi.Query("SELECT Manufacturer, Model, SystemFamily FROM Win32_ComputerSystem").FirstOrDefault();
        if (cs is not null)
        {
            var maker = cs.Str("Manufacturer");
            var model = cs.Str("SystemFamily") is { } fam && !Junk(fam) && fam != cs.Str("Model") ? $"{cs.Str("Model")} ({fam})" : cs.Str("Model");
            if (!Junk(maker) || !Junk(model)) rows.Add(new(L.T("Modell", "Model"), Clean($"{(Junk(maker) ? "" : maker)} {(Junk(model) ? "" : model)}")));
        }
        // Windows skriver detta på sitt eget språk ("64 bitar"), så bara siffran används.
        static string Architecture(string? a) => a is null ? "" : (a.Contains("ARM", StringComparison.OrdinalIgnoreCase) ? "ARM " : "") + (a.Contains("64") ? L.T("64 bitar", "64-bit") : a.Contains("32") ? L.T("32 bitar", "32-bit") : "");
        var os = wmi.Query("SELECT Caption, Version, BuildNumber, OSArchitecture, InstallDate FROM Win32_OperatingSystem").FirstOrDefault();
        if (os is not null)
        {
            var ubr = "";
            rows.Add(new(L.T("Windows", "Windows"), Clean($"{os.Str("Caption")?.Replace("Microsoft ", "")} {Architecture(os.Str("OSArchitecture"))}")));
            rows.Add(new(L.T("Version", "Version"), $"{os.Str("Version")}{ubr}"));
            if (MachineInfo.ParseCimDate(os.Str("InstallDate")) is { } inst) rows.Add(new(L.T("Installerat", "Installed"), inst.ToString("yyyy-MM-dd", L.Culture)));
        }
        return rows;
    }

    internal static List<HardwareRow> Cpu(IWmi wmi)
    {
        var rows = new List<HardwareRow>();
        foreach (var p in wmi.Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize, SocketDesignation FROM Win32_Processor"))
        {
            rows.Add(new(L.T("Modell", "Model"), Clean(p.Str("Name"))));
            if (p.Int("NumberOfCores") is { } c) rows.Add(new(L.T("Kärnor / trådar", "Cores / threads"), $"{c} / {p.Int("NumberOfLogicalProcessors")?.ToString() ?? "?"}"));
            if (p.Int("MaxClockSpeed") is { } mhz and > 0) rows.Add(new(L.T("Basfrekvens", "Base clock"), $"{mhz / 1000.0:0.00} GHz".Replace('.', L.IsEnglish ? '.' : ',')));
            if (p.Int("L3CacheSize") is { } l3 and > 0) rows.Add(new(L.T("L3-cache", "L3 cache"), $"{l3 / 1024.0:0.#} MB"));
            if (!Junk(p.Str("SocketDesignation"))) rows.Add(new(L.T("Sockel", "Socket"), p.Str("SocketDesignation")!));
        }
        return rows;
    }

    internal static List<HardwareRow> Board(IWmi wmi)
    {
        var rows = new List<HardwareRow>();
        var b = wmi.Query("SELECT Manufacturer, Product, Version FROM Win32_BaseBoard").FirstOrDefault();
        if (b is not null && !(Junk(b.Str("Manufacturer")) && Junk(b.Str("Product"))))
        {
            rows.Add(new(L.T("Moderkort", "Motherboard"), Clean($"{b.Str("Manufacturer")} {b.Str("Product")}")));
        }
        var bios = wmi.Query("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS").FirstOrDefault();
        if (bios is not null)
        {
            rows.Add(new(L.T("BIOS-version", "BIOS version"), Clean($"{bios.Str("SMBIOSBIOSVersion")} ({bios.Str("Manufacturer")})")));
            if (MachineInfo.ParseCimDate(bios.Str("ReleaseDate")) is { } d)
            {
                var age = (DateTime.Now - d).TotalDays / 365.25;
                rows.Add(new(L.T("BIOS-datum", "BIOS date"), d.ToString("yyyy-MM-dd", L.Culture) + (age >= 1 ? L.T($" ({age:0} år gammalt)", $" ({age:0} years old)") : "")));
            }
        }
        if (rows.Count > 0)
        {
            rows.Add(new(L.T("Var hittar jag manualen?", "Where do I find the manual?"),
                L.T("Sök på moderkortets namn ovan + \"manual\" eller \"support\". Tillverkarens supportsida har manual, BIOS-uppdateringar och drivrutiner.",
                    "Search for the motherboard name above + \"manual\" or \"support\". The maker's support page has the manual, BIOS updates and drivers.")));
        }
        return rows;
    }

    internal static List<HardwareRow> Memory(IWmi wmi)
    {
        var rows = new List<HardwareRow>();
        var modules = wmi.Query("SELECT Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed, DeviceLocator, SMBIOSMemoryType FROM Win32_PhysicalMemory");
        long total = 0;
        var locators = modules.Select(m => Clean(m.Str("DeviceLocator"))).ToList();
        var uniqueSlots = locators.All(l => l.Length > 0) && locators.Distinct().Count() == locators.Count;
        var index = 0;
        foreach (var m in modules)
        {
            index++;
            var cap = m.Long("Capacity") ?? 0;
            total += cap;
            var type = m.Int("SMBIOSMemoryType") switch { 26 => "DDR4", 34 => "DDR5", 24 => "DDR3", 30 => "LPDDR4", 35 => "LPDDR5", _ => null };
            var speed = m.Int("ConfiguredClockSpeed") is { } cfg and > 0 ? cfg : m.Int("Speed");
            var maxSpeed = m.Int("Speed");
            var part = Clean(m.Str("PartNumber"));
            var maker = Junk(m.Str("Manufacturer")) ? "" : Clean(m.Str("Manufacturer"));
            var speedText = speed is { } s && s > 0 ? $"{s} MT/s" + (maxSpeed is { } ms && ms > s ? L.T($" (klarar {ms})", $" (rated {ms})") : "") : "";
            rows.Add(new(uniqueSlots ? Clean(m.Str("DeviceLocator")) : L.T($"Modul {index}", $"Module {index}"),
                string.Join(" · ", new[] { cap > 0 ? Gb(cap) : null, type, speedText, $"{maker} {part}".Trim() }.Where(x => !string.IsNullOrWhiteSpace(x)))));
        }
        if (total > 0) rows.Insert(0, new(L.T("Totalt", "Total"), $"{Gb(total)} · {modules.Count} {L.T(modules.Count == 1 ? "modul" : "moduler", modules.Count == 1 ? "module" : "modules")}"));
        return rows;
    }

    internal static List<HardwareRow> Gpus(SystemContext ctx)
    {
        var rows = new List<HardwareRow>();
        var nv = ctx.Gpu.GetNvidiaGpus();
        foreach (var g in ctx.Wmi.Query("SELECT Name, DriverVersion, DriverDate, AdapterRAM, PNPDeviceID FROM Win32_VideoController"))
        {
            var name = Clean(g.Str("Name"));
            if (name.Length == 0 || name.Contains("Remote", StringComparison.OrdinalIgnoreCase) || name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)) continue;
            var match = nv.FirstOrDefault(n => name.Contains(n.Name.Replace("NVIDIA ", ""), StringComparison.OrdinalIgnoreCase) || n.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            var parts = new List<string>();
            if (match?.VramTotalBytes is { } vram) parts.Add(Gb(vram) + " VRAM");
            var drv = match?.Clocks?.DriverVersion ?? g.Str("DriverVersion");
            if (drv is not null) parts.Add(L.T("drivrutin ", "driver ") + drv);
            if (MachineInfo.ParseCimDate(g.Str("DriverDate")) is { } dd) parts.Add(dd.ToString("yyyy-MM-dd", L.Culture));
            rows.Add(new(name, string.Join(" · ", parts)));
            if (match?.Clocks is { } c)
            {
                if (c.CoreMaxMhz is { } cm) rows.Add(new(L.T("   Max klockfrekvens", "   Max clock"), $"{cm} MHz" + (c.MemoryMaxMhz is { } mm ? L.T($" · minne {mm} MHz", $" · memory {mm} MHz") : "")));
                if (c.PowerLimitWatts is { } pl) rows.Add(new(L.T("   Effektgräns", "   Power limit"), $"{pl:0} W"));
                rows.Add(new(L.T("   Överklockning", "   Overclock"), OffsetText(c)));
            }
            if (match?.PcieGenCurrent is { } gen)
            {
                var idle = gen < (match.PcieGenMax ?? gen)
                    ? L.T(" – sänks automatiskt i vila för att spara ström, det är normalt", " – lowered automatically at idle to save power, this is normal")
                    : "";
                rows.Add(new(L.T("   PCIe-länk", "   PCIe link"), $"Gen {gen} x{match.PcieWidthCurrent} " + L.T($"(max Gen {match.PcieGenMax} x{match.PcieWidthMax})", $"(max Gen {match.PcieGenMax} x{match.PcieWidthMax})") + idle));
            }
        }
        return rows;
    }

    public static string OffsetText(NightSight.Core.Platform.NvGpuClocks c)
    {
        if (c.CoreOffsetMhz is null && c.MemoryOffsetMhz is null)
            return L.T("Kunde inte läsas (vanligt på bärbara datorer och äldre drivrutiner)", "Could not be read (common on laptops and older drivers)");
        if (!c.IsOffset) return L.T("Nej – fabriksinställning", "No – factory settings");
        static string S(int? v) => v is { } x ? (x > 0 ? "+" : "") + x + " MHz" : "0 MHz";
        return L.T($"Ja – kärna {S(c.CoreOffsetMhz)}, minne {S(c.MemoryOffsetMhz)}", $"Yes – core {S(c.CoreOffsetMhz)}, memory {S(c.MemoryOffsetMhz)}");
    }

    internal static List<HardwareRow> Displays(SystemContext ctx)
    {
        var rows = new List<HardwareRow>();
        foreach (var d in ctx.Displays.GetDisplays())
        {
            var max = d.Modes.Where(m => m.Width == d.Current.Width && m.Height == d.Current.Height).Select(m => m.RefreshHz).DefaultIfEmpty(d.Current.RefreshHz).Max();
            var parts = new List<string> { d.Current.ToString() };
            if (max > d.Current.RefreshHz) parts.Add(L.T($"klarar {max} Hz", $"supports {max} Hz"));
            if (d.Connection is not null) parts.Add(d.Connection);
            if (!string.IsNullOrEmpty(d.AdapterName)) parts.Add(d.AdapterName);
            rows.Add(new(d.MonitorName + (d.IsPrimary ? L.T(" (huvudskärm)", " (main)") : ""), string.Join(" · ", parts)));
        }
        return rows;
    }

    internal static List<HardwareRow> Disks(IWmi wmi)
    {
        var rows = new List<HardwareRow>();
        var physical = wmi.Query("SELECT DeviceId, FriendlyName, MediaType, BusType, Size, HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage");
        if (physical.Count > 0)
        {
            foreach (var d in physical.OrderBy(x => x.Int("DeviceId") ?? 99))
            {
                var media = d.Int("MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => null };
                var bus = d.Int("BusType") switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 12 => "SD", _ => null };
                var health = d.Int("HealthStatus") switch { 0 => L.T("Frisk", "Healthy"), 1 => L.T("Varning", "Warning"), 2 => L.T("Skadad", "Unhealthy"), _ => null };
                var parts = new List<string?> { d.Long("Size") is { } sz and > 0 ? Gb(sz) : null, bus == "NVMe" ? "NVMe SSD" : $"{bus} {media}".Trim(), health };
                rows.Add(new($"Disk {d.Int("DeviceId")} · {Clean(d.Str("FriendlyName"))}", string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)))));
            }
            return rows;
        }
        foreach (var d in wmi.Query("SELECT Index, Model, Size, InterfaceType FROM Win32_DiskDrive"))
        {
            rows.Add(new($"Disk {d.Int("Index")} · {Clean(d.Str("Model"))}", string.Join(" · ", new[] { d.Long("Size") is { } s ? Gb(s) : null, d.Str("InterfaceType") }.Where(x => x is not null))));
        }
        return rows;
    }

    internal static List<HardwareRow> Network(IWmi wmi)
    {
        var rows = new List<HardwareRow>();
        foreach (var n in wmi.Query("SELECT Name, NetConnectionID, Speed, NetConnectionStatus FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE"))
        {
            var name = Clean(n.Str("Name"));
            if (name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) || name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) continue;
            var connected = n.Int("NetConnectionStatus") == 2;
            var speed = connected && n.Long("Speed") is { } s and > 0 and < 1_000_000_000_000 ? (s >= 1_000_000_000 ? $"{s / 1e9:0.#} Gbit/s" : $"{s / 1e6:0} Mbit/s") : null;
            rows.Add(new(n.Str("NetConnectionID") is { Length: > 0 } id ? id : name,
                string.Join(" · ", new[] { name, connected ? L.T("ansluten", "connected") : L.T("ej ansluten", "not connected"), speed }.Where(x => x is not null))));
        }
        return rows;
    }

    internal static List<HardwareRow> Audio(IWmi wmi) =>
        wmi.Query("SELECT Name, Manufacturer FROM Win32_SoundDevice WHERE Status = 'OK'")
            .Select(a => Clean(a.Str("Name"))).Where(n => n.Length > 0).Distinct()
            .Select(n => new HardwareRow(L.T("Ljudenhet", "Audio device"), n)).ToList();

    internal static List<HardwareRow> Battery(IWmi wmi)
    {
        var rows = new List<HardwareRow>();
        var design = wmi.Query("SELECT DesignedCapacity FROM BatteryStaticData", @"root\WMI").FirstOrDefault()?.Long("DesignedCapacity");
        var full = wmi.Query("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", @"root\WMI").FirstOrDefault()?.Long("FullChargedCapacity");
        var cycles = wmi.Query("SELECT CycleCount FROM BatteryCycleCount", @"root\WMI").FirstOrDefault()?.Long("CycleCount");
        if (design is > 0 && full is > 0)
        {
            var health = Math.Min(100, full.Value * 100.0 / design.Value);
            rows.Add(new(L.T("Kapacitet kvar", "Remaining capacity"),
                L.T($"{health:0} % av nyskick ({full / 1000.0:0.#} av {design / 1000.0:0.#} Wh)", $"{health:0} % of new ({full / 1000.0:0.#} of {design / 1000.0:0.#} Wh)")));
            if (health < 70)
            {
                rows.Add(new(L.T("Bedömning", "Assessment"),
                    L.T("Batteriet är slitet. Datorn håller kortare tid på batteri, men det påverkar inte prestandan när laddaren är i.",
                        "The battery is worn. The PC lasts shorter on battery, but it does not affect performance when plugged in.")));
            }
        }
        if (cycles is > 0) rows.Add(new(L.T("Laddcykler", "Charge cycles"), cycles.Value.ToString(CultureInfo.InvariantCulture)));
        return rows;
    }
}
