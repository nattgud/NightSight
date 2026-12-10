using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;

namespace NightSight.Core.Platform;

public enum GpuVendor { Unknown, Nvidia, Amd, Intel, Microsoft }

public enum BoardVendor { Unknown, Asus, Msi, Gigabyte, AsRock, Dell, Hp, Lenovo, Acer, Other }

public sealed record GpuAdapter(
    string Name,
    GpuVendor Vendor,
    bool IsIntegrated,
    string? DriverVersion,
    DateTime? DriverDate,
    string? PnpDeviceId,
    bool IsMicrosoftBasicDriver);

/// <summary>Grundläggande uppgifter om datorn, härledda från WMI med försiktiga reservlösningar.</summary>
public sealed class MachineInfo
{
    public bool IsLaptop { get; init; }
    public BoardVendor Board { get; init; }
    public string BoardText { get; init; } = "";
    public IReadOnlyList<GpuAdapter> Gpus { get; init; } = Array.Empty<GpuAdapter>();

    public bool HasDiscreteGpu => Gpus.Any(g => !g.IsIntegrated && g.Vendor is GpuVendor.Nvidia or GpuVendor.Amd or GpuVendor.Intel);
    public bool HasIntegratedGpu => Gpus.Any(g => g.IsIntegrated);
    public bool IsHybridGraphics => HasDiscreteGpu && HasIntegratedGpu;

    private static readonly HashSet<long> PortableChassis = new() { 8, 9, 10, 11, 12, 14, 18, 21, 30, 31, 32 };
    private static readonly HashSet<long> DesktopChassis = new() { 3, 4, 5, 6, 7, 13, 15, 16, 17, 23, 24, 35, 36 };

    public static MachineInfo Detect(SystemContext ctx)
    {
        var chassis = ctx.Wmi.Query("SELECT ChassisTypes FROM Win32_SystemEnclosure")
            .SelectMany(o => o.LongArray("ChassisTypes")).ToList();
        bool isLaptop;
        if (chassis.Any(PortableChassis.Contains)) isLaptop = true;
        else if (chassis.Any(DesktopChassis.Contains)) isLaptop = false;
        else
        {
            // Okänd chassityp: titta på inbyggt batteri (en UPS över USB räknas inte som laptop-batteri).
            var batteries = ctx.Wmi.Query("SELECT Chemistry, Name FROM Win32_Battery");
            isLaptop = batteries.Any(b => !(b.Str("Name") ?? "").Contains("UPS", StringComparison.OrdinalIgnoreCase));
        }

        var board = ctx.Wmi.Query("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
        var system = ctx.Wmi.Query("SELECT Manufacturer, Model FROM Win32_ComputerSystem").FirstOrDefault();
        var boardText = string.Join(" ", new[] { board?.Str("Manufacturer"), board?.Str("Product") }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var vendor = ParseBoardVendor(board?.Str("Manufacturer"));
        if (vendor is BoardVendor.Unknown or BoardVendor.Other)
        {
            var sysVendor = ParseBoardVendor(system?.Str("Manufacturer"));
            if (sysVendor is not BoardVendor.Unknown) vendor = sysVendor;
        }

        return new MachineInfo
        {
            IsLaptop = isLaptop,
            Board = vendor,
            BoardText = boardText,
            Gpus = DetectGpus(ctx.Wmi),
        };
    }

    public static BoardVendor ParseBoardVendor(string? manufacturer)
    {
        if (string.IsNullOrWhiteSpace(manufacturer)) return BoardVendor.Unknown;
        var m = manufacturer.ToUpperInvariant();
        if (m.Contains("ASUS")) return BoardVendor.Asus;
        if (m.Contains("MICRO-STAR") || m.Contains("MSI")) return BoardVendor.Msi;
        if (m.Contains("GIGABYTE") || m.Contains("AORUS")) return BoardVendor.Gigabyte;
        if (m.Contains("ASROCK")) return BoardVendor.AsRock;
        if (m.Contains("DELL") || m.Contains("ALIENWARE")) return BoardVendor.Dell;
        if (m.Contains("HP") || m.Contains("HEWLETT")) return BoardVendor.Hp;
        if (m.Contains("LENOVO")) return BoardVendor.Lenovo;
        if (m.Contains("ACER")) return BoardVendor.Acer;
        if (m.Contains("TO BE FILLED") || m.Contains("DEFAULT STRING") || m.Contains("SYSTEM MANUFACTURER")) return BoardVendor.Unknown;
        return BoardVendor.Other;
    }

    public static IReadOnlyList<GpuAdapter> DetectGpus(IWmi wmi)
    {
        var list = new List<GpuAdapter>();
        foreach (var o in wmi.Query("SELECT Name, DriverVersion, DriverDate, PNPDeviceID, InfSection, AdapterCompatibility FROM Win32_VideoController"))
        {
            var name = o.Str("Name") ?? L.T("Okänt grafikkort", "Unknown graphics card");
            var pnp = o.Str("PNPDeviceID");
            var vendor = ParseGpuVendor(pnp, name);

            // Virtuella/fjärrskrivbordsadaptrar räknas inte.
            if (pnp is not null && !pnp.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase) && vendor != GpuVendor.Microsoft) continue;
            if (name.Contains("Remote", StringComparison.OrdinalIgnoreCase) || name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) continue;

            var basic = vendor == GpuVendor.Microsoft
                        || name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(o.Str("AdapterCompatibility"), "(Standard display types)", StringComparison.OrdinalIgnoreCase);
            list.Add(new GpuAdapter(name, vendor, IsIntegratedGpu(vendor, name), o.Str("DriverVersion"), ParseCimDate(o.Str("DriverDate")), pnp, basic));
        }
        return list;
    }

    public static GpuVendor ParseGpuVendor(string? pnp, string name)
    {
        var p = (pnp ?? "").ToUpperInvariant();
        if (p.Contains("VEN_10DE")) return GpuVendor.Nvidia;
        if (p.Contains("VEN_1002") || p.Contains("VEN_1022")) return GpuVendor.Amd;
        if (p.Contains("VEN_8086")) return GpuVendor.Intel;
        if (p.Contains("VEN_1414")) return GpuVendor.Microsoft;
        var n = name.ToUpperInvariant();
        if (n.Contains("NVIDIA") || n.Contains("GEFORCE") || n.Contains("QUADRO")) return GpuVendor.Nvidia;
        if (n.Contains("RADEON") || n.Contains("AMD")) return GpuVendor.Amd;
        if (n.Contains("INTEL")) return GpuVendor.Intel;
        if (n.Contains("MICROSOFT")) return GpuVendor.Microsoft;
        return GpuVendor.Unknown;
    }

    private static readonly Regex IntelDiscrete = new(@"Arc(\(TM\))?\s+[AB]\d{3}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AmdDiscrete = new(@"\bRX\s*\d{3,4}|Radeon\s+Pro|Radeon\s+VII|FirePro|Instinct", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AmdApu = new(@"Vega\s*\d+\s+Graphics|Radeon(\(TM\))?\s+Graphics|Radeon(\(TM\))?\s+\d{3}M\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsIntegratedGpu(GpuVendor vendor, string name) => vendor switch
    {
        GpuVendor.Nvidia => false,
        GpuVendor.Intel => !IntelDiscrete.IsMatch(name),
        GpuVendor.Amd => AmdApu.IsMatch(name) || !AmdDiscrete.IsMatch(name),
        _ => false,
    };

    public static DateTime? ParseCimDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        try
        {
            if (s.Length >= 14 && char.IsDigit(s[0]) && s.Contains('.')) return ManagementDateTimeConverter.ToDateTime(s);
        }
        catch
        {
            // fortsätt med vanlig tolkning
        }
        return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d : null;
    }
}
