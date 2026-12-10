using NightSight.Updater;
using Xunit;

namespace NightSight.Updater.Tests;

public class VersionTests
{
    [Theory]
    [InlineData("1.2.3", "1.2.4")]
    [InlineData("1.2.9", "1.10.0")]
    [InlineData("1.0.0-beta", "1.0.0")]
    [InlineData("v0.9.0", "1.0.0")]
    [InlineData("2.0.0-alpha", "2.0.0-beta")]
    public void Older_is_less_than_newer(string older, string newer) =>
        Assert.True(AppVersion.Parse(older) < AppVersion.Parse(newer));

    [Theory]
    [InlineData("")]
    [InlineData("1.x.3")]
    [InlineData("-1.0.0")]
    [InlineData(null)]
    public void Garbage_is_rejected(string? text) => Assert.False(AppVersion.TryParse(text, out _));

    [Fact]
    public void Equal_versions_are_equal() => Assert.Equal(AppVersion.Parse("1.2.3"), AppVersion.Parse("v1.2.3"));
}

public class SignatureTests
{
    private readonly (byte[] Priv, byte[] Pub) _keys = UpdateSignature.GenerateKeyPair();
    private static string Payload(string version = "1.2.3") => UpdateSignature.Payload("NightSight", version, "NightSight-1.2.3-full.nupkg", new string('a', 64));

    [Fact]
    public void Valid_signature_verifies() =>
        Assert.Equal(SignatureStatus.Valid, UpdateSignature.Verify(_keys.Pub, Payload(), UpdateSignature.Sign(_keys.Priv, Payload())));

    [Fact]
    public void Signature_for_another_version_is_invalid() =>
        Assert.Equal(SignatureStatus.Invalid, UpdateSignature.Verify(_keys.Pub, Payload("9.9.9"), UpdateSignature.Sign(_keys.Priv, Payload())));

    [Fact]
    public void Signature_from_another_key_is_invalid()
    {
        var other = UpdateSignature.GenerateKeyPair();
        Assert.Equal(SignatureStatus.Invalid, UpdateSignature.Verify(_keys.Pub, Payload(), UpdateSignature.Sign(other.PrivateSeed, Payload())));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_signature_is_missing(string? sig) =>
        Assert.Equal(SignatureStatus.Missing, UpdateSignature.Verify(_keys.Pub, Payload(), sig));

    [Theory]
    [InlineData("not base64!!")]
    [InlineData("AAAA")]
    public void Malformed_signature_is_invalid(string sig) =>
        Assert.Equal(SignatureStatus.Invalid, UpdateSignature.Verify(_keys.Pub, Payload(), sig));

    [Fact]
    public void Tampered_file_fails()
    {
        var path = Path.Combine(Path.GetTempPath(), "NightSight-1.2.3-full.nupkg");
        File.WriteAllText(path, "original");
        try
        {
            var sig = UpdateSignature.Sign(_keys.Priv, UpdateSignature.Payload("NightSight", "1.2.3", Path.GetFileName(path), UpdateSignature.Sha256Hex(path)));
            Assert.Equal(SignatureStatus.Valid, UpdateSignature.VerifyFile(_keys.Pub, path, "NightSight", "1.2.3", sig));
            File.AppendAllText(path, "x");
            Assert.Equal(SignatureStatus.Invalid, UpdateSignature.VerifyFile(_keys.Pub, path, "NightSight", "1.2.3", sig));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Embedded_public_key_is_32_bytes() =>
        Assert.Equal(32, Convert.FromBase64String(UpdaterConstants.PublicKeyBase64).Length);
}

public class RollbackTests
{
    [Fact]
    public void Watchdog_args_parse()
    {
        var a = RollbackGuard.ParseArgs(["--from", "1.0.0", "--to", "1.1.0", "--parent", "42", "--content-dir", @"C:\x"]);
        Assert.NotNull(a);
        Assert.Equal(42, a!.ParentPid);
    }

    [Theory]
    [InlineData("--from", "1.0.0", "--to", "bad", "--parent", "42", "--content-dir", "C:\\x")]
    [InlineData("--from", "1.0.0", "--to", "1.1.0", "--parent", "x", "--content-dir", "C:\\x")]
    [InlineData("--from", "1.0.0")]
    public void Bad_watchdog_args_are_rejected(params string[] args) => Assert.Null(RollbackGuard.ParseArgs(args));

    [Fact]
    public void Watchdog_with_bad_args_exits_without_touching_anything() => Assert.Equal(2, RollbackGuard.RunWatchdog(["nonsense"]));
}
