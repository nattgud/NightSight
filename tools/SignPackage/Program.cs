using NightSight.Updater;

// Signerar fulla uppdateringspaket i release-flödet.
// Den privata nyckeln läses från miljövariabeln UPDATE_SIGNING_KEY (GitHub Secret).
//
// Användning: SignPackage <releases-mapp> <paket-id> <version>
// Skapar <fil>.sig bredvid varje *-full.nupkg och kontrollerar signaturen mot UpdaterConstants.

if (args.Length != 3)
{
    Console.Error.WriteLine("Användning: SignPackage <releases-mapp> <paket-id> <version>");
    return 2;
}
var (dir, packageId, version) = (args[0], args[1], args[2]);
var keyText = Environment.GetEnvironmentVariable("UPDATE_SIGNING_KEY");
if (string.IsNullOrWhiteSpace(keyText))
{
    Console.Error.WriteLine("UPDATE_SIGNING_KEY saknas.");
    return 3;
}

byte[] seed;
try
{
    seed = Convert.FromBase64String(keyText.Trim());
}
catch (FormatException)
{
    Console.Error.WriteLine("UPDATE_SIGNING_KEY är inte giltig base64.");
    return 3;
}

var embedded = Convert.FromBase64String(UpdaterConstants.PublicKeyBase64);
if (!UpdateSignature.PublicKeyFromPrivate(seed).AsSpan().SequenceEqual(embedded))
{
    Console.Error.WriteLine("Den privata nyckeln hör inte ihop med den publika nyckeln i appen. Avbryter.");
    return 4;
}

var files = Directory.GetFiles(dir, $"{packageId}-{version}-*full.nupkg");
if (files.Length == 0)
{
    Console.Error.WriteLine($"Hittade inget fullt paket för version {version} i {dir}.");
    return 5;
}

foreach (var file in files)
{
    var payload = UpdateSignature.Payload(packageId, version, Path.GetFileName(file), UpdateSignature.Sha256Hex(file));
    var sig = UpdateSignature.Sign(seed, payload);
    if (UpdateSignature.Verify(embedded, payload, sig) != SignatureStatus.Valid)
    {
        Console.Error.WriteLine($"Signaturen för {file} kunde inte verifieras. Avbryter.");
        return 6;
    }
    File.WriteAllText(file + ".sig", sig);
    Console.WriteLine($"Signerad: {Path.GetFileName(file)}");
}
return 0;
