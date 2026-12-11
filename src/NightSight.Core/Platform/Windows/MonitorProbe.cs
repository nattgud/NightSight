using System.Diagnostics;
using System.Runtime.InteropServices;
using Serilog;
using NightSight.Core.Monitoring;

namespace NightSight.Core.Platform.Windows;

/// <summary>
/// Läser processor, minne och grafikkort per process. Processlistan hämtas med ett enda
/// systemanrop (NtQuerySystemInformation) utan att öppna några processer, så det är billigt
/// och fungerar även för processer som tillhör andra användare.
/// </summary>
public sealed class MonitorProbe : IMonitorProbe
{
    private (ulong Idle, ulong Kernel, ulong User)? _prevSystem;
    private Dictionary<(int Pid, long Create), long> _prevProcTimes = new();
    private long _prevProcStamp;
    private Dictionary<string, CounterSample> _prevGpu = new();
    private bool _gpuCountersMissing;

    public double TotalCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        var cur = (Idle: ToUlong(idle), Kernel: ToUlong(kernel), User: ToUlong(user));
        var prev = _prevSystem;
        _prevSystem = cur;
        if (prev is null) return 0;
        var idleD = cur.Idle - prev.Value.Idle;
        var total = cur.Kernel - prev.Value.Kernel + (cur.User - prev.Value.User); // kernel inkluderar idle
        if (total == 0) return 0;
        return Math.Clamp(100.0 * (total - idleD) / total, 0, 100);
    }

    private ulong[]? _prevCoreBusy;
    private ulong[]? _prevCoreTotal;

    /// <summary>
    /// Belastningen på den hårdast arbetande processorkärnan sedan förra anropet (0–100).
    /// Spel begränsas ofta av en enda tråd, vilket inte syns i totalen på en dator med många kärnor.
    /// </summary>
    public double? MaxCoreCpuPercent()
    {
        var cores = Environment.ProcessorCount;
        const int entry = 48; // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION
        var size = entry * cores;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQuerySystemInformation(8 /* SystemProcessorPerformanceInformation */, buf, size, out var got) != 0) return null;
            var n = Math.Min(cores, got / entry);
            var busy = new ulong[n];
            var total = new ulong[n];
            for (var i = 0; i < n; i++)
            {
                var idle = (ulong)Marshal.ReadInt64(buf, i * entry);
                var kernel = (ulong)Marshal.ReadInt64(buf, i * entry + 8); // inkluderar idle
                var user = (ulong)Marshal.ReadInt64(buf, i * entry + 16);
                total[i] = kernel + user;
                busy[i] = total[i] - Math.Min(idle, total[i]);
            }
            var pb = _prevCoreBusy;
            var pt = _prevCoreTotal;
            _prevCoreBusy = busy;
            _prevCoreTotal = total;
            if (pb is null || pt is null || pb.Length != n) return null;
            double max = 0;
            for (var i = 0; i < n; i++)
            {
                var dt = total[i] - pt[i];
                if (dt == 0 || total[i] < pt[i]) continue;
                max = Math.Max(max, 100.0 * (busy[i] - pb[i]) / dt);
            }
            return Math.Clamp(max, 0, 100);
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    public double MemoryLoadPercent()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) ? m.dwMemoryLoad : 0;
    }

    public IReadOnlyList<ProcessCpu> ProcessCpu()
    {
        var snapshot = ReadProcesses();
        var now = Stopwatch.GetTimestamp();
        var result = new List<ProcessCpu>();
        var current = new Dictionary<(int, long), long>(snapshot.Count);
        foreach (var p in snapshot) current[(p.Pid, p.CreateTime)] = p.CpuTime100ns;

        if (_prevProcStamp != 0)
        {
            var wall100ns = (now - _prevProcStamp) * 10_000_000.0 / Stopwatch.Frequency;
            var capacity = wall100ns * Environment.ProcessorCount;
            if (capacity > 0)
            {
                foreach (var p in snapshot)
                {
                    if (p.Pid == 0) continue;
                    if (!_prevProcTimes.TryGetValue((p.Pid, p.CreateTime), out var before)) continue;
                    var pct = Math.Clamp(100.0 * (p.CpuTime100ns - before) / capacity, 0, 100);
                    result.Add(new ProcessCpu(p.Pid, p.Name, pct));
                }
            }
        }
        _prevProcTimes = current;
        _prevProcStamp = now;
        return result;
    }

    public IReadOnlyList<ProcessMemory> ProcessMemory() =>
        ReadProcesses().Where(p => p.Pid != 0).Select(p => new ProcessMemory(p.Pid, p.Name, p.PrivateBytes)).ToList();

    public IReadOnlyList<ProcessWrites> ProcessWrites() =>
        ReadProcesses().Where(p => p.Pid != 0).Select(p => new ProcessWrites(p.Pid, p.CreateTime, p.Name, p.WrittenBytes)).ToList();

    private readonly SsdApi _ssd = new();
    public long? SsdWritten() => _ssd.TotalWrittenSinceBoot();

    public IReadOnlyList<ProcessGpu> ProcessGpu()
    {
        if (_gpuCountersMissing) return Array.Empty<ProcessGpu>();
        try
        {
            if (!PerformanceCounterCategory.Exists("GPU Engine"))
            {
                _gpuCountersMissing = true;
                return Array.Empty<ProcessGpu>();
            }
            var data = new PerformanceCounterCategory("GPU Engine").ReadCategory();
            var util = data["Utilization Percentage"];
            if (util is null) return Array.Empty<ProcessGpu>();

            var current = new Dictionary<string, CounterSample>();
            // pid -> motortyp -> summa
            var perPid = new Dictionary<int, Dictionary<string, double>>();
            foreach (InstanceData inst in util.Values)
            {
                var name = inst.InstanceName;
                current[name] = inst.Sample;
                if (!_prevGpu.TryGetValue(name, out var prev)) continue;
                if (!TryParseInstance(name, out var pid, out var engType)) continue;
                var v = CounterSample.Calculate(prev, inst.Sample);
                if (float.IsNaN(v) || v <= 0) continue;
                if (!perPid.TryGetValue(pid, out var byType)) perPid[pid] = byType = new();
                byType[engType] = byType.GetValueOrDefault(engType) + v;
            }
            _prevGpu = current;

            if (perPid.Count == 0) return Array.Empty<ProcessGpu>();
            var names = ReadProcesses().ToDictionary(p => p.Pid, p => p.Name);
            return perPid
                .Where(kv => names.ContainsKey(kv.Key))
                .Select(kv => new ProcessGpu(kv.Key, names[kv.Key], Math.Min(100, kv.Value.Values.Max())))
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "GPU-räknare kunde inte läsas");
            return Array.Empty<ProcessGpu>();
        }
    }

    /// <summary>Instansnamn ser ut som "pid_1234_luid_0x..._phys_0_eng_0_engtype_3D".</summary>
    internal static bool TryParseInstance(string name, out int pid, out string engType)
    {
        pid = 0;
        engType = "";
        if (!name.StartsWith("pid_", StringComparison.Ordinal)) return false;
        var end = name.IndexOf('_', 4);
        if (end < 0 || !int.TryParse(name.AsSpan(4, end - 4), out pid)) return false;
        var et = name.IndexOf("engtype_", StringComparison.Ordinal);
        engType = et >= 0 ? name[(et + 8)..] : "";
        return true;
    }

    private (int Pid, long Create, long Cpu, long Stamp)? _gamePrev;

    public GameProcessStats? GameProcess(int pid)
    {
        try
        {
            var snapshot = ReadProcesses();
            var now = Stopwatch.GetTimestamp();
            var game = snapshot.FirstOrDefault(p => p.Pid == pid);
            if (game is null) return null;
            double? cores = null;
            if (_gamePrev is { } prev && prev.Pid == pid && prev.Create == game.CreateTime)
            {
                var wall100ns = (now - prev.Stamp) * 10_000_000.0 / Stopwatch.Frequency;
                if (wall100ns > 0) cores = Math.Clamp((game.CpuTime100ns - prev.Cpu) / wall100ns, 0, Environment.ProcessorCount);
            }
            _gamePrev = (pid, game.CreateTime, game.CpuTime100ns, now);
            var others = snapshot
                .Where(p => p.Pid != pid && p.Pid > 4)
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase) // t.ex. alla Chrome-processer tillsammans
                .Select(g => new ProcessMemory(g.First().Pid, g.Key, g.Sum(p => p.PrivateBytes)))
                .OrderByDescending(p => p.PrivateBytes)
                .Take(3)
                .ToList();
            return new GameProcessStats(cores, game.PrivateBytes, others);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Spelprocessen kunde inte läsas");
            return null;
        }
    }

    public double? ProcessVramMb(int pid)
    {
        if (_gpuCountersMissing) return null;
        try
        {
            if (!PerformanceCounterCategory.Exists("GPU Process Memory")) return null;
            var data = new PerformanceCounterCategory("GPU Process Memory").ReadCategory();
            var dedicated = data["Dedicated Usage"];
            if (dedicated is null) return null;
            var prefix = $"pid_{pid}_";
            double total = 0;
            var found = false;
            foreach (InstanceData inst in dedicated.Values)
            {
                if (!inst.InstanceName.StartsWith(prefix, StringComparison.Ordinal)) continue;
                total += inst.RawValue;
                found = true;
            }
            return found ? total / (1024 * 1024) : null;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Grafikminne per process kunde inte läsas");
            return null;
        }
    }

    public bool HasVisibleWindow(int pid)
    {
        var found = false;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner == pid && IsWindowVisible(hwnd) && GetWindowTextLength(hwnd) > 0)
            {
                found = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // ---- processlistan ----

    internal sealed record RawProcess(int Pid, string Name, long CreateTime, long CpuTime100ns, long PrivateBytes, long WrittenBytes);

    private static List<RawProcess> ReadProcesses()
    {
        var size = 512 * 1024;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQuerySystemInformation(5 /* SystemProcessInformation */, buf, size, out var needed);
                if (status == unchecked((int)0xC0000004)) // STATUS_INFO_LENGTH_MISMATCH
                {
                    size = Math.Max(needed, size) + 64 * 1024;
                    continue;
                }
                if (status != 0) return new List<RawProcess>();
                return Parse(buf);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        return new List<RawProcess>();
    }

    // Offsets i SYSTEM_PROCESS_INFORMATION för 64-bitars Windows.
    private const int OffNext = 0, OffCreate = 32, OffUser = 40, OffKernel = 48, OffNameLen = 56, OffNameBuf = 64, OffPid = 80, OffPrivate = 200, OffWritten = 240;

    private static List<RawProcess> Parse(IntPtr buf)
    {
        var list = new List<RawProcess>(400);
        var p = buf;
        while (true)
        {
            var next = Marshal.ReadInt32(p, OffNext);
            var pid = (int)Marshal.ReadInt64(p, OffPid);
            var nameLen = (ushort)Marshal.ReadInt16(p, OffNameLen);
            var namePtr = Marshal.ReadIntPtr(p, OffNameBuf);
            var name = pid == 0 ? "Idle" : namePtr == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(namePtr, nameLen / 2);
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            var create = Marshal.ReadInt64(p, OffCreate);
            var cpu = Marshal.ReadInt64(p, OffUser) + Marshal.ReadInt64(p, OffKernel);
            var priv = Marshal.ReadInt64(p, OffPrivate);
            list.Add(new RawProcess(pid, name, create, cpu, priv, Marshal.ReadInt64(p, OffWritten)));
            if (next == 0) break;
            p += next;
        }
        return list;
    }

    internal static IReadOnlyList<RawProcess> ReadProcessesForTest() => ReadProcesses();

    private static ulong ToUlong(FILETIME f) => ((ulong)f.dwHighDateTime << 32) | f.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
}
