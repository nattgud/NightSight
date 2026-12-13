using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using Serilog;

namespace NightSight.Core.Monitoring;

/// <summary>Bildrutestatistik för spelet sedan förra avläsningen.</summary>
public readonly record struct FrameWindow(int Frames, double Seconds, double Fps, double? Low1Fps, int Hitches, double? MaxFrameMs)
{
    /// <summary>Tolkar svaret "OK frames seconds fps low1 hitches maxms" från FPS-mätaren.</summary>
    public static FrameWindow? Parse(string? line)
    {
        if (line is null) return null;
        var p = line.Trim().Split(' ');
        if (p.Length != 7 || p[0] != "OK") return null;
        static double? D(string s) => s == "-" ? null :
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0 ? v : null;
        if (!int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var frames)) return null;
        if (!int.TryParse(p[5], NumberStyles.None, CultureInfo.InvariantCulture, out var hitches)) return null;
        if (D(p[2]) is not { } seconds || D(p[3]) is not { } fps) return null;
        return new FrameWindow(frames, seconds, fps, D(p[4]), hitches, D(p[6]));
    }
}

public enum FpsHelperStatus
{
    /// <summary>Inte godkänd ännu.</summary>
    NotInstalled,

    /// <summary>Godkänd och installerad.</summary>
    Ready,

    /// <summary>Installerad, men NightSight har en nyare FPS-mätare som behöver godkännas igen.</summary>
    Outdated,
}

/// <summary>
/// FPS-mätaren (NightSight.Fps.exe). Den installeras en gång, efter användarens godkännande i UAC, till
/// %ProgramFiles%\NightSight (där bara administratörer kan skriva) tillsammans med en schemalagd uppgift som
/// startar den med administratörsbehörighet. Därefter kan NightSight starta den utan nya frågor.
/// </summary>
public static class FpsHelper
{
    public const string ExeName = "NightSight.Fps.exe";
    public const string TaskName = "NightSight FPS";

    /// <summary>Samma namn som i NightSight.Fps/Program.cs.</summary>
    public const string PipeName = "NightSight.Fps.v1";

    public static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NightSight");

    public static string InstalledExe => Path.Combine(InstallDir, ExeName);

    public static string ShippedExe => Path.Combine(AppContext.BaseDirectory, ExeName);

    private static FpsHelperStatus? _status;
    private static DateTime _lastStart;

    /// <summary>Om mätaren finns med i den här versionen av NightSight.</summary>
    public static bool IsShipped => File.Exists(ShippedExe);

    /// <summary>Status (cachad; <see cref="Refresh"/> läser om).</summary>
    public static FpsHelperStatus Status => _status ??= Read();

    public static FpsHelperStatus Refresh() => (_status = Read()).Value;

    private static FpsHelperStatus Read()
    {
        try
        {
            if (!File.Exists(InstalledExe) || !TaskExists()) return FpsHelperStatus.NotInstalled;
            if (IsShipped && Version(InstalledExe) != Version(ShippedExe)) return FpsHelperStatus.Outdated;
            return FpsHelperStatus.Ready;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "FPS-mätarens status kunde inte läsas");
            return FpsHelperStatus.NotInstalled;
        }
    }

    private static string? Version(string path) => FileVersionInfo.GetVersionInfo(path).FileVersion;

    private static bool TaskExists() => RunSchtasks($"/query /tn \"{TaskName}\"") == 0;

    /// <summary>Startar mätaren via den schemalagda uppgiften (ingen UAC-fråga). Gör inget om den redan körs.</summary>
    public static void EnsureRunning()
    {
        if (Status != FpsHelperStatus.Ready) return;
        if (DateTime.UtcNow - _lastStart < TimeSpan.FromSeconds(30)) return;
        _lastStart = DateTime.UtcNow;
        if (IsRunning()) return;
        var code = RunSchtasks($"/run /tn \"{TaskName}\"");
        if (code != 0)
        {
            Log.Information("FPS-mätaren kunde inte startas (schtasks {Code})", code);
            _status = null; // läs om, uppgiften kan ha tagits bort
        }
        else
        {
            Log.Information("FPS-mätaren startad");
        }
    }

    private static bool IsRunning()
    {
        var list = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName));
        foreach (var p in list) p.Dispose();
        return list.Length > 0;
    }

    /// <summary>Hämtar bildrutestatistik för en process sedan förra avläsningen. Null om mätaren inte svarar.</summary>
    public static FrameWindow? Read(int pid)
    {
        if (_status is not FpsHelperStatus.Ready) return null;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(300);
            var req = Encoding.ASCII.GetBytes(pid.ToString(CultureInfo.InvariantCulture) + "\n");
            pipe.Write(req, 0, req.Length);
            pipe.Flush();
            var buf = new byte[128];
            var n = 0;
            while (n < buf.Length)
            {
                var r = pipe.Read(buf, n, buf.Length - n);
                if (r == 0) break;
                n += r;
                if (buf[n - 1] == (byte)'\n') break;
            }
            return FrameWindow.Parse(Encoding.ASCII.GetString(buf, 0, n));
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "FPS-mätaren svarade inte");
            return null;
        }
    }

    internal static int RunSchtasks(string args)
    {
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p is null) return -1;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            if (!p.WaitForExit(10_000)) return -1;
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "schtasks kunde inte köras");
            return -1;
        }
    }
}
