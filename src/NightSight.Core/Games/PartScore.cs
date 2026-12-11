using System.Globalization;
using System.Text.RegularExpressions;

namespace NightSight.Core.Games;

/// <summary>En processor eller ett grafikkort ur en text. Floor: modellen är nyare än tabellen och värdet är det minsta den bör klara. Vague: kravet nämner ingen modell, så värdet är högt räknat och kan bara ge ett ja.</summary>
public sealed record Part(string Brand, double Score, bool Floor = false, bool RayTracing = false, bool Vague = false);

/// <summary>
/// Ungefärlig spelprestanda utifrån modellnamnet. Värdena är egna, grova uppskattningar – därför krävs alltid en
/// marginal för ett ja eller nej. Släppta modeller ändras aldrig, och nyare generationer räknas som minst lika snabba
/// som den senaste kända i samma klass, så listan behöver inte fyllas på.
/// </summary>
public static partial class PartScore
{
    // RTX 3060 = 100.
    private static readonly Dictionary<string, double> Gpu = Parse("""
        RTX5090 480,RTX5080 320,RTX5070TI 280,RTX5070 215,RTX5060TI 165,RTX5060 145,RTX5050 110,
        RTX4090 370,RTX4080SUPER 285,RTX4080 280,RTX4070TISUPER 240,RTX4070TI 220,RTX4070SUPER 205,RTX4070 190,RTX4060TI 145,RTX4060 118,RTX4050 100,
        RTX3090TI 235,RTX3090 210,RTX3080TI 205,RTX3080 185,RTX3070TI 158,RTX3070 148,RTX3060TI 130,RTX3060 100,RTX3050TI 75,RTX3050 62,
        RTX2080TI 146,RTX2080SUPER 120,RTX2080 113,RTX2070SUPER 105,RTX2070 92,RTX2060SUPER 87,RTX2060 80,RTX2050 45,
        GTX1660TI 66,GTX1660SUPER 65,GTX1660 58,GTX1650TI 50,GTX1650SUPER 54,GTX1650 41,GTX1630 25,
        GTX1080TI 104,GTX1080 78,GTX1070TI 75,GTX1070 68,GTX1060 50,GTX1050TI 32,GTX1050 25,GT1030 13,
        GTX980TI 62,GTX980 54,GTX970 47,GTX960 30,GTX950 24,GTX780TI 49,GTX780 40,GTX770 31,GTX760 26,GTX750TI 19,GTX750 16,GT730 5,GT710 3,
        GTX690 45,GTX680 32,GTX670 29,GTX660TI 25,GTX660 23,GTX650TI 16,GTX650 11,GTX580 25,GTX570 22,GTX560TI 19,GTX560 17,GTX550TI 11,GTX480 21,GTX470 17,GTX460 13,
        RX9070XT 265,RX9070 235,RX9070GRE 195,RX9060XT 150,RX9060 130,
        RX7900XTX 285,RX7900XT 245,RX7900GRE 200,RX7800XT 190,RX7700XT 162,RX7600XT 118,RX7600 110,
        RX6950XT 200,RX6900XT 190,RX6800XT 180,RX6800 153,RX6750XT 138,RX6700XT 127,RX6700 115,RX6650XT 110,RX6600XT 99,RX6600 88,RX6500XT 48,RX6400 36,
        RX5700XT 95,RX5700 82,RX5600XT 76,RX5600 70,RX5500XT 52,RX5500 48,RX590 56,RX580 52,RX570 45,RX560 23,RX550 13,RX480 50,RX470 43,RX460 21,VEGA64 82,VEGA56 72,
        R9390X 50,R9390 47,R9380X 33,R9380 31,R9290X 47,R9290 43,R9285 30,R9280X 34,R9280 29,R9270X 24,R9270 22,R7370 22,R7360 15,R7265 20,R7260X 16,R7250 9,R7240 5,
        HD7970 31,HD7950 26,HD7870 24,HD7850 20,HD7790 15,HD7770 13,HD7750 10,HD6970 21,HD6950 19,HD6870 17,HD6850 14,HD5870 18,HD5850 15,HD4870 10,
        ARCB580 118,ARCB570 100,ARCA770 104,ARCA750 97,ARCA580 86,ARCA380 37,ARCA310 25,
        890M 26,880M 22,780M 22,760M 18,680M 18,660M 13
        """);

    // Core i5-12400 = 100. Nyckel: klass och generation.
    private static readonly Dictionary<string, double> Cpu = Parse("""
        I3-2 28,I3-3 31,I3-4 36,I3-6 40,I3-7 42,I3-8 50,I3-9 52,I3-10 60,I3-11 65,I3-12 85,I3-13 88,I3-14 90,
        I5-2 38,I5-3 40,I5-4 46,I5-5 48,I5-6 50,I5-7 53,I5-8 64,I5-9 66,I5-10 74,I5-11 82,I5-12 100,I5-13 108,I5-14 110,
        I7-2 46,I7-3 50,I7-4 58,I7-5 60,I7-6 64,I7-7 68,I7-8 80,I7-9 84,I7-10 92,I7-11 98,I7-12 118,I7-13 135,I7-14 137,
        I9-7 80,I9-9 88,I9-10 96,I9-11 99,I9-12 122,I9-13 138,I9-14 140,
        R3-1 42,R3-2 48,R3-3 64,R3-4 62,R3-5 80,R5-1 50,R5-2 57,R5-3 74,R5-4 72,R5-5 96,R5-7 120,R5-8 100,R5-9 130,
        R7-1 54,R7-2 60,R7-3 78,R7-4 75,R7-5 101,R7-7 126,R7-8 105,R7-9 138,R9-3 80,R9-5 103,R9-7 128,R9-9 138
        """);

    private static Dictionary<string, double> Parse(string s) =>
        s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(' '))
            .ToDictionary(x => x[0], x => double.Parse(x[1], CultureInfo.InvariantCulture));

    public static IReadOnlyList<Part> Gpus(string? text)
    {
        var found = new List<Part>();
        if (string.IsNullOrWhiteSpace(text)) return found;
        text = Clean(text);
        var laptop = text.Contains("Laptop", StringComparison.OrdinalIgnoreCase) || text.Contains("Max-Q", StringComparison.OrdinalIgnoreCase);
        var matches = GpuName().Matches(text);
        // I ett krav med flera kort gäller "Laptop" bara något av dem; då räknas inget ned.
        laptop &= matches.Count == 1;
        foreach (Match m in matches)
        {
            string G(string name) => m.Groups[name].Value.ToUpperInvariant();
            var (brand, key) =
                m.Groups["nv"].Success ? ("nvidia", G("nv") + G("nvn") + G("ti") + G("sup"))
                : m.Groups["vega"].Success ? ("amd", "VEGA" + G("vega"))
                : m.Groups["rx"].Success ? ("amd", "RX" + G("rx") + G("xt"))
                : m.Groups["r"].Success ? ("amd", G("r") + G("rn"))
                : m.Groups["hd"].Success ? ("amd", "HD" + G("hd"))
                : m.Groups["apu"].Success ? ("amd", G("apu"))
                : ("intel", "ARC" + G("arc"));
            var floor = false;
            if (!Gpu.TryGetValue(key, out var score))
            {
                // Ett RTX-kort nyare än tabellen: utgå från den senaste kända generationen i samma klass.
                if (!key.StartsWith("RTX", StringComparison.Ordinal) || key.Length < 7 || key[3] is < '6' or > '9' || !Gpu.TryGetValue("RTX5" + key[4..], out score)) continue;
                floor = true;
            }
            if (key == "RTX3050" && ThreeGigLess().IsMatch(text)) score = 52;
            if (laptop || m.Groups["mobile"].Success) score *= score >= 300 ? 0.47 : score >= 180 ? 0.65 : 0.8;
            var rt = key.StartsWith("RTX", StringComparison.Ordinal) || key.StartsWith("ARC", StringComparison.Ordinal) || key.EndsWith('M')
                     || (key.StartsWith("RX", StringComparison.Ordinal) && key.Length >= 6 && key[2] is >= '6' and <= '9');
            found.Add(new Part(brand, score, floor, rt));
        }
        if (found.Count == 0 && Integrated().IsMatch(text)) found.Add(new Part("intel", 5));
        return found;
    }

    public static IReadOnlyList<Part> Cpus(string? text)
    {
        var found = new List<Part>();
        if (string.IsNullOrWhiteSpace(text)) return found;
        text = Clean(text);
        foreach (Match m in IntelCpu().Matches(text))
        {
            var cls = m.Groups[1].Value;
            var digits = m.Groups[2].Value;
            var suffix = m.Groups[3].Value.ToUpperInvariant();
            // Generation 10–14 har fem siffror; bärbara som i7-1165G7 och i7-1260P har fyra.
            var generation = digits[0] == '1' ? int.Parse(digits[..2], CultureInfo.InvariantCulture) : digits[0] - '0';
            if (!Cpu.TryGetValue($"I{cls}-{generation}", out var s)) continue;
            if (suffix.StartsWith('K')) s *= generation >= 13 && cls == "5" ? 1.22 : 1.06;
            else if (suffix.Length > 0 && suffix[0] is 'U' or 'Y' or 'G' or 'P') s *= 0.65;
            else if (suffix.StartsWith('H')) s *= 0.88;
            found.Add(new Part("intel", s));
        }
        foreach (Match m in UltraCpu().Matches(text))
        {
            var series = m.Groups[2].Value[0] - '0';
            double s = m.Groups[1].Value switch { "9" => 133, "7" => 130, _ => 115 };
            if (series < 2 || (m.Groups[3].Value.ToUpperInvariant() is { Length: > 0 } x && x[0] is 'H' or 'U' or 'V')) s *= 0.7;
            found.Add(new Part("intel", s, series > 2));
        }
        foreach (Match m in RyzenCpu().Matches(text))
        {
            var number = m.Groups[2].Value;
            var suffix = m.Groups[3].Value.ToUpperInvariant();
            var mobile = suffix.Length > 0 && suffix[0] is 'H' or 'U' or 'C';
            var floor = number.Length > 4;
            var generation = floor ? 9 : number[0] - '0';
            // Bärbara Ryzen har ofta en äldre kärna än namnet antyder.
            if (mobile && generation == 3) generation = 2;
            else if (mobile && generation is 7 or 8 && number[2] is '2' or '3') generation = number[2] == '2' ? 3 : 5;
            if (!Cpu.TryGetValue($"R{m.Groups[1].Value}-{generation}", out var s)) continue;
            if (suffix.StartsWith("X3D", StringComparison.Ordinal)) s *= 1.22;
            else if (suffix.StartsWith('X')) s *= 1.02;
            else if (mobile) s *= suffix[0] == 'H' ? 0.85 : 0.65;
            else if (suffix.StartsWith('G') || number == "5500") s *= 0.86;
            found.Add(new Part("amd", s, floor));
        }
        if (AmdFx().IsMatch(text)) found.Add(new Part("amd", 32));
        if (text.Contains("Core 2", StringComparison.OrdinalIgnoreCase) || text.Contains("Core2", StringComparison.OrdinalIgnoreCase)) found.Add(new Part("intel", 18));
        if (text.Contains("Phenom", StringComparison.OrdinalIgnoreCase)) found.Add(new Part("amd", 20));
        return found;
    }

    /// <summary>Ett krav på grafikkort. Nämns ingen modell räknas det om från grafikminnet, högt räknat.</summary>
    public static IReadOnlyList<Part> GpuNeed(string? text)
    {
        var exact = Gpus(text);
        if (exact.Count > 0 || string.IsNullOrWhiteSpace(text)) return exact;
        if (Regex.IsMatch(text, @"RTX|ray.?trac", RegexOptions.IgnoreCase)) return [];
        var sizes = VideoMemory().Matches(text).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / (m.Groups[2].Value is "M" or "m" ? 1024 : 1)).ToList();
        if (sizes.Count > 0)
        {
            double? score = sizes.Max() switch { <= 1 => 25, <= 2 => 45, <= 3 => 55, <= 4 => 70, <= 6 => 105, <= 8 => 160, _ => null };
            return score is { } s ? [new Part("", s, Vague: true)] : [];
        }
        return Regex.IsMatch(text, @"DirectX\s*(9|10|11)\b|DX\s*(9|10|11)\b|OpenGL|Shader Model [2-5]", RegexOptions.IgnoreCase) ? [new Part("", 45, Vague: true)] : [];
    }

    /// <summary>Ett krav på processor. "Core i5" eller "fyra kärnor" utan modell räknas som en ganska ny sådan.</summary>
    public static IReadOnlyList<Part> CpuNeed(string? text)
    {
        var exact = Cpus(text);
        if (exact.Count > 0 || string.IsNullOrWhiteSpace(text)) return exact;
        text = Clean(text);
        var scores = new List<double>();
        foreach (Match m in Family().Matches(text)) scores.Add(m.Groups[1].Value switch { "3" => 60, "5" => 75, "7" => 90, _ => 100 });
        foreach (Match m in Cores().Matches(text)) scores.Add(m.Groups[1].Value.ToLowerInvariant() switch { "dual" or "2" or "two" => 45, "quad" or "4" or "four" => 66, "6" or "six" or "hexa" => 84, "8" or "eight" or "octa" => 101, _ => 200 });
        // Värdena ovan gäller vid 4 GHz. Anges en lägre hastighet är kravet lägre; det högsta talet i texten räknas.
        var clocks = Clock().Matches(text).Select(m => double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture)).Where(g => g is >= 1 and <= 6).ToList();
        if (scores.Count == 0 && clocks.Count > 0) scores.Add(66);
        var speed = clocks.Count > 0 ? Math.Clamp(clocks.Max() / 4, 0.6, 1.2) : 1;
        return scores.Count > 0 ? [new Part("", scores.Max() * speed, Vague: true)] : [];
    }

    private static string Clean(string s) => Dash().Replace(Trademark().Replace(s, ""), "-");

    [GeneratedRegex(@"(?<![\d.])(\d{1,4})\s*([GM])i?B", RegexOptions.IgnoreCase)]
    private static partial Regex VideoMemory();

    [GeneratedRegex(@"(?:\bi|Ryzen\s*R?)([3579])\b", RegexOptions.IgnoreCase)]
    private static partial Regex Family();

    [GeneratedRegex(@"\b(dual|quad|hexa|octa|two|four|six|eight|\d{1,2})[\s-]*cores?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Cores();

    [GeneratedRegex(@"(\d(?:[.,]\d+)?)\s*GHz", RegexOptions.IgnoreCase)]
    private static partial Regex Clock();

    [GeneratedRegex(@"\s*[\u2010-\u2015\u2212]\s*")]
    private static partial Regex Dash();

    [GeneratedRegex(@"[™®©]|\((?:TM|R)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Trademark();

    [GeneratedRegex(@"3050\s*6\s*GB", RegexOptions.IgnoreCase)]
    private static partial Regex ThreeGigLess();

    [GeneratedRegex(@"\b(?:(?<nv>RTX|GTX|GT)[\s-]*(?<nvn>\d{3,4})(?!\d)\s*(?<ti>Ti\b)?\s*(?<sup>Super)?(?<mobile>M\b)?|Vega\s*(?<vega>56|64)|(?:RX|Radeon)[\s-]*(?<rx>\d{3,4})(?!\d|M\b)\s*(?<xt>XTX|XT|GRE)?(?<mobile>[MS]\b)?|RX[\s-]*(?<rx>\d{4})(?<mobile>M)\b|(?<r>R[79])\s*(?<rn>\d{3}X?)\b|HD\s*(?<hd>\d{4})\b|(?:Radeon\s*)(?<apu>[678][689]0M)|Arc\s*(?<arc>[AB]\d{3}))", RegexOptions.IgnoreCase)]
    private static partial Regex GpuName();

    [GeneratedRegex(@"HD Graphics|\bUHD\b|Intel\s*HD\b|Iris|Integrated|Radeon\s*(?:Vega \d\b|Graphics)", RegexOptions.IgnoreCase)]
    private static partial Regex Integrated();

    [GeneratedRegex(@"\bi([3579])[\s-]*(\d{4,5})([A-Z]*)", RegexOptions.IgnoreCase)]
    private static partial Regex IntelCpu();

    [GeneratedRegex(@"Ultra\s*([579])\s*(\d{3})([A-Z]*)", RegexOptions.IgnoreCase)]
    private static partial Regex UltraCpu();

    [GeneratedRegex(@"Ryzen\s*R?([3579])[\s-]*(?:PRO\s*)?(\d{4,5})([A-Z0-9]*)", RegexOptions.IgnoreCase)]
    private static partial Regex RyzenCpu();

    [GeneratedRegex(@"\bFX[\s-]*\d{4}", RegexOptions.IgnoreCase)]
    private static partial Regex AmdFx();
}
