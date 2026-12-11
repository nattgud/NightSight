# NightSight

**NightSight går igenom din speldator som en IT-tekniker skulle göra – och förklarar på vanlig svenska vad som är fel och exakt hur du fixar det.**

Programmet är gjort för dig som spelar men inte vill gräva i inställningar och loggar. Det hittar det som gör datorn långsam, ostabil eller osäker, fixar det som går att fixa utan risk, och ger tydliga råd om resten – med knappar som öppnar rätt ställe direkt.

[English below](#english)

---

## Vad NightSight gör

### Analys
Ett klick går igenom drygt 40 saker och sorterar dem i *Problem*, *Kan förbättras* och *OK*:

- **Prestanda** – energischema, spelläge, skärmens uppdateringsfrekvens, VRR/G-Sync/FreeSync, om skärmen sitter i rätt uttag, Resizable BAR, PCIe-länk, minnets hastighet och kanaler, program som startar med Windows.
- **Stabilitet** – blåskärmar, krascher i grafikdrivrutinen, hårdvarufel (WHEA) och diskfel från Windows loggar, översatt till vad de faktiskt betyder.
- **Drivrutiner** – grafikdrivrutinens och chipsetets ålder, väntande omstarter.
- **Lagring** – diskarnas hälsa, SSD-slitage, ledigt utrymme, spel som ligger på långsam hårddisk, filer som kan rensas.
- **Säkerhet** – Microsoft Defender, hot som hittats de senaste 30 dagarna, minnesintegritet.
- **Nätverk** – trådat eller trådlöst, Wi-Fi-signal, länkhastighet, ping och bufferbloat (fördröjning när linan är belastad).
- **Är datorn öppen utåt?** – kvarglömda fjärrstyrningsprogram, okänd DNS, dålig Wi-Fi-kryptering, misstänkta anslutningar och portar som öppnats i routern.

Varje råd säger exakt var du ska titta och har knappar som öppnar rätt verktyg, inställningssida eller program.

### Automatiska fixar – bara sådant som är riskfritt och kan ångras
| Fix | Vad som ändras | Ångra |
|---|---|---|
| Spelläge | Slår på Windows spelläge | Ett klick i Historik |
| Energischema | Väljer ett schema med bättre prestanda (på bärbara bara när laddaren sitter i) | Ett klick, och återställs automatiskt när laddaren dras ur |
| Uppdateringsfrekvens | Sätter skärmen till den högsta frekvens den själv anger | Ett klick |
| Tillfälliga filer | Flyttar gamla, olåsta temp-filer till karantän | Ett klick inom 7 dagar, sedan raderas de |
| Chromes AI-modell | Stänger av den lokala modellen (flera GB) med Googles egen inställning, om du inte vill behålla den | Ett klick |

Allt annat – BIOS, drivrutiner, överklockning, hårdvara – blir **råd**, aldrig ändringar. Om det inte är säkert att en ändring är riskfri gör NightSight den inte.

### Övervakning i bakgrunden
NightSight kan ligga i aktivitetsfältet och säga till när något händer:

- program som drar mycket processor eller minne utan att du använder dem, eller läcker minne
- grafikkortet jobbar fast datorn är i vila (t.ex. dold kryptobrytning)
- höga temperaturer
- program som skriver så mycket att en SSD slits i förtid
- nya blåskärmar, drivrutinskrascher och hårdvarufel
- **Microsoft Defender har hittat ett hot** – klicka på notisen för att öppna skyddshistoriken

Är en Nanoleaf PC Screen Mirror Lightstrip inkopplad blinkar den rött när processorn eller grafikkortet är för varmt eller en disk håller på att gå sönder.

Övervakningen är byggd för att vara snål: den läser bara några få mätvärden med jämna mellanrum och larmar bara när något pågått en stund.

### Spelsessioner
När du spelat en stund i helskärm får du en kort rapport: **kämpar datorn, eller finns det marginal?** Rapporten säger om grafikkortet eller processorn är flaskhalsen och om du kan höja eller bör sänka inställningarna i spelet.

### Klarar datorn spelet?
De mest spelade nya Windows-spelen – oavsett vilken butik de säljs i – visas på startsidan och i menyn **Spel**, jämförda med din dator. Du kan också söka efter andra spel. Omdömet är en uppskattning utifrån de officiella kraven på Steam och PCGamingWiki – går det inte att avgöra säkert står det så.

### Hårdvara
Modell och detaljer för dator, processor, moderkort och BIOS, varje minnesmodul, grafikkort, skärmar, diskar, nätverk, ljud och batteri. Fläktar, klockfrekvenser, effekt och överklockning visas live – men bara när sidan är öppen.

### Verktyg
Genvägar till ett 25-tal bra verktyg som redan finns i Windows, med en rad om vad varje verktyg är bra för. Har du tillverkarprogram installerade – t.ex. NVIDIA App, Armoury Crate, MSI Center eller Lenovo Vantage – visas de också, och dyker upp som knappar under de råd där de hör hemma. Program du inte har syns inte.

### Svenska eller engelska
Välj språk under Inställningar.

---

## Installera

1. Gå till [Releases](https://github.com/nattgud/NightSight/releases/latest).
2. Ladda ner `NightSight-win-Setup.exe` och kör den. Ingen administratörsbehörighet behövs för installationen.

**Vill du inte installera?** Ladda ner `NightSight-win-Portable.zip` i stället, packa upp den var du vill och kör `NightSight.exe`. Den portabla versionen uppdaterar sig själv på samma sätt. Inställningar och historik sparas ändå i `%APPDATA%\NightSight`.

> Första gången kan Windows SmartScreen varna för att programmet är okänt. Välj **Mer information → Kör ändå**.

**Krav:** Windows 10 eller 11, 64-bitars. Allt programmet behöver följer med.

### Uppdateringar
NightSight letar efter nya versioner på GitHub och frågar innan något installeras. Varje uppdatering är signerad, och en uppdatering vars signatur inte stämmer installeras aldrig. Om en ny version inte går att starta återställs den förra automatiskt.

---

## Integritet och säkerhet

- **Ingen telemetri.** NightSight skickar inga uppgifter om dig eller din dator någonstans.
- **Nätverk används bara till:** att leta efter uppdateringar på GitHub, att hämta spellistan, spelbilder och sökträffar från Wikipedia, Steam och PCGamingWiki (inget om datorn skickas), och till nätverkstesterna när du kör en analys (ping till Cloudflares 1.1.1.1, och en kort nedladdning och uppladdning mot Cloudflare för att mäta bufferbloat). Testerna skickar inga uppgifter om dig.
- **Administratörsbehörighet** behövs bara för ett fåtal fixar. De körs av ett separat litet hjälpprogram som bara kan utföra en fast lista med åtgärder, och Windows frågar varje gång.
- **Genvägar** kan bara öppna verktyg och program ur en fast lista – aldrig godtyckliga kommandon.
- **NightSight avslutar aldrig andra program.** Det enda som stoppas är processer NightSight själv har startat.

### Var data sparas
| Plats | Innehåll |
|---|---|
| `%APPDATA%\NightSight` | Inställningar, historik över ändringar, loggar |
| `%LOCALAPPDATA%\NightSightData` | Karantän för rensade filer, återställningskopia vid uppdatering |

Avinstallera via **Inställningar → Appar → Installerade appar → NightSight**. Den portabla versionen tar du bort genom att radera mappen.

---

## Bygga själv

Kräver .NET 8 SDK.

```powershell
dotnet build NightSight.slnx
dotnet test NightSight.slnx
dotnet run --project src/NightSight.App
```

| Projekt | Innehåll |
|---|---|
| `src/NightSight.Core` | Kontroller, fixar, övervakning, hårdvaruinventering |
| `src/NightSight.App` | Gränssnittet (WPF) |
| `src/NightSight.Elevated` | Hjälpprogrammet för åtgärder som kräver administratör |
| `src/NightSight.Updater` | Uppdateringar, signaturkontroll och återställning |
| `tools/` | Nyckelgenerering och signering för releaser |
| `tests/` | Enhetstester |

En release skapas genom att pusha en tagg (`v1.2.3`). GitHub Actions bygger, testar, paketerar, signerar och laddar upp. Den privata signeringsnyckeln finns bara som hemlighet i GitHub – aldrig i repot.

---

<a id="english"></a>
## English

**NightSight checks your gaming PC the way an IT technician would, and explains in plain language what is wrong and exactly how to fix it.**

- **Analysis** of close to 40 things: performance settings, stability (crashes, driver resets, hardware and disk errors), drivers, storage, security (Microsoft Defender) and network. Every piece of advice says exactly where to look and has buttons that open the right tool or program.
- **Automatic fixes only when risk-free and undoable:** Game Mode, power plan, display refresh rate and temporary files (moved to quarantine for 7 days). Everything else is advice, never a change.
- **Background monitoring** in the system tray: runaway programs, memory leaks, GPU busy while idle, high temperatures, crashes, and Microsoft Defender detections.
- **Game sessions:** after playing, a short report on whether your PC is struggling or has headroom – and whether to raise or lower in-game settings.
- **Hardware page** with models and details for every component, plus live fans, clocks, power and overclock info.
- **Tools page** with shortcuts to useful built-in Windows tools and to installed maker apps (NVIDIA App, Armoury Crate, MSI Center, Lenovo Vantage and more).
- **Swedish or English.**

**Install:** download `NightSight-win-Setup.exe` from [Releases](https://github.com/nattgud/NightSight/releases/latest), or `NightSight-win-Portable.zip` if you prefer not to install (unzip anywhere and run `NightSight.exe`). Requires Windows 10 or 11, 64-bit. Updates are signed and verified, and roll back automatically if a new version fails to start.

**Privacy:** no telemetry. The network is only used to check GitHub for updates and for the network tests during an analysis (ping and a short load test against Cloudflare).
