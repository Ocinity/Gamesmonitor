<img src="quellcode/icon.png" width="96" alt="Spielmonitor-Icon">

# Spielmonitor

**Für die Nutzung mit zwei Monitoren konzipiert:** Auf dem Hauptmonitor läuft das Spiel, auf dem zweiten Monitor das Overlay.

Der Spielmonitor ist ein kleines Programm für Windows. Es zeigt FPS und Auslastung, protokolliert jede Sitzung und hilft herauszufinden, warum ein Spiel ruckelt oder abstürzt. Der eingebaute Weißschutz dunkelt den Bildschirm ab, wenn das Bild plötzlich weiß wird.

*English: a lightweight Windows game monitor designed for dual-monitor setups: the game runs on your main display, the overlay on the second one. It offers FPS and hardware stats, session and crash reports, and a guard that dims sudden white screens. The interface and reports are in English by default and can be switched to German in the settings. MIT licensed.*

## Funktionen

- **Live-Anzeige:** FPS, 1 % Low, Bildzeit, CPU, GPU, VRAM, Laufwerk und Arbeitsspeicher
- **Spielerkennung:** erkennt laufende Spiele selbst; falsch erkannte Programme lassen sich ausschließen
- **Sitzungsbericht:** nach jedem Spiel eine Auswertung mit Rucklern, möglichen Ursachen und Tipps, dazu die Messwerte als CSV
- **Absturzbericht:** sammelt nach einem Absturz die Angaben von Windows und die letzten Messwerte
- **Weißschutz:** Stärke und Schwelle einstellbar, auf Wunsch auch außerhalb von Spielen; an/aus mit `Strg+Alt+W`
- **Zwei Sprachen:** Englisch (Standard) und Deutsch, umschaltbar in den Einstellungen unter „Display“

Der Spielmonitor hängt sich nicht in Spiele ein und sendet keine Daten ins Internet.

## Voraussetzungen

- **Zwei Monitore**
- Windows 10 oder 11, 64 Bit (entwickelt und getestet nur unter Windows 11)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) zum Bauen
- Administratorrechte für die FPS-Messung
- NVIDIA-Karte für GPU-Temperatur, Takt, Leistung und Drosselung; ohne sie fehlen diese Werte

Mit nur einem Monitor startet das Programm zwar, das Overlay liegt dann aber oben links auf dem Hauptmonitor und kann das Spiel verdecken. Dafür ist es nicht gedacht.

## Installation

PowerShell **als Administrator** öffnen, in den Projektordner wechseln und ausführen:

```powershell
dotnet publish quellcode -c Release -o app
powershell -ExecutionPolicy Bypass -File .\Installieren.ps1
```

Das Skript richtet eine Aufgabe ein, die den Spielmonitor bei der Anmeldung mit Administratorrechten startet, und legt eine Desktop-Verknüpfung an. Damit startest du ihn auch zum ersten Mal.

**Sicherheit:** Weil das Programm mit Administratorrechten startet, sollte der Ordner `app` an einem Ort liegen, den nur Administratoren ändern können, zum Beispiel unter `C:\Program Files`.

Entfernen: `Deinstallieren.ps1` auf dieselbe Weise ausführen. Protokolle und Einstellungen bleiben dabei erhalten.

## Wo die Daten liegen

Einstellungen, Protokolle und Absturzberichte liegen unter `%USERPROFILE%\Spielmonitor`. Sie enthalten Dateipfade und damit oft den Windows-Benutzernamen. Sieh sie durch, bevor du sie veröffentlichst, etwa in einem Fehlerbericht.

## Grenzen des Weißschutzes

> **Kein medizinischer Schutz.** Der Weißschutz reagiert erst, nachdem ein helles Bild erkannt wurde. Ein kurzer Blitz bleibt sichtbar. Bei lichtempfindlicher Epilepsie darfst du dich nicht darauf verlassen.

- Er greift nur, wenn der größte Teil des Bildes weiß ist.
- Im exklusiven Vollbild erlaubt Windows normalerweise höchstens 50 % Abdunklung. Der Registry-Wert `GdiIcmGammaRange` = `256` (DWORD) unter `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM` soll diese Sperre nach einem Neustart aufheben. Mehr als 50 % sind noch nicht getestet.

Das Verhalten mit Anti-Cheat-Systemen ist nicht getestet.

## Lizenz

[MIT](LICENSE). Verwendet [TraceEvent](https://github.com/microsoft/perfview) und [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows), beide ebenfalls MIT.
