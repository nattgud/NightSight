using Serilog;
using NightSight.Core.Platform.Windows;

namespace NightSight.Core.Monitoring;

/// <summary>Vad som begränsade datorn under en spelsession.</summary>
public enum GameVerdict
{
    /// <summary>För lite data (t.ex. grafikkortets belastning kunde inte läsas).</summary>
    Undetermined,

    /// <summary>Grafikkortet arbetar för fullt – det är grafikinställningarna som avgör flytet.</summary>
    GpuBound,

    /// <summary>Processorn hinner inte med; grafikkortet har kapacitet över.</summary>
    CpuBound,

    /// <summary>Både processor och grafikkort har gott om kapacitet kvar.</summary>
    Headroom,

    /// <summary>Datorn är väl utnyttjad utan tydlig flaskhals.</summary>
    Balanced,
}

/// <summary>Sammanfattning av en spelsession. Sparas i state.json (de senaste 20).</summary>
public sealed class GameSessionReport
{
    public string Game { get; set; } = "";
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public GameVerdict Verdict { get; set; }
    public double? GpuAvg { get; set; }
    public double CpuAvg { get; set; }
    public double? MaxCoreAvg { get; set; }
    public double RamMax { get; set; }
    public double? VramMaxPercent { get; set; }
    public double? GpuTempMax { get; set; }
    public double? CpuTempMax { get; set; }
    public double ThermalThrottleShare { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<string> Advice { get; set; } = new();

    public TimeSpan Duration => End - Start;
}

/// <summary>Ett mätvärde under spel.</summary>
public readonly record struct GameSample(
    double CpuPercent,
    double? MaxCorePercent,
    double MemoryPercent,
    double? GpuPercent,
    double? VramUsedMb,
    double? VramTotalMb,
    double? CpuTempC,
    double? GpuTempC,
    bool? GpuThermalThrottling);

/// <summary>
/// Följer spelsessioner (ett program i helskärm) och avgör efteråt om datorn har kapacitet över
/// eller kämpar. Ren logik utan systemanrop, så den kan testas med påhittade värden.
/// </summary>
/// <summary>En spelsession som tog slut innan det fanns tillräckligt med mätningar.</summary>
public sealed record ShortSession(string Game, DateTimeOffset Start, DateTimeOffset End);

public sealed class GameSessionTracker
{
    /// <summary>De första mätningarna hoppas över – laddningsskärmar ger missvisande värden.</summary>
    public const int WarmupSamples = 3;

    /// <summary>Minst så här många mätningar (à 10 s) efter uppvärmningen för en bedömning.</summary>
    public const int MinSamples = 12;

    /// <summary>Så många mätningar utan helskärm innan sessionen räknas som slut (30 s – tål en kort alt-tab).</summary>
    public const int EndAfterMisses = 3;

    /// <summary>Kortaste speltid i helskärm, i ett sträck, för en bedömning.</summary>
    public static TimeSpan MinimumPlayTime => TimeSpan.FromSeconds((WarmupSamples + MinSamples) * 10);

    /// <summary>Program som ofta körs i helskärm men inte är spel.</summary>
    public static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "iexplore",
        "vlc", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "potplayer", "potplayermini64", "wmplayer", "video.ui",
        "microsoft.media.player", "netflix", "spotify", "powerpnt", "explorer", "applicationframehost",
        "obs64", "discord", "teams", "ms-teams", "zoom", "acrord32", "acrobat", "nightsight.app",
    };

    private readonly Func<double> _gpuTempLimit;
    private readonly bool _hybridGraphics;
    private string? _game;
    private int _pid;
    private DateTimeOffset _start;
    private DateTimeOffset _lastSeen;
    private int _misses;
    private int _seen;
    private readonly List<GameSample> _samples = new();

    public GameSessionTracker(Func<double> gpuTempLimit, bool hybridGraphics)
    {
        _gpuTempLimit = gpuTempLimit;
        _hybridGraphics = hybridGraphics;
    }

    /// <summary>Namnet på spelet som körs just nu, annars null.</summary>
    public string? CurrentGame => _game;

    public bool IsActive => _game is not null;

    /// <summary>Antal mätningar som räknas i pågående session (efter uppvärmningen).</summary>
    public int Measured => _samples.Count;

    /// <summary>Senaste session som var för kort för en bedömning, eller null.</summary>
    public ShortSession? LastTooShort { get; private set; }

    /// <summary>
    /// Matar in en mätning. Returnerar en rapport när en session just har tagit slut och var lång nog.
    /// <paramref name="app"/> behövs bara när en session kan börja eller byta program.
    /// </summary>
    public GameSessionReport? Feed(DateTimeOffset now, bool fullscreen, ForegroundApp? app, GameSample sample)
    {
        if (fullscreen && app is not null && !NotGames.Contains(app.Name))
        {
            if (_game is not null && app.Pid != _pid)
            {
                // Ett annat program i helskärm: avsluta den gamla sessionen och börja om.
                var report = Finish();
                Begin(now, app);
                Add(now, sample);
                return report;
            }
            if (_game is null) Begin(now, app);
            _misses = 0;
            Add(now, sample);
            return null;
        }

        if (_game is null) return null;
        if (++_misses >= EndAfterMisses) return Finish();
        return null;
    }

    /// <summary>Avslutar en pågående session (t.ex. när övervakningen stängs av).</summary>
    public GameSessionReport? Flush() => _game is null ? null : Finish();

    private void Begin(DateTimeOffset now, ForegroundApp app)
    {
        _game = app.Name;
        _pid = app.Pid;
        _start = now;
        _lastSeen = now;
        _misses = 0;
        _seen = 0;
        _samples.Clear();
        Log.Information("Spelsession börjar: {Game}", app.Name);
    }

    private void Add(DateTimeOffset now, GameSample s)
    {
        _lastSeen = now;
        if (++_seen <= WarmupSamples) return;
        _samples.Add(s);
    }

    private GameSessionReport? Finish()
    {
        var game = _game!;
        var start = _start;
        var end = _lastSeen;
        var samples = _samples.ToList();
        _game = null;
        _samples.Clear();
        if (samples.Count < MinSamples)
        {
            Log.Information("Spelsession {Game} slut efter {Minutes:0.0} min – för kort för en bedömning ({Count} av {Min} mätningar)",
                game, (end - start).TotalMinutes, samples.Count, MinSamples);
            LastTooShort = new ShortSession(game, start, end);
            return null;
        }
        LastTooShort = null;
        return Evaluate(game, start, end, samples, _gpuTempLimit(), _hybridGraphics);
    }

    /// <summary>Bedömningen. Publik för att kunna testas direkt.</summary>
    public static GameSessionReport Evaluate(string game, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<GameSample> samples, double gpuTempLimit, bool hybridGraphics)
    {
        static double? Avg(IEnumerable<double?> v)
        {
            var list = v.Where(x => x.HasValue).Select(x => x!.Value).ToList();
            return list.Count == 0 ? null : list.Average();
        }

        static double? Max(IEnumerable<double?> v)
        {
            var list = v.Where(x => x.HasValue).Select(x => x!.Value).ToList();
            return list.Count == 0 ? null : list.Max();
        }

        // Grafikkortet räknas bara om det gick att läsa i större delen av sessionen.
        var gpuValues = samples.Where(s => s.GpuPercent.HasValue).Select(s => s.GpuPercent!.Value).ToList();
        double? gpu = gpuValues.Count >= samples.Count / 2 && gpuValues.Count > 0 ? gpuValues.Average() : null;
        var cpu = samples.Average(s => s.CpuPercent);
        var core = Avg(samples.Select(s => s.MaxCorePercent));
        var ram = samples.Max(s => s.MemoryPercent);
        var vram = Max(samples.Select(s => s.VramUsedMb is { } u && s.VramTotalMb is > 0 ? 100.0 * u / s.VramTotalMb : (double?)null));
        var gpuTemp = Max(samples.Select(s => s.GpuTempC));
        var cpuTemp = Max(samples.Select(s => s.CpuTempC));
        var throttleKnown = samples.Count(s => s.GpuThermalThrottling.HasValue);
        var throttleShare = throttleKnown == 0 ? 0 : (double)samples.Count(s => s.GpuThermalThrottling == true) / throttleKnown;

        var r = new GameSessionReport
        {
            Game = game,
            Start = start,
            End = end,
            GpuAvg = gpu,
            CpuAvg = cpu,
            MaxCoreAvg = core,
            RamMax = ram,
            VramMaxPercent = vram,
            GpuTempMax = gpuTemp,
            CpuTempMax = cpuTemp,
            ThermalThrottleShare = throttleShare,
        };

        var cpuBusy = (core ?? 0) >= 85 || cpu >= 85;
        var cpuCalm = (core ?? cpu) < 70 && cpu < 70;

        if (gpu is null)
        {
            r.Verdict = GameVerdict.Undetermined;
            r.Title = L.T("Kunde inte avgöras", "Could not be determined");
            r.Summary = L.T(
                "Grafikkortets belastning kunde inte läsas, så det går inte att säga om inställningarna kan höjas eller bör sänkas.",
                "The graphics card load could not be read, so it is not possible to say whether the settings can be raised or should be lowered.");
        }
        else if (hybridGraphics && gpu < 10)
        {
            r.Verdict = GameVerdict.Undetermined;
            r.Title = L.T("Spelet verkar använda den inbyggda grafiken", "The game seems to use the integrated graphics");
            r.Summary = L.T(
                "Det separata grafikkortet arbetade nästan inte alls. Spelet körs troligen på den svagare inbyggda grafiken.",
                "The dedicated graphics card barely worked. The game is probably running on the weaker integrated graphics.");
            r.Advice.Add(L.T(
                "Öppna Inställningar → System → Skärm → Grafik, välj spelet och sätt det till \"Hög prestanda\".",
                "Open Settings → System → Display → Graphics, select the game and set it to \"High performance\"."));
            r.Advice.Add(L.T(
                "Kontrollera att laddaren sitter i – vissa bärbara datorer stänger av grafikkortet på batteri.",
                "Make sure the charger is connected – some laptops turn off the graphics card on battery."));
        }
        else if (gpu >= 90)
        {
            r.Verdict = GameVerdict.GpuBound;
            r.Title = L.T("Grafikkortet jobbar för fullt", "The graphics card is working at full capacity");
            r.Summary = L.T(
                $"Grafikkortet låg i snitt på {gpu:0} %. Det är grafikinställningarna som avgör hur mycket bilder per sekund du får.",
                $"The graphics card averaged {gpu:0} %. The graphics settings decide how many frames per second you get.");
            r.Advice.Add(L.T(
                "Flyter spelet bra är allt i sin ordning – grafikkortet används fullt ut.",
                "If the game runs smoothly, everything is fine – the graphics card is being fully used."));
            r.Advice.Add(L.T(
                "Hackar det eller vill du ha fler bilder per sekund: sänk det som belastar grafikkortet mest – upplösning eller renderingsskala, skuggor, kantutjämning, volymetriska effekter och ray tracing.",
                "If it stutters or you want more frames per second: lower what loads the graphics card most – resolution or render scale, shadows, anti-aliasing, volumetric effects and ray tracing."));
            r.Advice.Add(L.T(
                "Har spelet DLSS, FSR eller XeSS: slå på det i läget Kvalitet eller Balanserad. Det ger ofta mycket högre bildfrekvens med nästan samma bild.",
                "If the game has DLSS, FSR or XeSS: turn it on in Quality or Balanced mode. It often gives a much higher frame rate with almost the same image."));
        }
        else if (gpu < 75 && cpuBusy)
        {
            r.Verdict = GameVerdict.CpuBound;
            r.Title = L.T("Processorn är flaskhalsen", "The processor is the bottleneck");
            r.Summary = L.T(
                $"Grafikkortet låg bara på {gpu:0} % medan processorn arbetade hårt. Grafikkortet väntar på processorn.",
                $"The graphics card was only at {gpu:0} % while the processor worked hard. The graphics card is waiting for the processor.");
            r.Advice.Add(L.T(
                "Du kan troligen höja grafikinställningar som upplösning, texturer och kantutjämning utan att tappa bilder per sekund.",
                "You can probably raise graphics settings such as resolution, textures and anti-aliasing without losing frames per second."));
            r.Advice.Add(L.T(
                "Vill du ha fler bilder per sekund: sänk det som belastar processorn – siktavstånd, antal spelare eller figurer, fysik och folkmassor.",
                "If you want more frames per second: lower what loads the processor – view distance, number of players or characters, physics and crowds."));
            r.Advice.Add(L.T(
                "Stäng program i bakgrunden (webbläsare, inspelning, chattprogram) medan du spelar.",
                "Close programs in the background (browsers, recording, chat apps) while you play."));
        }
        else if (gpu < 60 && cpuCalm)
        {
            r.Verdict = GameVerdict.Headroom;
            r.Title = L.T("Datorn har kapacitet över", "Your PC has capacity to spare");
            r.Summary = L.T(
                $"Grafikkortet låg i snitt på {gpu:0} % och processorn hade också marginal.",
                $"The graphics card averaged {gpu:0} % and the processor also had headroom.");
            r.Advice.Add(L.T(
                "Du kan troligen höja grafikinställningarna (t.ex. texturer, skuggor, kantutjämning eller upplösning) och få snyggare grafik utan att det hackar.",
                "You can probably raise the graphics settings (e.g. textures, shadows, anti-aliasing or resolution) and get nicer graphics without stutter."));
            r.Advice.Add(L.T(
                "Har du ett tak för bilder per sekund eller V-Sync påslaget är det normalt att datorn inte går för fullt – det är tyst, svalt och energisnålt.",
                "If you have a frame rate cap or V-Sync on, it is normal for the PC not to run at full load – it is quiet, cool and energy efficient."));
        }
        else
        {
            r.Verdict = GameVerdict.Balanced;
            r.Title = L.T("Bra balans", "Good balance");
            r.Summary = L.T(
                $"Grafikkortet låg i snitt på {gpu:0} % utan att processorn var en tydlig flaskhals.",
                $"The graphics card averaged {gpu:0} % without the processor being a clear bottleneck.");
            r.Advice.Add(L.T(
                "Inställningarna passar datorn bra. Höj eller sänk i små steg efter smak.",
                "The settings suit the PC well. Raise or lower them in small steps to taste."));
        }

        // Tilläggsråd som gäller oavsett flaskhals.
        if (vram >= 95)
        {
            r.Advice.Add(L.T(
                $"Grafikminnet var fullt ({vram:0} %). Det ger ofta hack – sänk texturkvaliteten ett steg.",
                $"The graphics memory was full ({vram:0} %). That often causes stutter – lower texture quality one step."));
        }
        if (ram >= 90)
        {
            r.Advice.Add(L.T(
                $"Arbetsminnet var nästan fullt ({ram:0} %). Stäng program i bakgrunden innan du spelar.",
                $"System memory was almost full ({ram:0} %). Close background programs before you play."));
        }
        if (throttleShare >= 0.2 || gpuTemp >= gpuTempLimit)
        {
            r.Advice.Add(L.T(
                "Grafikkortet blev så varmt att det fick sänka farten. Se till att luften kan flöda fritt och rengör fläktarna från damm.",
                "The graphics card got so hot that it had to slow down. Make sure air can flow freely and clean the fans of dust."));
        }

        return r;
    }
}
