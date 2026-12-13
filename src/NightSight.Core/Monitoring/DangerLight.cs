using NightSight.Core.Platform.Windows;
using NightSight.Core.Storage;
using Serilog;

namespace NightSight.Core.Monitoring;

public enum BlinkResult
{
    Done,
    NotFound,
    Busy,
    Failed,
}

/// <summary>Avgör när hårdvaran är i ett farligt läge: för varm i minst en minut. Påminner varannan minut så länge det varar.</summary>
internal sealed class DangerState
{
    public static readonly TimeSpan Sustained = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Repeat = TimeSpan.FromMinutes(2);

    private DateTimeOffset? _cpuSince, _gpuSince, _last;

    public bool ShouldBlink(DateTimeOffset now, SensorSnapshot sensors, MonitorSettings s)
    {
        var cpu = Held(ref _cpuSince, sensors.CpuTempC > sensors.CpuWarnAboveC(s), now);
        var gpu = Held(ref _gpuSince, sensors.GpuTempC > s.GpuTempWarningC, now);
        if (!cpu && !gpu) return false;
        if (_last is { } last && now >= last && now - last < Repeat) return false;
        _last = now;
        return true;
    }

    private static bool Held(ref DateTimeOffset? since, bool hot, DateTimeOffset now)
    {
        if (!hot)
        {
            since = null;
            return false;
        }
        if (since is null || since > now) since = now;
        return now - since >= Sustained;
    }
}

/// <summary>Blinkar rött med en Nanoleaf-ljusslinga. Nanoleafs eget program pausas bara under själva blinket.</summary>
public static class DangerLight
{
    private const int Blinks = 5;
    private static readonly TimeSpan Half = TimeSpan.FromMilliseconds(350);
    private static readonly SemaphoreSlim One = new(1, 1);
    private static CancellationTokenSource _stop = new();

    public static bool IsConnected => NanoleafStrip.IsConnected();

    public static async Task<BlinkResult> BlinkAsync()
    {
        if (!await One.WaitAsync(0).ConfigureAwait(false)) return BlinkResult.Busy;
        try
        {
            var ct = _stop.Token;
            // Slingan öppnas och måste svara innan något pausas.
            using var strip = await NanoleafStrip.OpenAsync(ct).ConfigureAwait(false);
            if (strip is null) return BlinkResult.NotFound;
            var apps = ProcessPause.FindNanoleafApps();
            await BlinkAsync(strip, () => ProcessPause.TryPause(apps), Half, ct).ConfigureAwait(false);
            Log.Information("Ljusslingan blinkade rött ({Apps} Nanoleaf-processer, paus stöds: {Supported})", apps.Count, ProcessPause.IsSupported);
            return BlinkResult.Done;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Ljusslingan kunde inte blinka");
            return BlinkResult.Failed;
        }
        finally
        {
            One.Release();
        }
    }

    internal static async Task BlinkAsync(NanoleafStrip strip, Func<IDisposable?> pause, TimeSpan half, CancellationToken ct)
    {
        var power = await strip.GetPowerAsync(ct).ConfigureAwait(false);
        var brightness = await strip.GetBrightnessAsync(ct).ConfigureAwait(false);
        using var paused = pause();
        try
        {
            if (power == false) await strip.SetPowerAsync(true, ct).ConfigureAwait(false);
            if (brightness < 128) await strip.SetBrightnessAsync(255, ct).ConfigureAwait(false);
            for (var i = 0; i < Blinks; i++)
            {
                await strip.FillAsync(255, 0, 0, ct).ConfigureAwait(false);
                await Task.Delay(half, ct).ConfigureAwait(false);
                await strip.FillAsync(0, 0, 0, ct).ConfigureAwait(false);
                await Task.Delay(half, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            // Färgerna går inte att läsa tillbaka. Ett varmt sken ligger kvar tills Nanoleafs program skickar nästa bild.
            var end = CancellationToken.None;
            await strip.FillAsync(120, 75, 40, end).ConfigureAwait(false);
            if (brightness is { } b and < 128) await strip.SetBrightnessAsync(b, end).ConfigureAwait(false);
            if (power == false) await strip.SetPowerAsync(false, end).ConfigureAwait(false);
        }
    }

    /// <summary>Avbryter ett pågående blink när NightSight stängs. Pausen släpps även om det här aldrig hinner köras.</summary>
    public static void Stop()
    {
        _stop.Cancel();
        if (One.Wait(TimeSpan.FromSeconds(2))) One.Release();
        _stop = new CancellationTokenSource();
    }
}
