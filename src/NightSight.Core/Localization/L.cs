using System.Globalization;

namespace NightSight.Core;

/// <summary>
/// Programmets språk (svenska eller engelska). Texterna står bredvid varandra i koden,
/// <c>L.T("svenska", "English")</c>, så att de aldrig kan glida isär.
/// </summary>
public static class L
{
    public const string Swedish = "sv";
    public const string English = "en";

    private static bool _isEnglish;

    /// <summary>Tillfälligt språk för den här tråden, se <see cref="In{TResult}"/>.</summary>
    [ThreadStatic] private static bool? _override;

    public static bool IsEnglish => _override ?? _isEnglish;

    public static string Current => IsEnglish ? English : Swedish;

    public static CultureInfo Culture => CultureInfo.GetCultureInfo(IsEnglish ? "en-GB" : "sv-SE");

    /// <summary>Sätter språket. Null eller okänt värde: svenska om Windows är på svenska, annars engelska.</summary>
    public static void Set(string? language)
    {
        _isEnglish = language switch
        {
            Swedish => false,
            English => true,
            _ => !CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("sv", StringComparison.OrdinalIgnoreCase),
        };
    }

    public static string T(string sv, string en) => IsEnglish ? en : sv;

    /// <summary>
    /// Bygger en text på ett visst språk, oavsett vilket som är valt. Används för texter som sparas på disk,
    /// så att de följer med när användaren byter språk. <paramref name="build"/> får inte vara asynkron.
    /// </summary>
    public static TResult In<TResult>(string language, Func<TResult> build)
    {
        var (before, culture) = (_override, CultureInfo.CurrentCulture);
        _override = language == English;
        CultureInfo.CurrentCulture = Culture;
        try
        {
            return build();
        }
        finally
        {
            _override = before;
            CultureInfo.CurrentCulture = culture;
        }
    }

    /// <summary>Samma text på alla språk, för att sparas.</summary>
    public static Dictionary<string, TResult> InAll<TResult>(Func<TResult> build) =>
        new() { [Swedish] = In(Swedish, build), [English] = In(English, build) };
}
