using NightSight.Core;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace NightSight.Updater;

public enum SignatureStatus
{
    Valid,
    Invalid,
    Missing,
}

/// <summary>
/// Ed25519-signatur för uppdateringspaket. Signaturen gäller en text som innehåller paketets namn,
/// version, filnamn och SHA-256 – så en signatur kan inte flyttas till ett annat paket eller en annan version.
/// Den privata nyckeln finns bara i GitHub Secret UPDATE_SIGNING_KEY; appen har bara den publika.
/// </summary>
public static class UpdateSignature
{
    public const string Format = "nightsight-update-v1";

    public static string Payload(string packageId, string version, string fileName, string sha256Hex) =>
        $"{Format}\n{packageId}\n{version}\n{fileName}\n{sha256Hex.ToLowerInvariant()}";

    public static string Sha256Hex(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>Signerar (används av release-flödet via tools/SignPackage).</summary>
    public static string Sign(byte[] privateKeySeed, string payload)
    {
        if (privateKeySeed.Length != 32) throw new ArgumentException(L.T("Den privata nyckeln ska vara 32 byte.", "The private key must be 32 bytes."));
        var key = new Ed25519PrivateKeyParameters(privateKeySeed, 0);
        var signer = new Ed25519Signer();
        signer.Init(true, key);
        var data = Encoding.UTF8.GetBytes(payload);
        signer.BlockUpdate(data, 0, data.Length);
        return Convert.ToBase64String(signer.GenerateSignature());
    }

    public static byte[] PublicKeyFromPrivate(byte[] privateKeySeed) =>
        new Ed25519PrivateKeyParameters(privateKeySeed, 0).GeneratePublicKey().GetEncoded();

    public static (byte[] PrivateSeed, byte[] PublicKey) GenerateKeyPair()
    {
        var seed = RandomNumberGenerator.GetBytes(32);
        return (seed, PublicKeyFromPrivate(seed));
    }

    /// <summary>Kontrollerar signaturtexten (base64) mot den publika nyckeln.</summary>
    public static SignatureStatus Verify(byte[] publicKey, string payload, string? signatureText)
    {
        if (string.IsNullOrWhiteSpace(signatureText)) return SignatureStatus.Missing;
        byte[] sig;
        try
        {
            sig = Convert.FromBase64String(signatureText.Trim());
        }
        catch (FormatException)
        {
            return SignatureStatus.Invalid;
        }
        if (sig.Length != 64 || publicKey.Length != 32) return SignatureStatus.Invalid;
        try
        {
            var key = new Ed25519PublicKeyParameters(publicKey, 0);
            var verifier = new Ed25519Signer();
            verifier.Init(false, key);
            var data = Encoding.UTF8.GetBytes(payload);
            verifier.BlockUpdate(data, 0, data.Length);
            return verifier.VerifySignature(sig) ? SignatureStatus.Valid : SignatureStatus.Invalid;
        }
        catch (Exception)
        {
            return SignatureStatus.Invalid;
        }
    }

    /// <summary>Beräknar filens hash och kontrollerar signaturen för just den filen.</summary>
    public static SignatureStatus VerifyFile(byte[] publicKey, string path, string packageId, string version, string? signatureText)
    {
        if (!File.Exists(path)) return SignatureStatus.Invalid;
        var payload = Payload(packageId, version, Path.GetFileName(path), Sha256Hex(path));
        return Verify(publicKey, payload, signatureText);
    }
}
