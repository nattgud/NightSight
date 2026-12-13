using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;
using Serilog;

namespace NightSight.Core.Monitoring;

/// <summary>Ett värde från sensorläsaren. Part är "Cpu" eller "Motherboard", Type t.ex. "Temperature" eller "Fan".</summary>
public sealed record SensorValue(string Part, string Device, string Type, string Name, double Value);

/// <summary>Ett helt svar från sensorläsaren.</summary>
public sealed record SensorReport(IReadOnlyList<SensorValue> Values, double? CpuLimitC)
{
    private static readonly string[] Preferred = { "CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)", "Core (Tctl)", "Core Max", "Core Average" };

    /// <summary>Processorns temperatur, null om den inte går att läsa eller är orimlig.</summary>
    public double? CpuTempC
    {
        get
        {
            var temps = Values.Where(v => v.Part == "Cpu" && v.Type == "Temperature" && v.Value is > 5 and < 125
                                          && !v.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var name in Preferred)
            {
                if (temps.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } hit) return hit.Value;
            }
            var cores = temps.Where(t => t.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)).ToList();
            return cores.Count > 0 ? cores.Max(t => t.Value) : null;
        }
    }

    /// <summary>Tolkar svaret. Null om det är ofullständigt. Trasiga rader hoppas över.</summary>
    public static SensorReport? Parse(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || lines[^1] != "END") return null;
        var values = new List<SensorValue>();
        double? limit = null;
        foreach (var line in lines)
        {
            var p = line.Split('\t');
            if (!double.TryParse(p[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v)) continue;
            if (p is ["S", _, _, _, _, _]) values.Add(new SensorValue(p[1], p[2], p[3], p[4], v));
            else if (p is ["L", _] && v is >= 60 and <= 115) limit = v;
        }
        return new SensorReport(values, limit);
    }
}

/// <summary>
/// Utökad hårdvaruläsning (NightSight.Sensors.exe + drivrutinen PawnIO). Avstängd tills användaren aktiverar den.
/// Installeras som FPS-mätaren: en gång, efter godkännande i UAC, i %ProgramFiles%\NightSight med en schemalagd uppgift.
/// </summary>
public static class SensorsHelper
{
    public const string ExeName = "NightSight.Sensors.exe";
    public const string TaskName = "NightSight Sensors";

    /// <summary>Samma namn som i NightSight.Sensors/Program.cs.</summary>
    public const string PipeName = "NightSight.Sensors.v1";

    private static FpsHelperStatus? _status;
    private static DateTime _lastStart;

    public static string InstalledExe => Path.Combine(FpsHelper.InstallDir, ExeName);
    public static string ShippedExe => Path.Combine(AppContext.BaseDirectory, ExeName);
    public static bool IsShipped => File.Exists(ShippedExe);

    /// <summary>Status (cachad; <see cref="Refresh"/> läser om).</summary>
    public static FpsHelperStatus Status => _status ??= ReadStatus();

    public static FpsHelperStatus Refresh()
    {
        _lastStart = default;
        return (_status = ReadStatus()).Value;
    }

    private static FpsHelperStatus ReadStatus()
    {
        try
        {
            if (!File.Exists(InstalledExe) || PawnIo.InstalledVersion() is null
                || FpsHelper.RunSchtasks($"/query /tn \"{TaskName}\"") != 0) return FpsHelperStatus.NotInstalled;
            return IsShipped && FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion != FileVersionInfo.GetVersionInfo(ShippedExe).FileVersion
                ? FpsHelperStatus.Outdated : FpsHelperStatus.Ready;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Sensorläsarens status kunde inte läsas");
            return FpsHelperStatus.NotInstalled;
        }
    }

    /// <summary>
    /// Hämtar sensorvärden. Null om funktionen är avstängd eller läsaren inte svarar; då startas den
    /// (högst en gång i minuten) och svarar vid en senare avläsning. Väntar aldrig mer än några sekunder.
    /// </summary>
    public static SensorReport? Read(bool all)
    {
        if (Status != FpsHelperStatus.Ready) return null;
        try
        {
            return Task.Run(() => ReadAsync(all)).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException)
        {
            Start();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Sensorläsaren svarade inte");
        }
        return null;
    }

    private static async Task<SensorReport?> ReadAsync(bool all)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(500, cts.Token).ConfigureAwait(false);
        await pipe.WriteAsync(Encoding.ASCII.GetBytes(all ? "ALL\n" : "CPU\n"), cts.Token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[4096];
        int n;
        while (ms.Length < 256 * 1024 && (n = await pipe.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length >= 4 && Encoding.ASCII.GetString(ms.GetBuffer(), (int)ms.Length - 4, 4) == "END\n") break;
        }
        return SensorReport.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
    }

    private static void Start()
    {
        if (DateTime.UtcNow - _lastStart < TimeSpan.FromMinutes(1)) return;
        _lastStart = DateTime.UtcNow;
        var code = FpsHelper.RunSchtasks($"/run /tn \"{TaskName}\"");
        Log.Information("Sensorläsaren startas (schtasks {Code})", code);
        if (code != 0) _status = null; // läs om, uppgiften kan ha tagits bort
    }
}

/// <summary>Fakta om drivrutinen PawnIO. Installationen sköts av NightSight.Elevated.</summary>
public static class PawnIo
{
    /// <summary>Den officiella installationsfilen. Kontrollsumman är låst till just den versionen.</summary>
    public const string Url = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
    public const string Sha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";

    /// <summary>Markering i HKLM\SOFTWARE\NightSight: drivrutinen installerades av NightSight och får tas bort av NightSight.</summary>
    public const string Marker = "PawnIoInstalled";

    /// <summary>Bara namn som Windows själv ger installerade drivrutinspaket, t.ex. "oem7.inf".</summary>
    public static bool IsDriverPackageName(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, @"\Aoem[0-9]{1,5}\.inf\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static Version? InstalledVersion()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO" })
        {
            using var key = machine.OpenSubKey(path);
            if (Version.TryParse(key?.GetValue("DisplayVersion") as string, out var v)) return v;
        }
        return null;
    }
}
