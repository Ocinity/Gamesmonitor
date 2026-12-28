using System.Text.Json;

namespace Gamesmonitor;

internal static class Paths
{
    public static readonly string Root = PickRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>Datenordner. Bis Version 1.0.0 hieß das Programm „Spielmonitor“: vorhandene Daten dort weiter benutzen.</summary>
    internal static string PickRoot(string home)
    {
        string root = Path.Combine(home, "Gamesmonitor"), old = Path.Combine(home, "Spielmonitor");
        return !File.Exists(Path.Combine(root, "einstellungen.json")) && File.Exists(Path.Combine(old, "einstellungen.json")) ? old : root;
    }

    public static readonly string Logs = Path.Combine(Root, "protokolle");
    public static readonly string Reports = Path.Combine(Root, "absturzberichte");
    public static readonly string SettingsFile = Path.Combine(Root, "einstellungen.json");
    public static readonly string ErrorLog = Path.Combine(Logs, "gamesmonitor-fehler.log");

    public static void Ensure()
    {
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Reports);
    }

    public static void LogError(string context, Exception ex)
    {
        try { File.AppendAllText(ErrorLog, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {context}: {ex}{Environment.NewLine}"); } catch { }
    }
}

internal sealed class RecentGame
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public DateTime LastSeen { get; set; }
}

internal sealed class Settings
{
    /// <summary>Deckkraft des Overlays, 0,2–1,0 (0,5 = 50 % transparent).</summary>
    public double Opacity { get; set; } = 0.5;

    /// <summary>Größe des Overlays, 0,75–1,5.</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>Weißschutz: dunkelt den Monitor mit dem Spiel ab, wenn das Bild weiß wird.</summary>
    public bool WhiteGuard { get; set; } = false;

    /// <summary>Ab welcher Helligkeit (in %) ein Bildbereich als weiß gilt.</summary>
    public int WhiteThreshold { get; set; } = 85;

    /// <summary>Wie stark der Weißschutz abdunkelt, in Prozent (100 = ganz schwarz).</summary>
    public int WhiteDim { get; set; } = 80;

    /// <summary>Weißschutz auch ohne Spiel, für alles auf dem Hauptmonitor.</summary>
    public bool WhiteGlobal { get; set; } = false;

    /// <summary>Abdunklung außerhalb von Spielen, in Prozent. Schwächer, damit weiße Webseiten lesbar bleiben.</summary>
    public int WhiteDimGlobal { get; set; } = 60;

    /// <summary>Pfad des zuletzt erkannten Spiels (für „Spielordner öffnen“, auch nach einem Neustart).</summary>
    public string LastGamePath { get; set; } = "";

    /// <summary>Letzter Sitzungsbericht.</summary>
    public string LastSessionReport { get; set; } = "";

    /// <summary>Zusätzliche Programme (ohne .exe), die nie als Spiel erkannt werden sollen.</summary>
    public List<string> Exclude { get; set; } = new();

    /// <summary>Pfade zu den ausgeschlossenen Programmen (nur für Symbol und Anzeige).</summary>
    public Dictionary<string, string> ExcludePaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Zuletzt als Spiel erkannte Programme (neueste zuerst, höchstens 12).</summary>
    public List<RecentGame> RecentDetected { get; set; } = new();

    /// <summary>Warnungen im Overlay (VRAM voll, Drosselung, Ruckler, Hänger …).</summary>
    public bool LiveWarnings { get; set; } = true;

    /// <summary>Zuletzt geöffneter Reiter im Einstellungsfenster.</summary>
    public string SettingsTab { get; set; } = "Anzeige";

    /// <summary>Sprache: „en“ (Standard) oder „de“.</summary>
    public string Language { get; set; } = "en";

    public bool IsExcluded(string name) => Exclude.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Macht aus Eingaben wie „C:\Spiele\launcher.exe“ oder „Launcher.EXE“ den Programmnamen „Launcher“.</summary>
    public static string NormalizeName(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string s = input.Trim().Trim('"').Trim();
        if (s.Contains('\\') || s.Contains('/')) s = Path.GetFileName(s);
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        s = s.Trim();
        if (s.Length == 0 || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        return s;
    }

    public bool AddExclude(string name, string path = null)
    {
        if (string.IsNullOrEmpty(name) || IsExcluded(name)) return false;
        Exclude.Add(name);
        if (!string.IsNullOrEmpty(path)) ExcludePaths[name] = path;
        Exclude.Sort(StringComparer.OrdinalIgnoreCase);
        Save();
        return true;
    }

    public void RemoveExclude(string name)
    {
        Exclude.RemoveAll(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        ExcludePaths.Remove(name);
        Save();
    }

    public void RememberDetected(string name, string path, string display)
    {
        RecentDetected.RemoveAll(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        RecentDetected.Insert(0, new RecentGame { Name = name, Path = path, DisplayName = display, LastSeen = DateTime.Now });
        if (RecentDetected.Count > 12) RecentDetected.RemoveRange(12, RecentDetected.Count - 12);
        Save();
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.SettingsFile))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(Paths.SettingsFile)) ?? new Settings();
                s.Exclude ??= new();
                s.ExcludePaths = new Dictionary<string, string>(s.ExcludePaths ?? new(), StringComparer.OrdinalIgnoreCase);
                s.RecentDetected ??= new();
                return s;
            }
        }
        catch (Exception ex) { Paths.LogError(T("Einstellungen laden", "Loading settings"), ex); }
        return new Settings();
    }

    public void Save()
    {
        try { File.WriteAllText(Paths.SettingsFile, JsonSerializer.Serialize(this, Json)); }
        catch (Exception ex) { Paths.LogError(T("Einstellungen speichern", "Saving settings"), ex); }
    }
}
