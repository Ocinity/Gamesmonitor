using System.Runtime.InteropServices;

namespace Gamesmonitor;

/// <summary>
/// Dunkelt einen Monitor über seine Gammatabelle ab. Wirkt auch bei exklusivem Vollbild, wo kein Fenster über dem Spiel liegen kann.
/// Die Bildschirmaufnahme bleibt davon unberührt, die Helligkeitsmessung läuft also weiter.
/// Ohne die Windows-Freischaltung (GdiIcmGammaRange) lehnt Windows mehr als 50 % ab.
/// </summary>
internal sealed class GammaDimmer
{
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateDCW(string driver, string device, string output, IntPtr mode);
    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")]
    static extern bool GetDeviceGammaRamp(IntPtr dc, [Out] ushort[] ramp);
    [DllImport("gdi32.dll")]
    static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);
    [DllImport("shell32.dll")]
    static extern int SHQueryUserNotificationState(out int state);

    /// <summary>Stärkste Abdunklung in Prozent, die Windows ohne Freischaltung erlaubt.</summary>
    public const int LockedMax = 50;

    static string BackupFile => Path.Combine(Paths.Root, "gamma-sicherung.txt");

    string _device;
    ushort[] _original;

    public bool Active => _original != null;

    /// <summary>Läuft gerade ein Programm in exklusivem Vollbild?</summary>
    public static bool ExclusiveFullscreen()
    {
        const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
        return SHQueryUserNotificationState(out int s) == 0 && s == QUNS_RUNNING_D3D_FULL_SCREEN;
    }

    public static bool Unlocked
    {
        get
        {
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM");
                return k?.GetValue("GdiIcmGammaRange") is int v && v == 256;
            }
            catch { return false; }
        }
    }

    public bool Apply(string device, int dimPercent)
    {
        IntPtr dc = CreateDCW(null, device, null, IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        try
        {
            if (_original == null)
            {
                var cur = new ushort[768];
                if (!GetDeviceGammaRamp(dc, cur)) return false;
                // Vor dem Abdunkeln sichern: Bricht das Programm ab, stellt der nächste Start die Helligkeit wieder her
                File.WriteAllText(BackupFile, device + "\n" + string.Join(",", cur));
                _original = cur;
                _device = device;
            }
            if (Set(dc, _original, dimPercent) || (dimPercent > LockedMax && Set(dc, _original, LockedMax))) return true;
        }
        finally { DeleteDC(dc); }
        Restore();
        return false;
    }

    static bool Set(IntPtr dc, ushort[] original, int dimPercent)
    {
        double f = 1 - dimPercent / 100.0;
        return SetDeviceGammaRamp(dc, Array.ConvertAll(original, v => (ushort)(v * f)));
    }

    public void Restore()
    {
        if (_original == null) return;
        if (Write(_device, _original)) DeleteBackup();
        _original = null;
    }

    /// <summary>Beim Programmstart: eine Abdunklung aufheben, die ein abgebrochener Lauf hinterlassen hat.</summary>
    public static bool RestoreLeftover()
    {
        try
        {
            if (!File.Exists(BackupFile)) return false;
            var parts = File.ReadAllText(BackupFile).Split('\n');
            var ramp = parts[1].Split(',').Select(ushort.Parse).ToArray();
            if (ramp.Length != 768 || !Write(parts[0], ramp)) return false;
            DeleteBackup();
            return true;
        }
        catch (Exception ex) { Paths.LogError(T("Helligkeit wiederherstellen", "Restoring brightness"), ex); return false; }
    }

    static bool Write(string device, ushort[] ramp)
    {
        IntPtr dc = CreateDCW(null, device, null, IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        try { return SetDeviceGammaRamp(dc, ramp); }
        finally { DeleteDC(dc); }
    }

    static void DeleteBackup() { try { File.Delete(BackupFile); } catch { } }
}
