using System.Globalization;
using NightSight.Core.Storage;
using Serilog;

namespace NightSight.Core.Usage;

/// <summary>
/// Räknar hur många som använder NightSight. Högst en gång per dygn skickas versionsnumret och om det är första
/// gången den månaden eller någonsin. Inget ID och inget om användaren, datorn eller spelen skickas.
/// </summary>
public sealed class UsageCounter
{
    private static readonly Uri Address = new("https://anderssondavid.se/nightsight/ping");

    /// <summary>Versionen som lokala byggen får. De räknas inte.</summary>
    private const string LocalBuild = "0.1.0";

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };

    private readonly Func<AppSettings> _settings;
    private readonly Func<AppState> _state;
    private readonly Action<Action<AppState>> _update;
    private readonly string _version;
    private readonly Func<Dictionary<string, string>, CancellationToken, Task<bool>> _send;

    public UsageCounter(Func<AppSettings> settings, Func<AppState> state, Action<Action<AppState>> update, string version,
        Func<Dictionary<string, string>, CancellationToken, Task<bool>>? send = null)
    {
        _settings = settings;
        _state = state;
        _update = update;
        _version = version;
        _send = send ?? SendAsync;
    }

    public async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
            while (true)
            {
                await CountAsync(DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromHours(1), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Skickar dagens räkning om den inte redan är skickad. Misslyckas det görs ett nytt försök nästa timme.</summary>
    public async Task<bool> CountAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        try
        {
            if (_version == LocalBuild || !_settings().ShareUsageCount) return false;
            var today = now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var last = _state().LastUsageCount;
            if (last == today) return false;

            var fields = new Dictionary<string, string> { ["v"] = _version };
            if (last is null || !last.StartsWith(today[..7], StringComparison.Ordinal)) fields["m"] = "1";
            if (last is null) fields["n"] = "1";
            if (!await _send(fields, ct).ConfigureAwait(false)) return false;
            _update(s => s.LastUsageCount = today);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Användarräkningen kunde inte skickas");
            return false;
        }
    }

    private static async Task<bool> SendAsync(Dictionary<string, string> fields, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Address) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.UserAgent.ParseAdd("NightSight");
        using var r = await Http.SendAsync(request, ct).ConfigureAwait(false);
        return r.IsSuccessStatusCode;
    }
}
