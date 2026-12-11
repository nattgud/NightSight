using System.Diagnostics;
using NightSight.Core.Monitoring;
using NightSight.Core.Platform.Windows;
using NightSight.Core.Storage;
using Xunit;

namespace NightSight.Core.Tests;

public class DangerLightTests
{
    /// <summary>Låtsasslinga som sätter ihop rapporterna och svarar enligt Nanoleafs protokoll.</summary>
    private sealed class FakeStrip(byte reportId, byte power = 1, byte brightness = 200) : IHidLink
    {
        private readonly List<byte> _in = new();
        private readonly Queue<byte[]> _out = new();
        public readonly List<(byte R, byte G, byte B)> Frames = new();
        public byte Power = power, Brightness = brightness;
        public bool BreakOnRed;
        public int ReportSize => 64;

        public Task WriteAsync(byte id, byte[] report, CancellationToken ct)
        {
            Assert.Equal(64, report.Length);
            if (id != reportId) return Task.CompletedTask;
            _in.AddRange(report);
            var length = (_in[1] << 8) | _in[2];
            if (_in.Count < length + 3) return Task.CompletedTask;
            var p = _in.Skip(3).Take(length).ToArray();
            var type = _in[0];
            _in.Clear();
            byte[] answer = [0];
            switch (type)
            {
                case 0x02:
                    Assert.Equal(75 * 3, length);
                    if (BreakOnRed && p[0] == 255) throw new InvalidOperationException("urkopplad");
                    Frames.Add((p[0], p[1], p[2]));
                    Assert.Equal(p[..3], p[^3..]);
                    break;
                case 0x03: answer = [0, 75]; break;
                case 0x06: answer = [0, Power]; break;
                case 0x07: Power = p[0]; break;
                case 0x08: answer = [0, Brightness]; break;
                case 0x09: Brightness = p[0]; break;
            }
            _out.Enqueue([0x85, 0, 2, 1, 1]); // knapptryck mitt i ska hoppas över
            _out.Enqueue([(byte)(0x80 + type), 0, (byte)answer.Length, .. answer, 0, 0, 0]);
            return Task.CompletedTask;
        }

        public async Task<byte[]> ReadAsync(CancellationToken ct)
        {
            if (_out.Count == 0) await Task.Delay(Timeout.Infinite, ct);
            return _out.Dequeue();
        }

        public void Dispose() { }
    }

    private sealed class Flag : IDisposable
    {
        public bool Released;
        public void Dispose() => Released = true;
    }

    [Theory]
    [InlineData(0, 1, 200)]
    [InlineData(1, 0, 10)]
    public async Task Blinks_red_and_restores(byte reportId, byte power, byte brightness)
    {
        var fake = new FakeStrip(reportId, power, brightness);
        using var strip = await NanoleafStrip.ConnectAsync(fake, default);
        Assert.Equal(75, strip!.Zones);
        var pause = new Flag();
        await DangerLight.BlinkAsync(strip, () => pause, TimeSpan.Zero, default);
        Assert.Equal(5, fake.Frames.Count(f => f == (255, 0, 0)));
        Assert.True(pause.Released);
        Assert.Equal((power, brightness), (fake.Power, fake.Brightness));
    }

    [Fact]
    public async Task Pause_is_released_when_the_strip_breaks()
    {
        using var strip = await NanoleafStrip.ConnectAsync(new FakeStrip(0) { BreakOnRed = true }, default);
        var pause = new Flag();
        await Assert.ThrowsAsync<InvalidOperationException>(() => DangerLight.BlinkAsync(strip!, () => pause, TimeSpan.Zero, default));
        Assert.True(pause.Released);
    }

    [Fact]
    public async Task Silent_device_is_rejected() => Assert.Null(await NanoleafStrip.ConnectAsync(new FakeStrip(9), default));

    [Fact]
    public void Only_sustained_heat_blinks()
    {
        var d = new DangerState();
        var s = new MonitorSettings();
        var t = DateTimeOffset.UnixEpoch.AddYears(50);
        var hot = new SensorSnapshot(99, 60, null, null);
        Assert.False(d.ShouldBlink(t, hot, s));
        Assert.False(d.ShouldBlink(t.AddSeconds(30), SensorSnapshot.Empty, s));
        Assert.False(d.ShouldBlink(t.AddSeconds(40), hot, s));
        Assert.True(d.ShouldBlink(t.AddSeconds(100), hot, s));
        Assert.False(d.ShouldBlink(t.AddSeconds(110), hot, s));
        Assert.True(d.ShouldBlink(t.AddSeconds(220), hot, s));
    }

    private static bool Suspended(Process p)
    {
        p.Refresh();
        return p.Threads.Cast<ProcessThread>().All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
    }

    [Fact]
    public async Task Pause_ends_by_itself_after_the_limit()
    {
        if (!ProcessPause.IsSupported) return;
        using var p = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { CreateNoWindow = true })!;
        try
        {
            await Task.Delay(300);
            var pause = ProcessPause.TryPause([p.Id], TimeSpan.FromSeconds(1));
            Assert.NotNull(pause);
            await Task.Delay(300);
            Assert.True(Suspended(p));
            await Task.Delay(1500); // ingen Dispose: tidsgränsen ska släppa
            Assert.False(Suspended(p));
            GC.KeepAlive(pause);
        }
        finally
        {
            p.Kill();
        }
    }
}
