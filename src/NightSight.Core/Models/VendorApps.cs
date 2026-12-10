using System.Text.RegularExpressions;
using Serilog;

namespace NightSight.Core.Models;

/// <summary>
/// Tillverkarprogram som NightSight kan visa en knapp till – men bara om programmet redan är installerat.
/// NightSight installerar aldrig något och pratar inte med programmen, det öppnar dem bara.
/// </summary>
public static class VendorApps
{
    public enum Use { GpuDriver, GpuSettings, Overclock, Fans, PowerMode, Drivers, DiskHealth, Monitoring }

    /// <param name="Match">Mönster mot namnet i Windows applista (Start-menyns "Alla appar").</param>
    public sealed record VendorApp(string Id, string Name, Regex Match, Use[] Uses);

    private static Regex R(string pattern) => new("^(" + pattern + ")$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static readonly IReadOnlyList<VendorApp> Catalog =
    [
        new("nvidia-app", "NVIDIA App", R("NVIDIA App"), [Use.GpuDriver, Use.GpuSettings, Use.Overclock]),
        new("nvidia-cpl", "NVIDIA Control Panel", R("NVIDIA Control Panel|NVIDIA Kontrollpanel"), [Use.GpuSettings]),
        new("geforce-experience", "GeForce Experience", R("GeForce Experience"), [Use.GpuDriver]),
        new("amd-software", "AMD Software", R("AMD Software.*|AMD Radeon Software"), [Use.GpuDriver, Use.GpuSettings, Use.Overclock]),
        new("intel-graphics", "Intel Graphics Software", R("Intel.? Graphics Software|Intel.? Arc Control|Intel.? Graphics Command Center"), [Use.GpuDriver, Use.GpuSettings]),
        new("armoury-crate", "Armoury Crate", R("Armoury Crate"), [Use.Fans, Use.PowerMode, Use.GpuSettings, Use.Drivers]),
        new("myasus", "MyASUS", R("MyASUS"), [Use.Drivers, Use.PowerMode]),
        new("msi-center", "MSI Center", R("MSI Center"), [Use.Fans, Use.PowerMode, Use.Drivers]),
        new("msi-afterburner", "MSI Afterburner", R("MSI Afterburner"), [Use.Overclock, Use.Fans, Use.Monitoring]),
        new("lenovo-vantage", "Lenovo Vantage", R("Lenovo Vantage|Lenovo Legion Zone|Legion Zone"), [Use.Fans, Use.PowerMode, Use.Drivers]),
        new("omen-hub", "OMEN Gaming Hub", R("OMEN Gaming Hub|OMEN Command Center"), [Use.Fans, Use.PowerMode, Use.Overclock]),
        new("hp-support", "HP Support Assistant", R("HP Support Assistant"), [Use.Drivers]),
        new("alienware-cc", "Alienware Command Center", R("Alienware Command Center"), [Use.Fans, Use.PowerMode]),
        new("dell-update", "Dell Update", R("Dell Update|Dell Command .? Update|SupportAssist"), [Use.Drivers]),
        new("acer-sense", "NitroSense / PredatorSense", R("NitroSense|PredatorSense"), [Use.Fans, Use.PowerMode]),
        new("gigabyte-cc", "GIGABYTE Control Center", R("GIGABYTE Control Center"), [Use.Fans, Use.Drivers]),
        new("hwinfo", "HWiNFO", R("HWiNFO(64|32)?"), [Use.Fans, Use.Monitoring]),
        new("crystaldiskinfo", "CrystalDiskInfo", R("CrystalDiskInfo.*"), [Use.DiskHealth]),
        new("samsung-magician", "Samsung Magician", R("Samsung Magician"), [Use.DiskHealth]),
        new("wd-dashboard", "WD Dashboard", R("Western Digital Dashboard|WD Dashboard|SanDisk Dashboard"), [Use.DiskHealth]),
        new("crucial-se", "Crucial Storage Executive", R("Crucial Storage Executive"), [Use.DiskHealth]),
    ];

    private static Func<IReadOnlyList<(string Name, string Path)>> _source = ShellAppsFolder.List;
    private static IReadOnlyDictionary<string, string>? _installed;
    private static readonly object Gate = new();

    /// <summary>För tester: byt ut källan till applistan.</summary>
    public static void SetSource(Func<IReadOnlyList<(string Name, string Path)>> source)
    {
        lock (Gate)
        {
            _source = source;
            _installed = null;
        }
    }

    /// <summary>Installerade program: id → startnamn i applistan. Läses en gång (ca 50–200 ms).</summary>
    public static IReadOnlyDictionary<string, string> Installed
    {
        get
        {
            lock (Gate)
            {
                return _installed ??= Detect(_source);
            }
        }
    }

    public static void Refresh()
    {
        lock (Gate) _installed = null;
    }

    internal static IReadOnlyDictionary<string, string> Detect(Func<IReadOnlyList<(string Name, string Path)>> source)
    {
        var found = new Dictionary<string, string>();
        IReadOnlyList<(string Name, string Path)> apps;
        try
        {
            apps = source();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Applistan kunde inte läsas");
            return found;
        }
        foreach (var (name, path) in apps)
        {
            if (!IsLaunchable(path)) continue;
            var app = Catalog.FirstOrDefault(a => a.Match.IsMatch(name.Trim()));
            if (app is not null) found.TryAdd(app.Id, path);
        }
        return found;
    }

    /// <summary>
    /// Bara poster som ser ut som en app i applistan (AUMID eller känd mapp + sökväg). Webbadresser,
    /// steam:-länkar och allt med citattecken eller kommandoradstecken avvisas.
    /// </summary>
    internal static bool IsLaunchable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 400) return false;
        if (path.IndexOfAny(['"', '<', '>', '|', '&', '^', '%', '\r', '\n']) >= 0) return false;
        var colons = path.Count(c => c == ':');
        if (colons == 0) return true; // AUMID eller {känd mapp}\sökväg
        return colons == 1 && Regex.IsMatch(path, @"^[A-Za-z]:\\"); // vanlig sökväg, inte en länk som steam: eller http:
    }

    /// <summary>En rad om vad programmet är bra till, byggd av vad det används för.</summary>
    public static string Describe(VendorApp app)
    {
        var parts = app.Uses.Select(u => u switch
        {
            Use.GpuDriver => L.T("uppdatera grafikdrivrutinen", "update the graphics driver"),
            Use.GpuSettings => L.T("grafikinställningar", "graphics settings"),
            Use.Overclock => L.T("klockfrekvenser och överklockning", "clock speeds and overclocking"),
            Use.Fans => L.T("fläktar", "fans"),
            Use.PowerMode => L.T("prestandaläge", "performance mode"),
            Use.Drivers => L.T("drivrutiner och BIOS", "drivers and BIOS"),
            Use.DiskHealth => L.T("diskens hälsa", "disk health"),
            Use.Monitoring => L.T("sensorer och temperaturer", "sensors and temperatures"),
            _ => "",
        }).Where(x => x.Length > 0).ToList();
        var list = parts.Count <= 1 ? string.Concat(parts)
            : string.Join(", ", parts.Take(parts.Count - 1)) + L.T(" och ", " and ") + parts[^1];
        return L.T("Installerat på din dator. Här ställer du in ", "Installed on your PC. Use it for ") + list + ".";
    }

    /// <summary>Installerade program ur katalogen, i katalogens ordning.</summary>
    public static IReadOnlyList<VendorApp> InstalledApps()
    {
        var installed = Installed;
        return Catalog.Where(a => installed.ContainsKey(a.Id)).ToList();
    }

    public static bool IsInstalled(string id) => Installed.ContainsKey(id);

    /// <summary>Knappar till installerade program för ett visst användningsområde.</summary>
    public static IReadOnlyList<Shortcut> For(params Use[] uses)
    {
        var installed = Installed;
        return Catalog.Where(a => installed.ContainsKey(a.Id) && a.Uses.Any(uses.Contains))
            .Select(a => new Shortcut(a.Name, "app:" + a.Id)).ToList();
    }
}

/// <summary>Läser Windows applista (shell:AppsFolder) – samma lista som "Alla appar" i Start-menyn.</summary>
internal static class ShellAppsFolder
{
    public static IReadOnlyList<(string Name, string Path)> List()
    {
        var result = new List<(string, string)>();
        // Shell-objekten kräver en STA-tråd.
        var t = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type is null) return;
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic? folder = shell.NameSpace("shell:AppsFolder");
                if (folder is null) return;
                foreach (dynamic item in folder.Items())
                {
                    string? name = item.Name;
                    string? path = item.Path;
                    if (name is not null && path is not null) result.Add((name, path));
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "shell:AppsFolder kunde inte läsas");
            }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return t.Join(TimeSpan.FromSeconds(10)) ? result : [];
    }
}
