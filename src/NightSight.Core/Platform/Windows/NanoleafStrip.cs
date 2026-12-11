using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Serilog;

namespace NightSight.Core.Platform.Windows;

/// <summary>En öppen HID-anslutning. Rapporterna är utan rapport-id. Separat gränssnitt för testerna.</summary>
internal interface IHidLink : IDisposable
{
    int ReportSize { get; }
    Task WriteAsync(byte reportId, byte[] report, CancellationToken ct);
    Task<byte[]> ReadAsync(CancellationToken ct);
}

/// <summary>
/// Nanoleaf PC Screen Mirror Lightstrip (NL82K2) över USB. Meddelandena är typ (1 byte), längd (2 byte,
/// big endian) och innehåll; svaret har typen 0x80 + frågans typ.
/// https://nanoleaf.atlassian.net/wiki/spaces/nlapid/pages/2615574530
/// </summary>
internal sealed class NanoleafStrip : IDisposable
{
    private const string HardwareId = "vid_37fa&pid_8202";
    private const byte SetRgb = 0x02, GetLength = 0x03, GetPower = 0x06, SetPower = 0x07, GetBrightness = 0x08, SetBrightness = 0x09;
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromMilliseconds(250);

    private readonly IHidLink _link;
    private byte _reportId;

    private NanoleafStrip(IHidLink link) => _link = link;

    public int Zones { get; private set; }

    /// <summary>Är slingan inkopplad? Öppnar den inte.</summary>
    public static bool IsConnected()
    {
        try
        {
            return HidLink.Find(HardwareId).Count > 0;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "USB-enheterna kunde inte läsas");
            return false;
        }
    }

    /// <summary>Öppnar slingan och kontrollerar att den svarar. Null om den saknas eller är upptagen.</summary>
    public static async Task<NanoleafStrip?> OpenAsync(CancellationToken ct)
    {
        foreach (var path in HidLink.Find(HardwareId))
        {
            if (HidLink.Open(path) is { } link && await ConnectAsync(link, ct).ConfigureAwait(false) is { } strip) return strip;
        }
        return null;
    }

    internal static async Task<NanoleafStrip?> ConnectAsync(IHidLink link, CancellationToken ct)
    {
        var strip = new NanoleafStrip(link);
        try
        {
            // Rapport-id:t är inte dokumenterat: prova 0 och sedan 1, och lita bara på ett riktigt svar.
            foreach (var id in new byte[] { 0, 1 })
            {
                strip._reportId = id;
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    if (await strip.AskAsync(GetLength, ct).ConfigureAwait(false) is { } zones and > 0)
                    {
                        strip.Zones = zones;
                        return strip;
                    }
                }
            }
        }
        catch
        {
            strip.Dispose();
            throw;
        }
        strip.Dispose();
        return null;
    }

    public async Task<bool?> GetPowerAsync(CancellationToken ct) => await AskAsync(GetPower, ct).ConfigureAwait(false) is { } v ? v != 0 : null;

    public Task SetPowerAsync(bool on, CancellationToken ct) => SendAsync(SetPower, [(byte)(on ? 1 : 0)], ct);

    public Task<int?> GetBrightnessAsync(CancellationToken ct) => AskAsync(GetBrightness, ct);

    public Task SetBrightnessAsync(int value, CancellationToken ct) => SendAsync(SetBrightness, [(byte)value], ct);

    public Task FillAsync(byte r, byte g, byte b, CancellationToken ct)
    {
        var rgb = new byte[Zones * 3];
        for (var i = 0; i < rgb.Length; i += 3) (rgb[i], rgb[i + 1], rgb[i + 2]) = (r, g, b);
        return SendAsync(SetRgb, rgb, ct);
    }

    /// <summary>Ställer en fråga vars svar är felkod + ett värde.</summary>
    private async Task<int?> AskAsync(byte type, CancellationToken ct) =>
        await SendAsync(type, [], ct).ConfigureAwait(false) is [0, var value, ..] ? value : null;

    /// <summary>Skickar ett meddelande och väntar kort på svaret. Null om inget svar kom.</summary>
    private async Task<byte[]?> SendAsync(byte type, byte[] payload, CancellationToken ct)
    {
        byte[] message = [type, (byte)(payload.Length >> 8), (byte)payload.Length, .. payload];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReplyTimeout);
        try
        {
            for (var at = 0; at < message.Length; at += _link.ReportSize)
            {
                var report = new byte[_link.ReportSize];
                Array.Copy(message, at, report, 0, Math.Min(report.Length, message.Length - at));
                await _link.WriteAsync(_reportId, report, timeout.Token).ConfigureAwait(false);
            }
            while (true)
            {
                var r = await _link.ReadAsync(timeout.Token).ConfigureAwait(false);
                if (r.Length < 3 || r[0] != 0x80 + type) continue; // knapptryck eller svar till ett annat program
                var length = Math.Min((r[1] << 8) | r[2], r.Length - 3);
                return r[3..(3 + length)];
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (IOException ex)
        {
            Log.Debug(ex, "Slingan svarade inte");
            return null;
        }
    }

    public void Dispose() => _link.Dispose();

    private sealed class HidLink : IHidLink
    {
        private readonly FileStream _stream;
        private readonly int _inputSize;

        private HidLink(FileStream stream, int output, int input)
        {
            _stream = stream;
            ReportSize = output - 1; // första byten är rapport-id:t
            _inputSize = input;
        }

        public int ReportSize { get; }

        public static IReadOnlyList<string> Find(string hardwareId)
        {
            HidD_GetHidGuid(out var guid);
            if (CM_Get_Device_Interface_List_Size(out var size, ref guid, null, 0) != 0 || size <= 1) return [];
            var buffer = new char[size];
            if (CM_Get_Device_Interface_List(ref guid, null, buffer, size, 0) != 0) return [];
            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Where(p => p.Contains(hardwareId, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        public static HidLink? Open(string path)
        {
            const uint readWrite = 0xC0000000, share = 3, openExisting = 3, overlapped = 0x40000000;
            var handle = CreateFile(path, readWrite, share, IntPtr.Zero, openExisting, overlapped, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                Log.Debug("Slingan kunde inte öppnas ({Error})", Marshal.GetLastWin32Error());
                return null;
            }
            try
            {
                if (HidD_GetPreparsedData(handle, out var data))
                {
                    var ok = HidP_GetCaps(data, out var caps) == 0x00110000;
                    HidD_FreePreparsedData(data);
                    if (ok && caps.OutputReportByteLength > 4 && caps.InputReportByteLength > 4)
                    {
                        return new HidLink(new FileStream(handle, FileAccess.ReadWrite, 0, true), caps.OutputReportByteLength, caps.InputReportByteLength);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Slingans USB-uppgifter kunde inte läsas");
            }
            handle.Dispose();
            return null;
        }

        public async Task WriteAsync(byte reportId, byte[] report, CancellationToken ct) =>
            await _stream.WriteAsync((byte[])[reportId, .. report], ct).ConfigureAwait(false);

        public async Task<byte[]> ReadAsync(CancellationToken ct)
        {
            var buffer = new byte[_inputSize];
            var n = await _stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            return n > 1 ? buffer[1..n] : [];
        }

        public void Dispose() => _stream.Dispose();

        [StructLayout(LayoutKind.Sequential)]
        private struct HidCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
        }

        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
        private static extern int CM_Get_Device_Interface_List_Size(out int size, ref Guid guid, string? device, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_ListW")]
        private static extern int CM_Get_Device_Interface_List(ref Guid guid, string? device, [Out] char[] buffer, int size, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    }
}
