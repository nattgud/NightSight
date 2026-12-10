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

    public static bool IsEnglish { get; private set; }

    public static string Current => IsEnglish ? English : Swedish;

    public static CultureInfo Culture => CultureInfo.GetCultureInfo(IsEnglish ? "en-GB" : "sv-SE");

    /// <summary>Sätter språket. Null eller okänt värde: svenska om Windows är på svenska, annars engelska.</summary>
    public static void Set(string? language)
    {
        IsEnglish = language switch
        {
            Swedish => false,
            English => true,
            _ => !CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("sv", StringComparison.OrdinalIgnoreCase),
        };
    }

    public static string T(string sv, string en) => IsEnglish ? en : sv;
}
