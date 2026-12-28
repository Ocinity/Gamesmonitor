<img src="quellcode/icon.png" width="96" alt="Spielmonitor icon">

# Spielmonitor

**English** · [Deutsch](README.de.md)

**Designed for dual-monitor setups:** the game runs on your main monitor, the overlay on the second one.

Spielmonitor (German for "game monitor") is a small Windows program. It shows FPS and hardware usage, logs every session and helps you find out why a game stutters or crashes. Its white guard dims the screen when the picture suddenly turns white.

## Features

- **Live display:** FPS, 1% low, frame time, CPU, GPU, VRAM, drive and memory
- **Game detection:** finds running games by itself; wrongly detected programs can be excluded
- **Session report:** after every game, a summary with stutters, possible causes and tips, plus the raw data as CSV
- **Crash report:** after a crash, collects what Windows recorded and the last measurements
- **White guard:** adjustable strength and threshold, optionally outside of games too; toggle with `Ctrl+Alt+W`
- **Two languages:** English (default) and German, switchable at the top of the first settings tab

Spielmonitor does not hook into games and sends no data to the internet.

## Requirements

- **Two monitors**
- Windows 10 or 11, 64-bit (developed and tested on Windows 11 only)
- [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
- Administrator rights for measuring FPS
- An NVIDIA card for GPU temperature, clock, power and throttling; without one, these values are missing

The program also starts with a single monitor, but the overlay then sits in the top left corner of your main monitor and can cover the game. It is not meant to be used that way.

## Installation

1. Download the ZIP file from [Releases](https://github.com/Ocinity/Spielmonitor/releases/latest) and **extract all of it**.
2. Double-click `Install.cmd` and confirm the Windows prompt.
3. Spielmonitor starts and appears as a small arrow in the top left corner of the second monitor. Click it to open the overlay, and the gear icon to open the settings.

The program is not digitally signed, so Windows may show a warning before it starts.

The installer copies the program to `C:\Program Files\Spielmonitor`, makes it start when you sign in (with administrator rights, without further prompts) and creates a desktop shortcut.

**Uninstall:** double-click `Uninstall.cmd`. Your settings and reports are kept.

## Build it yourself

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). In the project folder:

```powershell
dotnet publish quellcode -c Release -o app
.\Install.cmd
```

Code comments and some folder names are in German (`quellcode` = source code).

## Where your data is stored

Settings, logs and crash reports are in `%USERPROFILE%\Spielmonitor` (`protokolle` = logs, `absturzberichte` = crash reports). They contain file paths and therefore often your Windows user name. Look through them before you publish them, for example in a bug report.

## Limits of the white guard

> **Not a medical safety device.** The white guard reacts only after a bright picture has been detected. A short flash remains visible. Do not rely on it if you have photosensitive epilepsy.

- It triggers only when most of the picture is white.
- In exclusive fullscreen, Windows normally allows at most 50% dimming. The registry value `GdiIcmGammaRange` = `256` (DWORD) under `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM` should lift this limit after a restart. More than 50% has not been tested yet.

Behavior with anti-cheat systems has not been tested.

## License

[MIT](LICENSE). The bundled libraries are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
