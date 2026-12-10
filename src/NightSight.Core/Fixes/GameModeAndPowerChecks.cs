using System.Text.Json;
using NightSight.Core.Models;
using NightSight.Core.Platform;
using NightSight.Core.Storage;

namespace NightSight.Core.Fixes;

/// <summary>Fas 1: Spelläge (HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled).</summary>
public sealed class GameModeCheck : CheckBase
{
    internal const string Key = @"Software\Microsoft\GameBar";
    internal const string Value = "AutoGameModeEnabled";
    private readonly SystemContext _ctx;

    public GameModeCheck(SystemContext ctx) => _ctx = ctx;

    public override string Id => "game-mode";
    public override string Category => Categories.Settings;
    public override string Title => L.T("Spelläge i Windows", "Game Mode in Windows");
    public override bool CanAutoFix => true;

    private sealed record Saved(bool Existed, int? Value);

    private static string Explanation =>
        L.T("Spelläge gör att Windows prioriterar spelet du spelar: uppdateringar och bakgrundsarbete skjuts upp medan du spelar. ", "Game Mode makes Windows prioritize the game you are playing: updates and background work are postponed while you play. ") +
        L.T("Det är påslaget som standard i Windows 10 och 11, men kan ha stängts av.", "It is on by default in Windows 10 and 11, but may have been turned off.");

    private int? Current() => _ctx.Registry.GetValue(RegHive.CurrentUser, Key, Value) is int i ? i : null;

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var v = Current();
        if (v is null or 1)
        {
            return Task.FromResult(Ok(L.T("Spelläge är påslaget.", "Game Mode is on."), Explanation, v is null ? L.T("Standard (på)", "Default (on)") : L.T("På", "On"), L.T("På", "On")));
        }
        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low, L.T("Spelläge är avstängt.", "Game Mode is off."), Explanation, L.T("Av", "Off"), L.T("På", "On"), new[]
        {
            L.T("Klicka på \"Fixa automatiskt\", eller gör så här:", "Click \"Fix automatically\", or do this:"),
            L.T("Öppna Inställningar → Spel → Spelläge.", "Open Settings → Gaming → Game Mode."),
            L.T("Slå på \"Spelläge\".", "Turn on \"Game Mode\"."),
        }));
    }

    public override Task<FixPreview?> PreviewFixAsync(CancellationToken ct = default) =>
        Task.FromResult<FixPreview?>(Current() is 0 ? new FixPreview(Id, Title, new[] { new FixPreviewItem(L.T("Spelläge", "Game Mode"), L.T("Av", "Off"), L.T("På", "On")) }) : null);

    public override Task<ChangeRecord> FixAsync(FixContext context, CancellationToken ct = default)
    {
        var raw = _ctx.Registry.GetValue(RegHive.CurrentUser, Key, Value);
        var saved = new Saved(raw is not null, raw as int?);
        _ctx.Registry.SetUserDword(Key, Value, 1);
        return Task.FromResult(new ChangeRecord
        {
            CheckId = Id,
            Title = Title,
            Description = L.T("Spelläge: Av → På", "Game Mode: Off → On"),
            OriginalValue = JsonSerializer.Serialize(saved, Json.Options),
            NewValue = "1",
        });
    }

    public override Task UndoAsync(ChangeRecord record, FixContext context, CancellationToken ct = default)
    {
        var saved = JsonSerializer.Deserialize<Saved>(record.OriginalValue, Json.Options) ?? throw new FixException(L.T("Ursprungsvärdet saknas.", "The original value is missing."));
        if (saved.Existed && saved.Value is { } v) _ctx.Registry.SetUserDword(Key, Value, v);
        else _ctx.Registry.DeleteUserValue(Key, Value);
        return Task.CompletedTask;
    }
}

/// <summary>Fas 1: Energischema Hög prestanda (stationära; bärbara endast med laddare och om användaren aktiverat det).</summary>
public sealed class PowerPlanCheck : CheckBase
{
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid UltimatePerformance = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    private readonly SystemContext _ctx;
    private readonly Func<AppSettings> _settings;

    public PowerPlanCheck(SystemContext ctx, Func<AppSettings> settings)
    {
        _ctx = ctx;
        _settings = settings;
    }

    public override string Id => "power-plan";
    public override string Category => Categories.Settings;
    public override string Title => L.T("Energischema", "Power plan");
    public override bool CanAutoFix => true;

    private sealed record Saved(Guid Scheme, string Name);

    private static string Explanation =>
        L.T("Energischemat styr hur snabbt processorn ökar sin hastighet. \"Hög prestanda\" låter den arbeta snabbare direkt, ", "The power plan controls how quickly the processor ramps up its speed. \"High performance\" lets it work faster right away, ") +
        L.T("vilket kan ge jämnare bildfrekvens i spel. Det drar lite mer ström, vilket spelar roll på bärbara datorer på batteri.", "which can give a steadier frame rate in games. It uses a little more power, which matters on laptops running on battery.");

    private bool IsHighPerf(Guid? g) => g == HighPerformance || g == UltimatePerformance;

    private string NameOf(Guid? g) =>
        g is null ? L.T("Okänt", "Unknown") : _ctx.Power.GetSchemes().FirstOrDefault(s => s.Id == g)?.Name ?? (g == Balanced ? L.T("Balanserad", "Balanced") : g.ToString()!);

    /// <summary>Sant om automatisk ändring är tillåten just nu.</summary>
    internal bool Allowed(out string reason)
    {
        var machine = _ctx.Machine;
        if (!machine.IsLaptop)
        {
            reason = "";
            return true;
        }
        if (!_settings().LaptopHighPerformanceOnAc)
        {
            reason = L.T("På bärbara datorer ändras energischemat bara om du slår på det under Inställningar.", "On laptops the power plan is only changed if you turn that on under Settings.");
            return false;
        }
        if (!_ctx.Power.GetStatus().OnAc)
        {
            reason = L.T("Datorn körs på batteri. Hög prestanda används bara när laddaren är ansluten.", "The PC is running on battery. High performance is only used when the charger is connected.");
            return false;
        }
        reason = "";
        return true;
    }

    protected override Task<CheckResult> RunCoreAsync(CancellationToken ct)
    {
        var active = _ctx.Power.GetActiveScheme();
        if (active is null) return Task.FromResult(Unknown(L.T("Energischemat kunde inte läsas.", "The power plan could not be read.")));
        var name = NameOf(active);
        if (IsHighPerf(active)) return Task.FromResult(Ok(L.T($"Energischemat är \"{name}\".", $"The power plan is \"{name}\"."), Explanation, name, L.T("Hög prestanda", "High performance")));

        var hasHigh = _ctx.Power.GetSchemes().Any(s => s.Id == HighPerformance);
        if (!hasHigh)
        {
            return Task.FromResult(Result(CheckStatus.Ok, Severity.Info,
                L.T($"Energischemat är \"{name}\". Hög prestanda finns inte på den här datorn.", $"The power plan is \"{name}\". High performance does not exist on this PC."),
                Explanation + L.T(" På många nya datorer finns bara \"Balanserad\" och i stället ett energiläge.", " Many new PCs only have \"Balanced\" and a power mode instead."),
                name, L.T("Bästa prestanda (energiläge)", "Best performance (power mode)"), new[]
                {
                    L.T("Öppna Inställningar → System → Ström (och batteri).", "Open Settings → System → Power (& battery)."),
                    L.T("Under \"Energiläge\", välj \"Bästa prestanda\".", "Under \"Power mode\", choose \"Best performance\"."),
                }));
        }

        if (!Allowed(out var reason))
        {
            return Task.FromResult(Result(CheckStatus.Ok, Severity.Info, L.T($"Energischemat är \"{name}\". {reason}", $"The power plan is \"{name}\". {reason}"), Explanation, name));
        }

        return Task.FromResult(Result(CheckStatus.ImprovementPossible, Severity.Low,
            L.T($"Energischemat är \"{name}\".", $"The power plan is \"{name}\"."), Explanation, name, L.T("Hög prestanda", "High performance"), new[]
            {
                L.T("Klicka på \"Fixa automatiskt\", eller gör så här:", "Click \"Fix automatically\", or do this:"),
                L.T("Tryck på Windows-tangenten, skriv \"Välj ett energischema\" och öppna det.", "Press the Windows key, type \"Choose a power plan\" and open it."),
                L.T("Välj \"Hög prestanda\" (finns ibland under \"Visa fler scheman\").", "Choose \"High performance\" (sometimes under \"Show additional plans\")."),
            }));
    }

    public override Task<FixPreview?> PreviewFixAsync(CancellationToken ct = default)
    {
        var active = _ctx.Power.GetActiveScheme();
        if (active is null || IsHighPerf(active) || !Allowed(out _) || _ctx.Power.GetSchemes().All(s => s.Id != HighPerformance))
        {
            return Task.FromResult<FixPreview?>(null);
        }
        var note = _ctx.Machine.IsLaptop ? L.T("Återställs automatiskt om laddaren kopplas ur.", "Reverted automatically if the charger is disconnected.") : null;
        return Task.FromResult<FixPreview?>(new FixPreview(Id, Title,
            new[] { new FixPreviewItem(L.T("Energischema", "Power plan"), NameOf(active), NameOf(HighPerformance)) }, note));
    }

    public override Task<ChangeRecord> FixAsync(FixContext context, CancellationToken ct = default)
    {
        if (!Allowed(out var reason)) throw new FixException(reason);
        var active = _ctx.Power.GetActiveScheme() ?? throw new FixException(L.T("Energischemat kunde inte läsas.", "The power plan could not be read."));
        var saved = new Saved(active, NameOf(active));
        if (!_ctx.Power.SetActiveScheme(HighPerformance)) throw new FixException(L.T("Windows kunde inte byta energischema.", "Windows could not change the power plan."));
        return Task.FromResult(new ChangeRecord
        {
            CheckId = Id,
            Title = Title,
            Description = L.T($"Energischema: {saved.Name} → {NameOf(HighPerformance)}", $"Power plan: {saved.Name} → {NameOf(HighPerformance)}"),
            OriginalValue = JsonSerializer.Serialize(saved, Json.Options),
            NewValue = HighPerformance.ToString(),
        });
    }

    public override Task UndoAsync(ChangeRecord record, FixContext context, CancellationToken ct = default)
    {
        var saved = JsonSerializer.Deserialize<Saved>(record.OriginalValue, Json.Options) ?? throw new FixException(L.T("Ursprungsvärdet saknas.", "The original value is missing."));
        var target = _ctx.Power.GetSchemes().Any(s => s.Id == saved.Scheme) ? saved.Scheme : Balanced;
        if (!_ctx.Power.SetActiveScheme(target)) throw new FixException(L.T("Windows kunde inte byta tillbaka energischemat.", "Windows could not change the power plan back."));
        return Task.CompletedTask;
    }
}
