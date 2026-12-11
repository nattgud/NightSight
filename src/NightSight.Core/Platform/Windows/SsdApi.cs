using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Serilog;

namespace NightSight.Core.Platform.Windows;

/// <summary>Läser slitage och skriven mängd från SSD-diskar. Öppnar disken utan läs- eller skrivrätt, så ingen administratör behövs.</summary>
public sealed class SsdApi : ISsdApi
{
    private const uint QueryProperty = 0x2D1400, DiskPerformance = 0x70020;
    private const int MaxDisks = 16;

    public IReadOnlyList<SsdInfo> Read()
    {
        var list = new List<SsdInfo>();
        ForEachSsd((index, h) =>
        {
            var (wear, written) = NvmeHealth(h);
            list.Add(new SsdInfo(index, Name(h) ?? $"SSD {index}", wear, written, WrittenSinceBoot(h)));
        });
        return list;
    }

    public long? TotalWrittenSinceBoot()
    {
        long total = 0;
        var any = false;
        ForEachSsd((_, h) =>
        {
            if (WrittenSinceBoot(h) is not { } w) return;
            total += w;
            any = true;
        });
        return any ? total : null;
    }

    private static void ForEachSsd(Action<int, SafeFileHandle> action)
    {
        for (var i = 0; i < MaxDisks; i++)
        {
            try
            {
                using var h = CreateFile($@"\\.\PhysicalDrive{i}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (!h.IsInvalid && IsSsd(h)) action(i, h);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Disk {Disk} kunde inte läsas", i);
            }
        }
    }

    private static bool IsSsd(SafeFileHandle h)
    {
        var q = new byte[12];
        q[0] = 7; // StorageDeviceSeekPenaltyProperty
        var o = new byte[12];
        return DeviceIoControl(h, QueryProperty, q, q.Length, o, o.Length, out var got, IntPtr.Zero) && got >= 9 && o[8] == 0;
    }

    private static string? Name(SafeFileHandle h)
    {
        var o = new byte[1024];
        if (!DeviceIoControl(h, QueryProperty, new byte[12], 12, o, o.Length, out var got, IntPtr.Zero) || got < 20) return null;
        var at = BitConverter.ToInt32(o, 16); // ProductIdOffset
        if (at <= 0 || at >= got) return null;
        var end = Array.IndexOf(o, (byte)0, at);
        var s = Encoding.ASCII.GetString(o, at, (end < 0 ? got : end) - at).Trim();
        return s.Length == 0 ? null : s;
    }

    private static long? WrittenSinceBoot(SafeFileHandle h)
    {
        var o = new byte[128];
        return DeviceIoControl(h, DiskPerformance, null, 0, o, o.Length, out var got, IntPtr.Zero) && got >= 16 ? BitConverter.ToInt64(o, 8) : null;
    }

    /// <summary>NVMe-diskens egen hälsologg (sida 2). SATA-diskar svarar inte här.</summary>
    private static (int? Wear, double? WrittenTb) NvmeHealth(SafeFileHandle h)
    {
        var b = new byte[560];
        void Put(int at, int v) => BitConverter.TryWriteBytes(b.AsSpan(at), v);
        Put(0, 50);   // StorageDeviceProtocolSpecificProperty
        Put(8, 3);    // ProtocolTypeNvme
        Put(12, 2);   // NVMeDataTypeLogPage
        Put(16, 2);   // SMART / Health
        Put(24, 40);  // ProtocolDataOffset
        Put(28, 512);
        if (!DeviceIoControl(h, QueryProperty, b, b.Length, b, b.Length, out var got, IntPtr.Zero) || got < 560) return (null, null);
        const int log = 48;
        var written = BitConverter.ToUInt64(b, log + 48);
        if (written == 0) return (null, null); // tom logg: disken rapporterar inte
        return (b[log + 5], written * 512_000.0 / 1e12);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
