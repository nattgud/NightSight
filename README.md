# NightSight

**NightSight checks your gaming PC the way an IT technician would, and explains in plain language what is wrong and exactly how to fix it.**

## Download

| System | Install (recommended) | Without installing |
|---|---|---|
| **Windows 11** (64-bit) | [**⬇ Download installer**](https://github.com/nattgud/NightSight/releases/latest/download/NightSight-win-Setup.exe) | [Portable ZIP](https://github.com/nattgud/NightSight/releases/latest/download/NightSight-win-Portable.zip) |
| **Windows 10** (64-bit) | [**⬇ Download installer**](https://github.com/nattgud/NightSight/releases/latest/download/NightSight-win-Setup.exe) | [Portable ZIP](https://github.com/nattgud/NightSight/releases/latest/download/NightSight-win-Portable.zip) |
| macOS, Linux | Not available | Not available |

The links always give you the latest version. Windows 10 and 11 use the same file.

- **Installer:** run the downloaded file. No administrator rights and nothing else to install.
- **Portable:** unzip it anywhere and run `NightSight.exe`.

> Windows SmartScreen may warn the first time that the app is unrecognized. Choose **More info → Run anyway**.

NightSight is available in English and Swedish. Older versions are under [Releases](https://github.com/nattgud/NightSight/releases).

---

## What NightSight does

NightSight is made for people who play games but don't want to dig through settings and logs. It finds what makes the PC slow, unstable or insecure, fixes what can be fixed without risk, and gives clear advice on the rest, with buttons that open the right place directly.

### Analysis
One click checks around 40 things and sorts them into *Problem*, *Can be improved* and *OK*:

- **Performance** – power plan, Game Mode, display refresh rate, VRR/G-Sync/FreeSync, whether the display is plugged into the right port, Resizable BAR, PCIe link, memory speed and channels, programs that start with Windows.
- **Stability** – blue screens, graphics driver crashes, hardware errors (WHEA) and disk errors from the Windows logs, translated into what they actually mean.
- **Drivers** – age of the graphics driver and chipset, pending restarts.
- **Storage** – drive health, SSD wear, free space, games on a slow hard drive, files that can be cleaned up.
- **Security** – Microsoft Defender, threats found in the last 30 days, memory integrity.
- **Network** – wired or wireless, Wi-Fi signal, link speed, ping and bufferbloat (delay when the connection is under load).
- **Is the PC exposed?** – forgotten remote control programs, unknown DNS, weak Wi-Fi encryption, suspicious connections and ports opened in the router.

### Automatic fixes: only what is risk-free and can be undone
| Fix | What changes | Undo |
|---|---|---|
| Game Mode | Turns on Windows Game Mode | One click |
| Power plan | Selects a plan with better performance (on laptops only while plugged in) | One click, and restored automatically when the charger is unplugged |
| Refresh rate | Sets the display to the highest rate it reports | One click |
| Temporary files | Moves old, unlocked temp files to quarantine | One click within 7 days, then they are deleted |
| Chrome's AI model | Turns off the local model (several GB) using Google's own setting, if you don't want to keep it | One click |

Everything else (BIOS, drivers, overclocking, hardware) is **advice**, never a change. If it isn't certain that a change is risk-free, NightSight doesn't make it.

### Background monitoring
NightSight can sit in the system tray and tell you when something happens:

- programs using a lot of CPU or memory while you aren't using them, or leaking memory
- the graphics card working while the PC is idle (for example hidden crypto mining)
- high temperatures
- programs writing so much that an SSD wears out early
- new blue screens, driver crashes and hardware errors
- **Microsoft Defender has found a threat** – click the notification to open the protection history

If a Nanoleaf PC Screen Mirror Lightstrip is connected, it flashes red when the CPU or graphics card is too hot or a drive is failing.

Monitoring is built to be light: it reads only a few values at intervals and alerts only when something has been going on for a while.

### Game sessions
After you have played in full screen for a while you get a short report: **is the PC struggling, or is there headroom?** It says whether the graphics card or the CPU is the bottleneck, and whether you can raise or should lower the in-game settings.

### Can the PC run the game?
The most played new Windows games, whichever store sells them, are shown on the start page and under **Games**, compared with your PC. You can also search for other games. The verdict is an estimate based on the official requirements on Steam and PCGamingWiki. If it can't be determined, NightSight says so.

### Hardware
Model and details for the PC, CPU, motherboard and BIOS, each memory module, graphics card, displays, drives, network, audio and battery. Fans, clock speeds, power and overclocking are shown live, but only while the page is open.

### Tools
Shortcuts to about 25 useful tools already in Windows, with a line on what each is good for. Installed manufacturer apps such as NVIDIA App, Armoury Crate, MSI Center or Lenovo Vantage are shown too, and appear as buttons under the advice they belong to. Apps you don't have are not shown.

---

## Updates
NightSight looks for new versions on GitHub and asks before installing anything. The portable version updates itself the same way. Every update is signed, and an update whose signature doesn't match is never installed. If a new version fails to start, the previous one is restored automatically.

## Uninstall
Go to **Settings → Apps → Installed apps → NightSight**. To remove the portable version, delete its folder.

---

## Privacy and security

- **Anonymous user count.** At most once a day NightSight sends its version number, and whether it is the first time that month or ever, to a small counter run by the developer. It has no ID and nothing about you, your PC or your games, and the counter stores only totals, not IP addresses. Turn it off under Settings → Count me as a user.
- **The network is only used for:** the user count above, checking GitHub for updates, fetching the game list, game images and search results from Wikipedia, Steam and PCGamingWiki (nothing about the PC is sent), and the network tests when you run an analysis (ping to Cloudflare's 1.1.1.1, and a short download and upload against Cloudflare to measure bufferbloat).
- **Administrator rights** are only needed for a few fixes. They are run by a small separate helper that can only perform a fixed list of actions, and Windows asks every time.
- **Extended hardware reading** is off until you enable it. It installs the open-source driver [PawnIO](https://pawnio.eu) from its official GitHub release, and NightSight checks that the file is exactly the approved version. It only reads values and never controls fans, voltages or clock speeds. The same card removes it, but a driver that was already on the PC is left alone.
- **Shortcuts** can only open tools and programs from a fixed list, never arbitrary commands.
- **NightSight never closes other programs.** It only stops processes it has started itself.

| Location | Contents |
|---|---|
| `%APPDATA%\NightSight` | Settings, change history, logs (also for the portable version) |
| `%LOCALAPPDATA%\NightSightData` | Quarantine for cleaned files, recovery copy for updates |

---

## Build it yourself

Requires the .NET 8 SDK.

```powershell
dotnet build NightSight.slnx
dotnet test NightSight.slnx
dotnet run --project src/NightSight.App
```

| Project | Contents |
|---|---|
| `src/NightSight.Core` | Checks, fixes, monitoring, hardware inventory |
| `src/NightSight.App` | The user interface (WPF) |
| `src/NightSight.Elevated` | The helper for actions that need administrator rights |
| `src/NightSight.Sensors` | The optional sensor reader (processor temperature, voltages, motherboard fans) |
| `src/NightSight.Updater` | Updates, signature verification and rollback |
| `tools/` | Key generation and signing for releases |
| `tests/` | Unit tests |

A release is created by pushing a tag (`v1.2.3`). GitHub Actions builds, tests, packages, signs and uploads it. The private signing key exists only as a secret in GitHub, never in the repository.
