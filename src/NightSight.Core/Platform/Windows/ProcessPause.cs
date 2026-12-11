using System.Diagnostics;
using System.Runtime.InteropServices;
using Serilog;

namespace NightSight.Core.Platform.Windows;

/// <summary>
/// Pausar andra program en kort stund. Pausen är knuten till ett handtag som Windows äger: försvinner
/// NightSight (avslut, krasch, Aktivitetshanteraren) stänger Windows handtaget och programmen fortsätter.
/// Saknas stödet (Windows 10) pausas ingenting. Använd aldrig NtSuspendProcess här – den pausen överlever oss.
/// </summary>
public sealed class ProcessPause : IDisposable
{
    /// <summary>Längsta möjliga paus. Släpps av en egen timer även om den som pausade har hängt sig.</summary>
    public static readonly TimeSpan MaxPause = TimeSpan.FromSeconds(6);

    private const uint SuspendResume = 0x0800, SetInformation = 0x0200;
    private const uint MaximumAllowed = 0x02000000;
    private const int Suspend = 0, Resume = 1;

    private readonly List<(IntPtr Process, IntPtr State)> _held = new();
    private readonly object _gate = new();
    private Timer? _limit;
    private bool _released;

    private ProcessPause()
    {
    }

    public static bool IsSupported { get; } =
        NativeLibrary.TryLoad("ntdll.dll", out var nt)
        && NativeLibrary.TryGetExport(nt, "NtCreateProcessStateChange", out _)
        && NativeLibrary.TryGetExport(nt, "NtChangeProcessState", out _);

    /// <summary>Pausar alla angivna processer, eller ingen alls (null).</summary>
    public static ProcessPause? TryPause(IReadOnlyList<int> pids, TimeSpan? max = null)
    {
        if (!IsSupported || pids.Count == 0) return null;
        var limit = max is { } m && m < MaxPause ? m : MaxPause;
        var pause = new ProcessPause();
        // Tidsgränsen startar före pausen, så att det aldrig finns en paus utan gräns.
        pause._limit = new Timer(_ => pause.Dispose(), null, limit, Timeout.InfiniteTimeSpan);
        foreach (var pid in pids)
        {
            if (pid == Environment.ProcessId || !pause.Add(pid))
            {
                pause.Dispose();
                return null;
            }
        }
        return pause;
    }

    private bool Add(int pid)
    {
        lock (_gate)
        {
            if (_released) return false;
            var process = OpenProcess(SuspendResume | SetInformation, false, pid);
            if (process == IntPtr.Zero) return false;
            if (NtCreateProcessStateChange(out var state, MaximumAllowed, IntPtr.Zero, process, 0) < 0)
            {
                CloseHandle(process);
                return false;
            }
            _held.Add((process, state));
            return NtChangeProcessState(state, process, Suspend, IntPtr.Zero, 0, 0) >= 0;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_released) return;
            _released = true;
            foreach (var (process, state) in _held)
            {
                NtChangeProcessState(state, process, Resume, IntPtr.Zero, 0, 0);
                CloseHandle(state); // räcker i sig: Windows släpper pausen när handtaget stängs
                CloseHandle(process);
            }
            _held.Clear();
            _limit?.Dispose();
        }
    }

    /// <summary>Nanoleafs egna program i den här användarens session.</summary>
    public static IReadOnlyList<int> FindNanoleafApps()
    {
        var found = new List<int>();
        try
        {
            using var self = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.Id != self.Id && p.SessionId == self.SessionId
                            && p.ProcessName.Contains("nanoleaf", StringComparison.OrdinalIgnoreCase)) found.Add(p.Id);
                    }
                    catch
                    {
                        // Processen hann avslutas.
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Processerna kunde inte läsas");
        }
        return found;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtCreateProcessStateChange(out IntPtr state, uint access, IntPtr attributes, IntPtr process, ulong reserved);

    [DllImport("ntdll.dll")]
    private static extern int NtChangeProcessState(IntPtr state, IntPtr process, int change, IntPtr extended, nint length, ulong reserved);
}
