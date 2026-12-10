using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace NightSight.Fps;

/// <summary>
/// NightSight FPS-mätare. Startas av NightSight via en schemalagd uppgift (godkänd en gång av användaren)
/// när ett spel körs, och avslutar sig själv när ingen har frågat på 90 sekunder.
///
/// Den enda indata som tas emot är ett processnummer per rad i en namngiven pipe som bara den inloggade
/// användaren kommer åt. Svaret är bildrutestatistik för den processen. Inga filer, kommandon eller sökvägar tas emot.
/// </summary>
internal static class Program
{
    public const string PipeName = "NightSight.Fps.v1";
    private static readonly TimeSpan IdleExit = TimeSpan.FromSeconds(90);

    private static int Main()
    {
        using var single = new Mutex(true, @"Global\NightSight.Fps", out var first);
        if (!first) return 0;
        if (!IsElevated()) return 5;

        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch
        {
            // Inte viktigt.
        }

        var counter = new FrameCounter(Stopwatch.GetTimestamp());
        using var trace = new PresentTrace(counter);
        var err = trace.Start();
        if (err != 0) return (int)Math.Min(err, int.MaxValue);

        Serve(counter);
        return 0;
    }

    private static void Serve(FrameCounter counter)
    {
        var lastRequest = Stopwatch.StartNew();
        while (lastRequest.Elapsed < IdleExit)
        {
            using var pipe = CreatePipe();
            using var cts = new CancellationTokenSource(IdleExit - lastRequest.Elapsed);
            try
            {
                pipe.WaitForConnectionAsync(cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                using var read = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                var line = ReadLine(pipe, read.Token);
                string answer;
                if (line is not null && int.TryParse(line, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var pid) && pid > 0)
                {
                    lastRequest.Restart();
                    var summary = counter.Take(pid, Stopwatch.GetTimestamp(), Stopwatch.Frequency);
                    answer = summary is { } s ? s.ToLine() : "NONE";
                }
                else
                {
                    answer = "ERR";
                }
                var bytes = Encoding.ASCII.GetBytes(answer + "\n");
                pipe.Write(bytes, 0, bytes.Length);
                pipe.Flush();
                pipe.WaitForPipeDrain();
            }
            catch
            {
                // En klient som försvann eller skickade skräp: vänta på nästa.
            }
        }
    }

    /// <summary>Läser en rad på högst 16 tecken.</summary>
    private static string? ReadLine(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var buf = new byte[16];
        var n = 0;
        while (n < buf.Length)
        {
            var r = pipe.ReadAsync(buf.AsMemory(n, 1), ct).AsTask().GetAwaiter().GetResult();
            if (r == 0) break;
            if (buf[n] == (byte)'\n') return Encoding.ASCII.GetString(buf, 0, n).Trim();
            n++;
        }
        return null;
    }

    /// <summary>Bara den inloggade användaren (och SYSTEM/administratörer) kommer åt pipen, aldrig över nätverket.</summary>
    private static NamedPipeServerStream CreatePipe()
    {
        var sec = new PipeSecurity();
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        sec.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 256, 256, sec);
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
