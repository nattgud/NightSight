using NightSight.Core;
using System.Globalization;

namespace NightSight.Updater;

/// <summary>Semantisk version (MAJOR.MINOR.PATCH[-förhandsversion][+byggdata]).</summary>
public sealed class AppVersion : IComparable<AppVersion>, IEquatable<AppVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }

    /// <summary>T.ex. "beta.2". Tom för en vanlig version.</summary>
    public string PreRelease { get; }

    public bool IsPreRelease => PreRelease.Length > 0;

    private AppVersion(int major, int minor, int patch, string pre)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = pre;
    }

    public static AppVersion Parse(string text) =>
        TryParse(text, out var v) ? v! : throw new FormatException(L.T($"Ogiltigt versionsnummer: {text}", $"Invalid version number: {text}"));

    /// <summary>Tolkar "1.2.3", "v1.2.3", "1.2" och "1.2.3-beta.1+abc".</summary>
    public static bool TryParse(string? text, out AppVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        var pre = "";
        var dash = s.IndexOf('-');
        if (dash >= 0)
        {
            pre = s[(dash + 1)..];
            s = s[..dash];
            if (pre.Length == 0) return false;
        }
        var parts = s.Split('.');
        if (parts.Length is < 2 or > 4) return false;
        var nums = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return false;
            if (i < 3) nums[i] = n;
            else if (n != 0) return false; // fyrdelade versioner tillåts bara med 0 på slutet (1.2.3.0)
        }
        version = new AppVersion(nums[0], nums[1], nums[2], pre);
        return true;
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        // En vanlig version är nyare än en förhandsversion av samma nummer.
        if (!IsPreRelease && !other.IsPreRelease) return 0;
        if (!IsPreRelease) return 1;
        if (!other.IsPreRelease) return -1;
        return ComparePreRelease(PreRelease, other.PreRelease);
    }

    private static int ComparePreRelease(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        for (var i = 0; i < Math.Min(pa.Length, pb.Length); i++)
        {
            var an = int.TryParse(pa[i], NumberStyles.None, CultureInfo.InvariantCulture, out var ai);
            var bn = int.TryParse(pb[i], NumberStyles.None, CultureInfo.InvariantCulture, out var bi);
            int c;
            if (an && bn) c = ai.CompareTo(bi);
            else if (an) c = -1;
            else if (bn) c = 1;
            else c = string.CompareOrdinal(pa[i], pb[i]);
            if (c != 0) return c;
        }
        return pa.Length.CompareTo(pb.Length);
    }

    public bool IsNewerThan(AppVersion other) => CompareTo(other) > 0;

    public bool Equals(AppVersion? other) => other is not null && CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is AppVersion v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, PreRelease);
    public override string ToString() => IsPreRelease ? $"{Major}.{Minor}.{Patch}-{PreRelease}" : $"{Major}.{Minor}.{Patch}";

    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;
}
