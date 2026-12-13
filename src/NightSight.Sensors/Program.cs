using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace NightSight.Sensors;

/// <summary>
/// NightSights sensorläsare. Startas av NightSight via en schemalagd uppgift (godkänd en gång av användaren)
/// och avslutar sig själv när ingen har frågat på 90 sekunder.
///
/// Den enda indata som tas emot är "CPU" eller "ALL" i en namngiven pipe som bara den inloggade användaren
/// kommer åt. Den läser bara: fläktar, spänningar och klockor ändras aldrig, och minnesmodulerna rörs inte.
/// </summary>
internal static class Program
{
    /// <summary>Samma namn som i NightSight.Core/Monitoring/SensorsHelper.cs.</summary>
    public const string PipeName = "NightSight.Sensors.v1";
    private static readonly TimeSpan IdleExit = TimeSpan.FromSeconds(90);

    private static int Main()
    {
        using var single = new Mutex(true, @"Global\NightSight.Sensors", out var first);
        if (!first) return 0;
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 5;

        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch
        {
            // Inte viktigt.
        }

        var computer = new Computer { IsCpuEnabled = true, IsMotherboardEnabled = true };
        try
        {
            computer.Open();
            Serve(computer, identity.User!);
            return 0;
        }
        catch
        {
            return 1;
        }
        finally
        {
            try { computer.Close(); } catch { /* avslutas ändå */ }
        }
    }

    private static void Serve(Computer computer, SecurityIdentifier user)
    {
        var lastRequest = Stopwatch.StartNew();
        while (lastRequest.Elapsed < IdleExit)
        {
            using var pipe = CreatePipe(user);
            using var wait = new CancellationTokenSource(IdleExit - lastRequest.Elapsed);
            try
            {
                pipe.WaitForConnectionAsync(wait.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                using var io = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var answer = "ERR\n";
                var request = ReadLine(pipe, io.Token);
                if (request is "CPU" or "ALL")
                {
                    lastRequest.Restart();
                    answer = Collect(computer, request == "ALL");
                }
                pipe.WriteAsync(Encoding.UTF8.GetBytes(answer), io.Token).AsTask().GetAwaiter().GetResult();
                pipe.WaitForPipeDrain();
            }
            catch
            {
                // En klient som försvann eller skickade skräp: vänta på nästa.
            }
        }
    }

    /// <summary>En rad per sensor: S, del, namn, typ, sensor, värde. "L" är processorns egen gräns. "END" sist.</summary>
    private static string Collect(Computer computer, bool all)
    {
        var sb = new StringBuilder();
        foreach (var hw in computer.Hardware)
        {
            if (!all && hw.HardwareType != HardwareType.Cpu) continue;
            try
            {
                hw.Update();
                foreach (var sub in hw.SubHardware) sub.Update();
                foreach (var s in hw.Sensors.Concat(hw.SubHardware.SelectMany(x => x.Sensors)))
                {
                    if (s.SensorType is not (SensorType.Temperature or SensorType.Fan or SensorType.Voltage or SensorType.Power)) continue;
                    if (s.Value is not { } v || !float.IsFinite(v)) continue;
                    sb.Append("S\t").Append(hw.HardwareType).Append('\t').Append(Clean(hw.Name)).Append('\t').Append(s.SensorType)
                      .Append('\t').Append(Clean(s.Name)).Append('\t').Append(v.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
                }
                // Intel anger gränsen (TjMax) i processorn. AMD lämnar inte ut den, då saknas raden.
                var limit = hw.HardwareType != HardwareType.Cpu ? null : hw.Sensors.SelectMany(s => s.Parameters)
                    .Where(p => p.Name.StartsWith("TjMax", StringComparison.Ordinal)).Select(p => (float?)p.Value).Min();
                if (limit is { } l) sb.Append("L\t").Append(l.ToString("0.#", CultureInfo.InvariantCulture)).Append('\n');
            }
            catch
            {
                // En del som inte går att läsa får inte stoppa de andra.
            }
        }
        return sb.Append("END\n").ToString();
    }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();

    /// <summary>Läser en rad på högst 8 tecken.</summary>
    private static string? ReadLine(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var buf = new byte[8];
        for (var n = 0; n < buf.Length; n++)
        {
            if (pipe.ReadAsync(buf.AsMemory(n, 1), ct).AsTask().GetAwaiter().GetResult() == 0) return null;
            if (buf[n] == (byte)'\n') return Encoding.ASCII.GetString(buf, 0, n);
        }
        return null;
    }

    /// <summary>Bara den inloggade användaren (och SYSTEM/administratörer) kommer åt pipen, aldrig över nätverket.</summary>
    private static NamedPipeServerStream CreatePipe(SecurityIdentifier user)
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        sec.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 256, 16384, sec);
    }
}
