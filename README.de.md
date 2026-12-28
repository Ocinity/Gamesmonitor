<img src="quellcode/icon.png" width="96" alt="Spielmonitor-Icon">

# Spielmonitor

[English](README.md) · **Deutsch**

**Für die Nutzung mit zwei Monitoren konzipiert:** Auf dem Hauptmonitor läuft das Spiel, auf dem zweiten Monitor das Overlay.

Der Spielmonitor ist ein kleines Programm für Windows. Es zeigt FPS und Auslastung, protokolliert jede Sitzung und hilft herauszufinden, warum ein Spiel ruckelt oder abstürzt. Der eingebaute Weißschutz dunkelt den Bildschirm ab, wenn das Bild plötzlich weiß wird.

## Funktionen

- **Live-Anzeige:** FPS, 1 % Low, Bildzeit, CPU, GPU, VRAM, Laufwerk und Arbeitsspeicher
- **Spielerkennung:** erkennt laufende Spiele selbst; falsch erkannte Programme lassen sich ausschließen
- **Sitzungsbericht:** nach jedem Spiel eine Auswertung mit Rucklern, möglichen Ursachen und Tipps, dazu die Messwerte als CSV
- **Absturzbericht:** sammelt nach einem Absturz die Angaben von Windows und die letzten Messwerte
- **Weißschutz:** Stärke und Schwelle einstellbar, auf Wunsch auch außerhalb von Spielen; an/aus mit `Strg+Alt+W`
- **Zwei Sprachen:** Englisch (Standard) und Deutsch, umschaltbar in den Einstellungen ganz oben im ersten Reiter

Der Spielmonitor hängt sich nicht in Spiele ein und sendet keine Daten ins Internet.

## Voraussetzungen

- **Zwei Monitore**
- Windows 10 oder 11, 64 Bit (entwickelt und getestet nur unter Windows 11)
- [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
- Administratorrechte für die FPS-Messung
- NVIDIA-Karte für GPU-Temperatur, Takt, Leistung und Drosselung; ohne sie fehlen diese Werte

Mit nur einem Monitor startet das Programm zwar, das Overlay liegt dann aber oben links auf dem Hauptmonitor und kann das Spiel verdecken. Dafür ist es nicht gedacht.

## Installation

1. Unter [Releases](https://github.com/Ocinity/Spielmonitor/releases/latest) die ZIP-Datei laden und **vollständig entpacken**.
2. `Install.cmd` doppelklicken und die Windows-Abfrage bestätigen.
3. Der Spielmonitor startet und erscheint als kleiner Pfeil oben links auf dem zweiten Monitor. Ein Klick darauf öffnet das Overlay, das Zahnrad die Einstellungen.

Die Oberfläche startet auf Englisch. Auf Deutsch stellst du sie im ersten Reiter der Einstellungen um.

Das Programm ist nicht digital signiert. Windows kann deshalb vor dem Start warnen.

Der Installer kopiert das Programm nach `C:\Program Files\Spielmonitor`, richtet den Start bei der Anmeldung ein (mit Administratorrechten, ohne weitere Abfrage) und legt eine Desktop-Verknüpfung an.

**Entfernen:** `Uninstall.cmd` doppelklicken. Einstellungen und Berichte bleiben erhalten.

## Selbst bauen

Dafür brauchst du das [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Im Projektordner:

```powershell
dotnet publish quellcode -c Release -o app
.\Install.cmd
```

## Wo die Daten liegen

Einstellungen, Protokolle und Absturzberichte liegen unter `%USERPROFILE%\Spielmonitor`. Sie enthalten Dateipfade und damit oft den Windows-Benutzernamen. Sieh sie durch, bevor du sie veröffentlichst, etwa in einem Fehlerbericht.

## Grenzen des Weißschutzes

> **Kein medizinischer Schutz.** Der Weißschutz reagiert erst, nachdem ein helles Bild erkannt wurde. Ein kurzer Blitz bleibt sichtbar. Bei lichtempfindlicher Epilepsie darfst du dich nicht darauf verlassen.

- Er greift nur, wenn der größte Teil des Bildes weiß ist.
- Im exklusiven Vollbild erlaubt Windows normalerweise höchstens 50 % Abdunklung. Der Registry-Wert `GdiIcmGammaRange` = `256` (DWORD) unter `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM` soll diese Sperre nach einem Neustart aufheben. Mehr als 50 % sind noch nicht getestet.

Das Verhalten mit Anti-Cheat-Systemen ist nicht getestet.

## Lizenz

[MIT](LICENSE). Die mitgelieferten Bibliotheken stehen in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
