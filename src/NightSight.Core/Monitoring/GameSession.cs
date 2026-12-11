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

    /// <summary>Spelet är lätt för datorn (t.ex. äldre spel) och flyter.</summary>
    Light,

    /// <summary>Bildfrekvensen låg jämnt under skärmens Hz: ett tak i spelet eller drivrutinen, inte datorn.</summary>
    Capped,
}

/// <summary>En sessions texter på ett språk.</summary>
public sealed record GameSessionText(string Title, string Summary, List<string> Advice);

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

    /// <summary>Snitt bilder per sekund (null om FPS-mätningen inte var på).</summary>
    public double? FpsAvg { get; set; }

    /// <summary>1 % lägsta: snittet av de långsammaste 1 % bildrutorna, omräknat till bilder per sekund.</summary>
    public double? FpsLow1 { get; set; }

    /// <summary>Tydliga hack (bildrutor som tog minst 2,5 gånger så lång tid som vanligt och över 1/30 s).</summary>
    public int? Hitches { get; set; }

    public int? RefreshHz { get; set; }

    /// <summary>Taket bildfrekvensen låg jämnt på (null om inget tak hittades).</summary>
    public int? FpsCap { get; set; }

    /// <summary>Hur många kärnors arbete spelet själv gjorde (1,0 = en kärna för fullt).</summary>
    public double? GameCpuCores { get; set; }

    public double? GameRamMb { get; set; }
    public double? GameVramMb { get; set; }
    public double? GameGpuAvg { get; set; }

    /// <summary>De program utöver spelet som använde mest minne när minnet var som fullast, t.ex. "chrome 3,1 GB".</summary>
    public List<string> MemoryHogs { get; set; } = new();

    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<string> Advice { get; set; } = new();

    /// <summary>Bedömningen på alla språk (tomt i sessioner från äldre versioner).</summary>
    public Dictionary<string, GameSessionText> Texts { get; set; } = new();

    /// <summary>Bedömningen på det valda språket.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public GameSessionText Local => Texts.GetValueOrDefault(L.Current) ?? new(Title, Summary, Advice);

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
    bool? GpuThermalThrottling,
    double? GameCpuCores = null,
    long? GamePrivateBytes = null,
    double? GameGpuPercent = null,
    double? GameVramMb = null,
    FrameWindow? Frames = null);

/// <summary>Det som mäts en gång per session snarare än per mätning.</summary>
public sealed record GameContext(int? RefreshHz, IReadOnlyList<ProcessMemory>? MemoryHogs);

/// <summary>En spelsession som tog slut innan det fanns tillräckligt med mätningar.</summary>
public sealed record ShortSession(string Game, DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// Följer spelsessioner (ett program i helskärm) och avgör efteråt om datorn har kapacitet över
/// eller kämpar. Ren logik utan systemanrop, så den kan testas med påhittade värden.
/// </summary>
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
    private int? _refreshHz;
    private double _peakRam = -1;
    private IReadOnlyList<ProcessMemory>? _hogs;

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

    /// <summary>Processen som spelas just nu (0 om inget).</summary>
    public int CurrentPid => _game is null ? 0 : _pid;

    /// <summary>Skärmens uppdateringsfrekvens där spelet visas.</summary>
    public void NoteRefreshRate(int? hz)
    {
        if (hz is > 0) _refreshHz = hz;
    }

    /// <summary>Sparar vilka andra program som använde mest minne när minnet var som fullast.</summary>
    public void NoteMemory(double ramPercent, IReadOnlyList<ProcessMemory> topOthers)
    {
        if (ramPercent < _peakRam || topOthers.Count == 0) return;
        _peakRam = ramPercent;
        _hogs = topOthers;
    }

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
        _refreshHz = null;
        _peakRam = -1;
        _hogs = null;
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
        return Evaluate(game, start, end, samples, _gpuTempLimit(), _hybridGraphics, new GameContext(_refreshHz, _hogs));
    }


    /// <summary>Bedömningen, med texterna på alla språk. Publik för att kunna testas direkt.</summary>
    public static GameSessionReport Evaluate(string game, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<GameSample> samples, double gpuTempLimit, bool hybridGraphics, GameContext? context = null)
    {
        var all = L.InAll(() => EvaluateCore(game, start, end, samples, gpuTempLimit, hybridGraphics, context));
        var report = all[L.Current];
        report.Texts = all.ToDictionary(x => x.Key, x => new GameSessionText(x.Value.Title, x.Value.Summary, x.Value.Advice));
        return report;
    }

    private static GameSessionReport EvaluateCore(string game, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<GameSample> samples, double gpuTempLimit, bool hybridGraphics, GameContext? context)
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

        // ---- Mätvärden ----
        // Grafikkortet räknas bara om det gick att läsa i större delen av sessionen.
        var gpuValues = samples.Where(s => s.GpuPercent.HasValue).Select(s => s.GpuPercent!.Value).ToList();
        double? gpu = gpuValues.Count >= samples.Count / 2 && gpuValues.Count > 0 ? gpuValues.Average() : null;
        var gpuFullShare = gpuValues.Count == 0 ? 0 : gpuValues.Count(v => v >= 90) / (double)gpuValues.Count;
        var cpu = samples.Average(s => s.CpuPercent);
        var core = Avg(samples.Select(s => s.MaxCorePercent));
        var ram = samples.Max(s => s.MemoryPercent);
        var vram = Max(samples.Select(s => s.VramUsedMb is { } u && s.VramTotalMb is > 0 ? 100.0 * u / s.VramTotalMb : (double?)null));
        var gpuTemp = Max(samples.Select(s => s.GpuTempC));
        var cpuTemp = Max(samples.Select(s => s.CpuTempC));
        var throttleKnown = samples.Count(s => s.GpuThermalThrottling.HasValue);
        var throttleShare = throttleKnown == 0 ? 0 : (double)samples.Count(s => s.GpuThermalThrottling == true) / throttleKnown;
        var gameCores = Avg(samples.Select(s => s.GameCpuCores));
        var gameRam = Max(samples.Select(s => s.GamePrivateBytes is { } b ? b / (1024.0 * 1024) : (double?)null));
        var gameVram = Max(samples.Select(s => s.GameVramMb));
        var gameGpu = Avg(samples.Select(s => s.GameGpuPercent));

        // Bildrutor: räknas bara om mätaren svarade under större delen av sessionen.
        var windows = samples.Where(s => s.Frames is { Frames: > 0, Seconds: > 0 }).Select(s => s.Frames!.Value).ToList();
        var fpsKnown = windows.Count >= Math.Max(3, samples.Count / 2);
        double? fps = fpsKnown ? windows.Sum(w => w.Frames) / windows.Sum(w => w.Seconds) : null;
        double? low1 = fpsKnown ? Avg(windows.Select(w => w.Low1Fps)) : null;
        int? hitches = fpsKnown ? windows.Sum(w => w.Hitches) : null;
        var minutes = fpsKnown ? windows.Sum(w => w.Seconds) / 60 : 0;
        var hitchesPerMinute = fpsKnown && minutes > 0 ? hitches!.Value / minutes : 0;

        var refresh = context?.RefreshHz is > 0 ? context.RefreshHz : null;
        var target = refresh ?? 60;
        var smooth = fps is { } f && f >= target * 0.95;

        // FPS-tak: bildfrekvensen ligger jämnt på samma nivå under skärmens Hz, och grafikkortet är inte fullt.
        var cap = fpsKnown && !smooth && gpuFullShare < 0.5 && gpu is not >= 90 ? DetectCap(windows, refresh) : null;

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
            FpsAvg = fps,
            FpsLow1 = low1,
            Hitches = hitches,
            RefreshHz = refresh,
            FpsCap = cap,
            GameCpuCores = gameCores,
            GameRamMb = gameRam,
            GameVramMb = gameVram,
            GameGpuAvg = gameGpu,
        };

        var cpuBusy = (core ?? 0) >= 85 || cpu >= 85;
        var cpuCalm = (core ?? cpu) < 70 && cpu < 70;
        var light = gpu is < 60 && cpu < 50;
        // En kärna går för fullt men spelet gör inte mer än ungefär en kärnas arbete: spelet använder bara en kärna.
        var singleCore = (core ?? 0) >= 85 && (gameCores is { } gc ? gc <= 1.6 : cpu < 35);

        // Inledning med bildfrekvensen, om den mättes.
        var fpsSv = fps is { } a ? $"Du fick i snitt {a:0} bilder per sekund" + (refresh is { } h ? $" och skärmen visar {h} Hz" : "") + ". " : "";
        var fpsEn = fps is { } b2 ? $"You got {b2:0} frames per second on average" + (refresh is { } h2 ? $" and the display shows {h2} Hz" : "") + ". " : "";
        var loadSv = gpu is { } g1 ? $"Grafikkortet låg i snitt på {g1:0} % och processorn på {cpu:0} %." : $"Processorn låg i snitt på {cpu:0} %.";
        var loadEn = gpu is { } g2 ? $"The graphics card averaged {g2:0} % and the processor {cpu:0} %." : $"The processor averaged {cpu:0} %.";

        var singleCoreAdvice = L.T(
            "Spelet använder i stort sett bara en processorkärna, och den gick för fullt. Det är normalt för äldre spel och många e-sportspel – det är inget fel och går inte att ändra med inställningar.",
            "The game uses essentially one processor core, and it ran at full speed. That is normal for older games and many esports games – it is not a fault and cannot be changed with settings.");

        if (gpu is null && !fpsKnown)
        {
            r.Verdict = GameVerdict.Undetermined;
            r.Title = L.T("Kunde inte avgöras", "Could not be determined");
            r.Summary = L.T(
                "Grafikkortets belastning kunde inte läsas, så det går inte att säga om inställningarna kan höjas eller bör sänkas.",
                "The graphics card load could not be read, so it is not possible to say whether the settings can be raised or should be lowered.");
        }
        else if (hybridGraphics && gpu is < 10 && !smooth)
        {
            r.Verdict = GameVerdict.Undetermined;
            r.Title = L.T("Spelet verkar använda den inbyggda grafiken", "The game seems to use the integrated graphics");
            r.Summary = L.T(fpsSv, fpsEn) + L.T(
                "Det separata grafikkortet arbetade nästan inte alls. Spelet körs troligen på den svagare inbyggda grafiken.",
                "The dedicated graphics card barely worked. The game is probably running on the weaker integrated graphics.");
            r.Advice.Add(L.T(
                "Öppna Inställningar → System → Skärm → Grafik, välj spelet och sätt det till \"Hög prestanda\".",
                "Open Settings → System → Display → Graphics, select the game and set it to \"High performance\"."));
            r.Advice.Add(L.T(
                "Kontrollera att laddaren sitter i – vissa bärbara datorer stänger av grafikkortet på batteri.",
                "Make sure the charger is connected – some laptops turn off the graphics card on battery."));
        }
        else if (cap is { } capFps)
        {
            r.Verdict = GameVerdict.Capped;
            r.Title = L.T($"Spelet har ett tak på {capFps} bilder per sekund", $"The game is capped at {capFps} frames per second");
            r.Summary = L.T(fpsSv, fpsEn) + L.T(
                "Bildfrekvensen låg jämnt på samma nivå hela tiden, medan datorn hade kapacitet över. " + loadSv + " Det är ett tak i spelet eller drivrutinen som sätter gränsen, inte datorn.",
                "The frame rate stayed steady at the same level the whole time while the PC had capacity to spare. " + loadEn + " A cap in the game or driver sets the limit, not the PC.");
            if (refresh is { } hz && Math.Abs(capFps - hz / 2.0) <= 1)
            {
                r.Advice.Add(L.T(
                    $"Taket är hälften av skärmens {hz} Hz, vilket är typiskt för V-Sync på halv frekvens. Välj vanlig V-Sync (eller G-Sync/FreeSync) i spelet i stället.",
                    $"The cap is half the display's {hz} Hz, which is typical of half-rate V-Sync. Choose regular V-Sync (or G-Sync/FreeSync) in the game instead."));
            }
            if (string.Equals(game, "hl", StringComparison.OrdinalIgnoreCase))
            {
                r.Advice.Add(L.T(
                    $"I Counter-Strike 1.6 och andra Half-Life-spel är taket 100 som standard. Öppna konsolen (tangenten under Esc) och skriv fps_max {target}.",
                    $"In Counter-Strike 1.6 and other Half-Life games the cap is 100 by default. Open the console (the key below Esc) and type fps_max {target}."));
            }
            r.Advice.Add(L.T(
                $"Vill du ha fler bilder per sekund – upp till skärmens {target} Hz – höj eller ta bort taket i spelets inställningar (ofta \"Max FPS\" eller \"Bildfrekvensgräns\"). Kontrollera även att inget tak är satt i NVIDIA-appen eller AMD Software.",
                $"For more frames per second – up to the display's {target} Hz – raise or remove the cap in the game's settings (often \"Max FPS\" or \"Frame rate limit\"). Also check that no cap is set in the NVIDIA app or AMD Software."));
            if (singleCore)
            {
                r.Advice.Add(L.T(
                    "Att en processorkärna står nära 100 % är normalt här – spelet väntar aktivt på nästa bildruta. Det är ingen flaskhals.",
                    "One processor core being near 100 % is normal here – the game actively waits for the next frame. It is not a bottleneck."));
            }
            r.Advice.Add(L.T(
                "Är du nöjd med flytet behöver du inte ändra något – ett tak håller datorn tystare och svalare.",
                "If you are happy with the smoothness you don't need to change anything – a cap keeps the PC quieter and cooler."));
        }
        else if (light && (smooth || (!fpsKnown && singleCore)))
        {
            // T.ex. CS 1.6: en kärna för fullt, allt annat nästan vilar – och spelet går mycket snabbt.
            r.Verdict = GameVerdict.Light;
            r.Title = L.T("Spelet är lätt för datorn", "The game is light for your PC");
            r.Summary = L.T(fpsSv, fpsEn) + L.T(loadSv, loadEn) + " " + (fpsKnown
                ? L.T("Datorn klarar spelet med god marginal.", "The PC handles the game with plenty of margin.")
                : L.T("Om spelet flyter bra är allt i sin ordning.", "If the game runs smoothly, everything is fine."));
            if (singleCore) r.Advice.Add(singleCoreAdvice);
            if (fps is { } f1 && f1 >= target * 1.5)
            {
                r.Advice.Add(L.T(
                    $"Du får långt fler bilder per sekund än skärmen kan visa. Spelar du tävlingsinriktat ger det något lägre fördröjning och kan behållas. Annars kan du sätta ett tak på {target} bilder per sekund i spelet (eller slå på V-Sync/G-Sync) – då blir datorn tystare och svalare.",
                    $"You get far more frames per second than the display can show. If you play competitively it gives slightly lower latency and can be kept. Otherwise you can cap it at {target} frames per second in the game (or turn on V-Sync/G-Sync) – the PC then runs quieter and cooler."));
            }
            r.Advice.Add(L.T(
                "Har spelet grafikinställningar kan du höja dem utan att det märks på flytet.",
                "If the game has graphics settings, you can raise them without affecting smoothness."));
        }
        else if (gpu >= 90 || gpuFullShare >= 0.6)
        {
            r.Verdict = GameVerdict.GpuBound;
            if (smooth)
            {
                r.Title = L.T("Grafikkortet jobbar för fullt – och spelet flyter", "The graphics card works at full capacity – and the game runs smoothly");
                r.Summary = L.T(fpsSv, fpsEn) + L.T(loadSv, loadEn);
                r.Advice.Add(L.T(
                    "Allt är i sin ordning: grafikkortet används fullt ut och du får minst så många bilder som skärmen visar.",
                    "Everything is fine: the graphics card is fully used and you get at least as many frames as the display shows."));
                r.Advice.Add(L.T(
                    $"Vill du ha en tystare och svalare dator kan du sätta ett tak på {target} bilder per sekund i spelet.",
                    $"For a quieter and cooler PC you can cap the game at {target} frames per second."));
            }
            else
            {
                r.Title = fpsKnown
                    ? L.T("Grafikkortet räcker inte till med de här inställningarna", "The graphics card can't keep up with these settings")
                    : L.T("Grafikkortet jobbar för fullt", "The graphics card is working at full capacity");
                r.Summary = L.T(fpsSv, fpsEn) + L.T(loadSv, loadEn) + " " + L.T(
                    "Det är grafikinställningarna som avgör hur många bilder per sekund du får.",
                    "The graphics settings decide how many frames per second you get.");
                if (!fpsKnown)
                {
                    r.Advice.Add(L.T(
                        "Flyter spelet bra är allt i sin ordning – grafikkortet används fullt ut.",
                        "If the game runs smoothly, everything is fine – the graphics card is being fully used."));
                }
                r.Advice.Add(L.T(
                    "Vill du ha fler bilder per sekund: sänk det som belastar grafikkortet mest – upplösning eller renderingsskala, skuggor, kantutjämning, volymetriska effekter och ray tracing.",
                    "For more frames per second: lower what loads the graphics card most – resolution or render scale, shadows, anti-aliasing, volumetric effects and ray tracing."));
                r.Advice.Add(L.T(
                    "Har spelet DLSS, FSR eller XeSS: slå på det i läget Kvalitet eller Balanserad. Det ger ofta mycket högre bildfrekvens med nästan samma bild.",
                    "If the game has DLSS, FSR or XeSS: turn it on in Quality or Balanced mode. It often gives a much higher frame rate with almost the same image."));
            }
        }
        else if (gpu < 75 && cpuBusy)
        {
            if (smooth)
            {
                r.Verdict = GameVerdict.Balanced;
                r.Title = L.T("Processorn sätter gränsen – men det räcker", "The processor sets the limit – but it is enough");
                r.Summary = L.T(fpsSv, fpsEn) + L.T(loadSv, loadEn);
                r.Advice.Add(singleCore ? singleCoreAdvice : L.T(
                    "Inget behöver ändras: du får minst så många bilder som skärmen visar.",
                    "Nothing needs to change: you get at least as many frames as the display shows."));
                r.Advice.Add(L.T(
                    "Grafikkortet har kapacitet över, så du kan höja grafikinställningar som upplösning, texturer och kantutjämning utan att tappa bilder per sekund.",
                    "The graphics card has capacity to spare, so you can raise settings such as resolution, textures and anti-aliasing without losing frames per second."));
            }
            else
            {
                r.Verdict = GameVerdict.CpuBound;
                r.Title = L.T("Processorn är flaskhalsen", "The processor is the bottleneck");
                r.Summary = L.T(fpsSv, fpsEn) + L.T(
                    $"Grafikkortet låg bara på {gpu:0} % medan processorn arbetade hårt. Grafikkortet väntar på processorn.",
                    $"The graphics card was only at {gpu:0} % while the processor worked hard. The graphics card is waiting for the processor.");
                if (singleCore)
                {
                    r.Advice.Add(L.T(
                        "Spelet använder i stort sett bara en processorkärna, och den gick för fullt. Fler kärnor hjälper inte – det som avgör är hur snabb varje kärna är.",
                        "The game uses essentially one processor core, and it ran at full speed. More cores do not help – what matters is how fast each core is."));
                }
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
        }
        else if (gpu < 60 && cpuCalm)
        {
            r.Verdict = GameVerdict.Headroom;
            if (fpsKnown && !smooth)
            {
                r.Title = L.T("Datorn har kapacitet över – men bildfrekvensen är låg", "Your PC has capacity to spare – but the frame rate is low");
                r.Summary = L.T(fpsSv, fpsEn) + L.T(loadSv, loadEn) + " " + L.T(
                    "Varken processorn eller grafikkortet var fullt belastade, så något annat begränsar.",
                    "Neither the processor nor the graphics card was fully loaded, so something else is limiting.");
                r.Advice.Add(L.T(
                    "Kontrollera i spelet om det finns ett tak för bilder per sekund eller om V-Sync är på med en lägre uppdateringsfrekvens än skärmen klarar.",
                    "Check in the game whether there is a frame rate cap, or V-Sync on at a lower refresh rate than the display supports."));
                r.Advice.Add(L.T(
                    "Kontrollera att skärmen är inställd på sin högsta uppdateringsfrekvens (Inställningar → System → Skärm → Avancerad skärm).",
                    "Check that the display is set to its highest refresh rate (Settings → System → Display → Advanced display)."));
            }
            else
            {
                r.Title = L.T("Datorn har kapacitet över", "Your PC has capacity to spare");
                r.Summary = L.T(fpsSv, fpsEn) + L.T(loadSv, loadEn);
                r.Advice.Add(L.T(
                    "Du kan troligen höja grafikinställningarna (t.ex. texturer, skuggor, kantutjämning eller upplösning) och få snyggare grafik utan att det hackar.",
                    "You can probably raise the graphics settings (e.g. textures, shadows, anti-aliasing or resolution) and get nicer graphics without stutter."));
                r.Advice.Add(L.T(
                    "Har du ett tak för bilder per sekund eller V-Sync påslaget är det normalt att datorn inte går för fullt – det är tyst, svalt och energisnålt.",
                    "If you have a frame rate cap or V-Sync on, it is normal for the PC not to run at full load – it is quiet, cool and energy efficient."));
            }
        }
        else
        {
            r.Verdict = GameVerdict.Balanced;
            r.Title = L.T("Bra balans", "Good balance");
            r.Summary = L.T(fpsSv, fpsEn) + L.T(loadSv, loadEn) + " " + L.T(
                "Ingen del av datorn var en tydlig flaskhals.",
                "No part of the PC was a clear bottleneck.");
            r.Advice.Add(L.T(
                "Inställningarna passar datorn bra. Höj eller sänk i små steg efter smak.",
                "The settings suit the PC well. Raise or lower them in small steps to taste."));
        }

        // ---- Tilläggsråd som gäller oavsett flaskhals ----
        if (fpsKnown && (hitchesPerMinute >= 6 || (low1 is { } l1 && fps is { } f2 && l1 < f2 * 0.5 && l1 < target * 0.8)))
        {
            r.Advice.Add(L.T(
                $"Spelet hackade ibland ({hitches} tydliga hack, 1 % lägsta {low1:0} bilder per sekund). Vanliga orsaker: program i bakgrunden, fullt grafikminne, att spelet bygger upp sin shader-cache första gångerna, eller att spelet ligger på en mekanisk hårddisk.",
                $"The game stuttered at times ({hitches} clear hitches, 1 % low {low1:0} frames per second). Common causes: background programs, full graphics memory, the game building its shader cache the first few times, or the game being on a mechanical hard drive."));
        }
        if (vram >= 95)
        {
            r.Advice.Add(L.T(
                $"Grafikminnet var fullt ({vram:0} %). Det ger ofta hack – sänk texturkvaliteten ett steg.",
                $"The graphics memory was full ({vram:0} %). That often causes stutter – lower texture quality one step."));
        }

        var hogs = (context?.MemoryHogs ?? Array.Empty<ProcessMemory>()).Where(h => h.PrivateBytes >= 500L * 1024 * 1024).ToList();
        foreach (var hog in hogs) r.MemoryHogs.Add($"{hog.Name} {hog.PrivateBytes / (1024.0 * 1024 * 1024):0.0} GB");
        if (ram >= 85)
        {
            var gameSv = gameRam is { } gr ? $" Spelet självt använde {gr / 1024:0.0} GB." : "";
            var gameEn = gameRam is { } gr2 ? $" The game itself used {gr2 / 1024:0.0} GB." : "";
            if (hogs.Count > 0)
            {
                var list = string.Join(", ", r.MemoryHogs);
                r.Advice.Add(L.T(
                    $"Arbetsminnet var {ram:0} % fullt.{gameSv} Mest minne utöver spelet använde: {list}. Stäng det du inte behöver innan du spelar.",
                    $"System memory was {ram:0} % full.{gameEn} Apart from the game, most memory was used by: {list}. Close what you don't need before you play."));
            }
            else if (ram >= 90)
            {
                r.Advice.Add(L.T(
                    $"Arbetsminnet var nästan fullt ({ram:0} %).{gameSv} Stäng program i bakgrunden innan du spelar.",
                    $"System memory was almost full ({ram:0} %).{gameEn} Close background programs before you play."));
            }
        }
        if (throttleShare >= 0.2 || gpuTemp >= gpuTempLimit)
        {
            r.Advice.Add(L.T(
                "Grafikkortet blev så varmt att det fick sänka farten. Se till att luften kan flöda fritt och rengör fläktarna från damm.",
                "The graphics card got so hot that it had to slow down. Make sure air can flow freely and clean the fans of dust."));
        }

        return r;
    }

    /// <summary>Vanliga tak i spel och drivrutiner.</summary>
    private static readonly int[] CommonCaps = { 30, 60, 72, 75, 90, 100, 120, 144, 165, 180, 200, 240, 300 };

    /// <summary>
    /// Ett tak: minst en minut mätt, och minst 80 % av mätperioderna ligger inom 4 % från medianen.
    /// Taket namnges efter ett vanligt värde (eller skärmens Hz, halva Hz, eller Reflex-taket strax under Hz)
    /// om medianen ligger strax under det – uppmätt FPS hamnar gärna lite under taket. Annars avrundat.
    /// </summary>
    internal static int? DetectCap(IReadOnlyList<FrameWindow> windows, int? refreshHz)
    {
        if (windows.Count < 6) return null;
        var sorted = windows.Select(w => w.Fps).OrderBy(x => x).ToArray();
        var median = sorted[sorted.Length / 2];
        if (median < 20) return null;
        var steady = sorted.Count(x => Math.Abs(x - median) <= median * 0.04) / (double)sorted.Length;
        if (steady < 0.8) return null;

        var candidates = new List<int>(CommonCaps);
        if (refreshHz is { } hz)
        {
            candidates.Add(hz);
            candidates.Add(hz / 2);
            candidates.Add((int)Math.Round(hz - hz * hz / 3600.0)); // NVIDIA Reflex med G-Sync, t.ex. 138 på 144 Hz
        }
        var known = candidates.Where(c => median >= c * 0.97 && median <= c * 1.01).OrderBy(c => Math.Abs(c - median)).ToList();
        return known.Count > 0 ? known[0] : (int)Math.Round(median);
    }
}
