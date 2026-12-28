using System.Globalization;

namespace Spielmonitor;

/// <summary>Sprache der Oberfläche und der Berichte (Englisch ist Standard, Deutsch wählbar).</summary>
internal static class Loc
{
    static volatile bool _en = true;
    static readonly CultureInfo CultureDe = CultureInfo.GetCultureInfo("de-DE"), CultureEn = CultureInfo.GetCultureInfo("en-US");

    public static bool English => _en;
    public static CultureInfo Cul => CultureFor(_en);
    public static CultureInfo CultureFor(bool en) => en ? CultureEn : CultureDe;

    /// <summary>Text in der eingestellten Sprache.</summary>
    public static string T(string de, string en) => _en ? en : de;

    /// <summary>Prozentzeichen: „5 %“ bzw. „5%“.</summary>
    public static string PctSign => _en ? "%" : " %";

    public static string DateTimeText(DateTime t) => t.ToString(_en ? "yyyy-MM-dd HH:mm:ss" : "dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Sprache setzen. XAML-Texte (DynamicResource) wechseln dadurch sofort.</summary>
    public static void Set(string language)
    {
        _en = language != "de";
        CultureInfo.DefaultThreadCurrentCulture = Cul; // für {x:F1} in Texten
        var res = System.Windows.Application.Current?.Resources;
        if (res == null) return;
        foreach (var (key, de, en) in Ui) res[key] = _en ? en : de;
    }

    /// <summary>Intern bleiben Zustände und Kennungen deutsch; hier werden sie nur für die Anzeige übersetzt.</summary>
    static readonly (string De, string En)[] Words =
    {
        ("Begrenzt", "Capped"), ("gemischt", "Mixed"),
        ("Leistungslimit", "power limit"), ("Temperatur", "temperature"), ("Hardware", "hardware"), ("Netzteil", "power supply"),
        ("aus", "off"), ("bereit", "ready"), ("dunkelt ab", "dimming"), ("wartet auf Bildschirm", "waiting for display"),
    };

    static readonly (string De, string En)[] Prefixes =
    {
        ("Fehler: ", "Error: "), ("Bildschirm nicht lesbar: ", "Cannot read display: "),
    };

    public static string Word(string de) => Word(de, _en);

    public static string Word(string de, bool en)
    {
        if (!en || string.IsNullOrEmpty(de)) return de;
        foreach (var w in Words) if (w.De == de) return w.En;
        foreach (var p in Prefixes) if (de.StartsWith(p.De, StringComparison.Ordinal)) return p.En + de[p.De.Length..];
        return de;
    }

    /// <summary>Drosselungsgründe sind mit „+“ verkettet.</summary>
    public static string WordList(string de, bool en) => string.Join("+", (de ?? "").Split('+').Select(x => Word(x, en)));

    static readonly (string Key, string De, string En)[] Ui =
    {
        ("L01", "Spielmonitor – Einstellungen", "Spielmonitor – Settings"),
        ("L02", "Einstellungen", "Settings"),
        ("L03", "Schließen (Esc)", "Close (Esc)"),
        ("L04", "Anzeige", "Display"),
        ("L05", "Weißschutz", "White guard"),
        ("L06", "Ausnahmen", "Exclusions"),
        ("L07", "Ordner", "Folders"),
        ("L08", "Transparenz", "Transparency"),
        ("L09", "Größe", "Size"),
        ("L10", "WARNUNGEN", "WARNINGS"),
        ("L11", "Live-Warnungen im Overlay", "Live warnings in the overlay"),
        ("L12", "Färbt das Overlay gelb oder rot und nennt den Grund: VRAM oder Arbeitsspeicher fast voll, GPU drosselt oder wird heiß, Ruckler, FPS-Einbruch, Laufwerk am Limit, Spiel reagiert nicht. Auch zugeklappt zeigt der Punkt am Pfeil die Farbe. Jede Warnung landet mit Uhrzeit im Protokoll.", "Turns the overlay yellow or red and names the reason: VRAM or memory almost full, GPU throttling or getting hot, stutter, FPS drop, drive at its limit, game not responding. When collapsed, the dot next to the arrow shows the color. Every warning is logged with its time."),
        ("L13", "FPS-MESSUNG", "FPS MEASUREMENT"),
        ("L14", "WEISSSCHUTZ", "WHITE GUARD"),
        ("L15", "Bildschirm bei Weiß abdunkeln", "Dim the screen when it turns white"),
        ("L16", "Dunkelt den Monitor mit dem Spiel ab, sobald das Bild weiß wird, und gibt ihn frei, wenn es wieder dunkler wird.", "Dims the game's monitor as soon as the picture turns white and releases it when it gets darker again."),
        ("L17", "Auch außerhalb von Spielen", "Also outside of games"),
        ("L18", "Gilt dann für alle Programme auf dem Hauptmonitor, auch für Browser und Dokumente.", "Then applies to every program on the main monitor, including browsers and documents."),
        ("L19", "Schnell umschalten:", "Quick toggle:"),
        ("L20", "Strg + Alt + W", "Ctrl + Alt + W"),
        ("L21", "ABDUNKLUNG", "DIMMING"),
        ("L22", "In Spielen", "In games"),
        ("L23", "Spiel bleibt sichtbar", "game stays visible"),
        ("L24", "ganz schwarz", "fully black"),
        ("L25", "Außerhalb von Spielen", "Outside of games"),
        ("L26", "gut lesbar", "easy to read"),
        ("L27", "EMPFINDLICHKEIT", "SENSITIVITY"),
        ("L28", "Greift ab Helligkeit", "Triggers at brightness"),
        ("L29", "früher / öfter", "earlier / more often"),
        ("L30", "später / seltener", "later / less often"),
        ("L31", "GRENZEN", "LIMITS"),
        ("L32", "GERADE ERKANNT", "CURRENTLY DETECTED"),
        ("L33", "Dauerhaft ausschließen, das Protokoll dieser Fehlerkennung verwerfen und sofort weitersuchen", "Exclude permanently, discard the log of this false detection and continue searching right away"),
        ("L34", "Ist kein Spiel – ausschließen und weitersuchen", "Not a game – exclude and keep searching"),
        ("L35", "PROGRAMM AUSSCHLIESSEN", "EXCLUDE A PROGRAM"),
        ("L36", "z. B. launcher.exe", "e.g. launcher.exe"),
        ("L37", "Hinzufügen", "Add"),
        ("L38", "Datei wählen …", "Choose file …"),
        ("L39", "Keine weiteren Programme mit Fenster gefunden.", "No other programs with a window found."),
        ("L40", "Noch keine eigenen Ausnahmen. Wird ein Programm fälschlich als Spiel erkannt, schließe es oben oder unter „Zuletzt erkannt“ aus.", "No exclusions of your own yet. If a program is wrongly detected as a game, exclude it above or under “Recently detected”."),
        ("L41", "ZULETZT ALS SPIEL ERKANNT", "RECENTLY DETECTED AS A GAME"),
        ("L42", "Hier erscheinen die Programme, die der Monitor als Spiel erkannt hat.", "Programs that the monitor has detected as a game appear here."),
        ("L43", "Diese Programme erkennt der Monitor nie als Spiel (Browser, Launcher, Overlays, Werkzeuge):", "The monitor never treats these programs as games (browsers, launchers, overlays, tools):"),
        ("L44", "SPIEL", "GAME"),
        ("L45", "Spielordner öffnen", "Open game folder"),
        ("L46", "Monitor-Ordner", "Monitor folder"),
        ("L47", "Letzter Bericht", "Last report"),
        ("L48", "Protokolle", "Logs"),
        ("L49", "Absturzberichte", "Crash reports"),
        ("L50", "Beenden", "Quit"),
        ("L51", "Spielmonitor aufklappen und laufendes Spiel suchen", "Expand Spielmonitor and look for a running game"),
        ("L52", "Ein Spiel wird überwacht", "A game is being monitored"),
        ("L53", "Zuklappen (Messung läuft weiter)", "Collapse (measurement keeps running)"),
        ("L54", "Erneut suchen", "Search again"),
        ("L55", "Arbeitsspeicher", "Memory"),
        ("L56", "Sitzungsbericht öffnen", "Open session report"),
        ("L57", "Absturzbericht öffnen", "Open crash report"),
    };
}
