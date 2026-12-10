namespace NightSight.Updater;

/// <summary>
/// Fasta värden för uppdateringar. Ingen GitHub-token i appen. Repot är publikt och får aldrig innehålla hemligheter.
/// </summary>
public static class UpdaterConstants
{
    public const string RepoOwner = "nattgud";
    public const string RepoName = "NightSight";
    public const string RepoUrl = "https://github.com/" + RepoOwner + "/" + RepoName;

    /// <summary>Paket-id i Velopack (vpk pack -u).</summary>
    public const string PackageId = "NightSight";

    /// <summary>
    /// Publik Ed25519-nyckel. Den privata nyckeln finns endast i GitHub Secret UPDATE_SIGNING_KEY.
    /// Skapas med tools/GenerateKeys.
    /// </summary>
    public const string PublicKeyBase64 = "pahVW6N24dZocK5KPj8hD7OFwdk/8O5LghppoSqOxjs=";

    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
    public static readonly TimeSpan RemindLaterDelay = TimeSpan.FromHours(24);

    /// <summary>Hur länge en ny version får på sig att starta innan den rullas tillbaka.</summary>
    public static readonly TimeSpan StartupDeadline = TimeSpan.FromSeconds(60);

    /// <summary>Signaturen laddas upp som en egen fil bredvid paketet i GitHub-releasen.</summary>
    public static string SignatureUrl(string version, string fileName) =>
        $"{RepoUrl}/releases/download/v{version}/{Uri.EscapeDataString(fileName)}.sig";
}
