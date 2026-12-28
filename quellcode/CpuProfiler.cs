using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Gamesmonitor;

/// <summary>
/// CPU-Anteil aller Prozesse seit der letzten Messung, über die Taktzyklen-Zähler von Windows.
/// Genauer als die übliche CPU-Zeit, die sehr kurze Rechenphasen übersehen kann. Eine Abfrage liefert alle Prozesse auf einmal.
/// </summary>
internal sealed class CpuProfiler
{
    [DllImport("ntdll.dll")]
    static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int needed);

    const int SystemProcessInformation = 5;
    const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

    readonly double _cyclesPerSec = ReadBaseMhz() * 1e6 * Environment.ProcessorCount;
    Dictionary<(int Pid, long Created), ulong> _last = new();
    long _lastAt;

    static double ReadBaseMhz()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return Convert.ToDouble(k?.GetValue("~MHz") ?? 0);
        }
        catch { return 0; }
    }

    /// <summary>Anteile in Prozent der gesamten CPU. Beim ersten Aufruf leer.</summary>
    public List<(int Pid, string Name, double Pct)> Sample()
    {
        var result = new List<(int, string, double)>();
        if (_cyclesPerSec <= 0) return result;

        int size = 1 << 20;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            int st;
            while ((st = NtQuerySystemInformation(SystemProcessInformation, buf, size, out int needed)) == STATUS_INFO_LENGTH_MISMATCH && size < 64 << 20)
            {
                size = Math.Max(size * 2, needed + 65536);
                Marshal.FreeHGlobal(buf);
                buf = IntPtr.Zero;
                buf = Marshal.AllocHGlobal(size);
            }
            if (st != 0) return result;

            long now = Stopwatch.GetTimestamp();
            double secs = _lastAt == 0 ? 0 : (now - _lastAt) / (double)Stopwatch.Frequency;
            var cur = new Dictionary<(int, long), ulong>(_last.Count + 16);
            IntPtr p = buf;
            while (true)
            {
                // SYSTEM_PROCESS_INFORMATION (x64): CycleTime 24, CreateTime 32, ImageName 56 (Länge) / 64 (Zeiger), PID 80
                int pid = (int)Marshal.ReadInt64(p, 80);
                if (pid != 0)
                {
                    ulong cycles = (ulong)Marshal.ReadInt64(p, 24);
                    var key = (pid, Marshal.ReadInt64(p, 32));
                    cur[key] = cycles;
                    // Neue Prozesse zählen ab null: Alles bisher Verbrauchte fiel in dieses Messintervall
                    ulong before = _last.GetValueOrDefault(key);
                    if (secs > 0.2 && cycles > before)
                    {
                        int len = (ushort)Marshal.ReadInt16(p, 56);
                        IntPtr str = Marshal.ReadIntPtr(p, 64);
                        string name = str == IntPtr.Zero || len == 0 ? "System" : Marshal.PtrToStringUni(str, len / 2);
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                        result.Add((pid, name, (cycles - before) / (_cyclesPerSec * secs) * 100));
                    }
                }
                int next = Marshal.ReadInt32(p);
                if (next == 0) break;
                p += next;
            }
            _last = cur;
            _lastAt = now;
        }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        return result;
    }
}
