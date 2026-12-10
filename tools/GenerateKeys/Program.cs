using NightSight.Updater;

// Skapar ett nyckelpar för signering av uppdateringar.
//   Den privata nyckeln läggs i GitHub Secret UPDATE_SIGNING_KEY (aldrig i repot).
//   Den publika nyckeln klistras in i src/NightSight.Updater/UpdaterConstants.cs.
//
// Användning: dotnet run --project tools/GenerateKeys -- [mapp-för-privat-nyckel]

var dir = args.Length > 0
    ? args[0]
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "NightSight-signing-key");
Directory.CreateDirectory(dir);
var privatePath = Path.Combine(dir, "update-signing-key.txt");
if (File.Exists(privatePath))
{
    Console.Error.WriteLine($"Det finns redan en nyckel i {privatePath}. Ta bort den själv om du verkligen vill skapa en ny.");
    Console.Error.WriteLine("OBS: Med en ny nyckel kan redan installerade versioner inte längre uppdatera sig.");
    return 1;
}

var (seed, pub) = UpdateSignature.GenerateKeyPair();
File.WriteAllText(privatePath, Convert.ToBase64String(seed));
File.WriteAllText(Path.Combine(dir, "update-public-key.txt"), Convert.ToBase64String(pub));

Console.WriteLine($"Privat nyckel sparad i: {privatePath}");
Console.WriteLine("  1. Lägg in innehållet som GitHub Secret med namnet UPDATE_SIGNING_KEY:");
Console.WriteLine($"     gh secret set UPDATE_SIGNING_KEY < \"{privatePath}\"");
Console.WriteLine("  2. Spara en säkerhetskopia av filen på ett säkert ställe (t.ex. lösenordshanterare).");
Console.WriteLine("  3. Lägg ALDRIG filen i repot.");
Console.WriteLine();
Console.WriteLine("Publik nyckel (klistra in i UpdaterConstants.PublicKeyBase64):");
Console.WriteLine(Convert.ToBase64String(pub));
return 0;
