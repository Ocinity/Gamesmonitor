using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace Gamesmonitor;

/// <summary>
/// Zählt die Bildausgaben (Present-Aufrufe) jedes Prozesses über Windows-Ereignisablaufverfolgung (ETW),
/// so wie Intels PresentMon. Hängt sich in kein Spiel ein. Braucht Administratorrechte.
/// </summary>
internal sealed class FpsTracker : IDisposable
{
    public static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    public static readonly Guid D3D9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    public static readonly Guid DxgKrnlProvider = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    const int DxgiPresentStart = 42, DxgiPresentMpoStart = 55;
    const int D3D9PresentStart = 1;
    const int DxgKrnlPresentInfo = 184;
    const ulong DxgKrnlPresentKeyword = 0x8000000;
    const double KeepMs = 11000;

    sealed class PidFrames
    {
        public readonly Queue<double> Api = new();     // DXGI / D3D9
        public readonly Queue<double> Kernel = new();  // DxgKrnl (z. B. Vulkan, OpenGL)
    }

    readonly object _lock = new();
    readonly Dictionary<int, PidFrames> _frames = new();
    double _now;
    TraceEventSession _session;
    Thread _thread;

    public bool Available { get; private set; }
    (string De, string En) _error;
    public string Error => T(_error.De, _error.En);

    public void Start()
    {
        try
        {
            if (TraceEventSession.IsElevated() != true)
            {
                _error = ("Für FPS mit Administratorrechten starten", "Start with administrator rights for FPS");
                return;
            }
            _session = new TraceEventSession("Gamesmonitor-FPS") { StopOnDispose = true };
            _session.EnableProvider(DxgiProvider, TraceEventLevel.Informational);
            _session.EnableProvider(D3D9Provider, TraceEventLevel.Informational);
            _session.EnableProvider(DxgKrnlProvider, TraceEventLevel.Informational, DxgKrnlPresentKeyword);
            _session.Source.AllEvents += OnEvent;
            _thread = new Thread(() =>
            {
                try { _session.Source.Process(); }
                catch (Exception ex) { _error = ("FPS-Messung beendet: " + ex.Message, "FPS measurement stopped: " + ex.Message); Available = false; }
            }) { IsBackground = true, Name = "FPS-ETW" };
            _thread.Start();
            Available = true;
        }
        catch (Exception ex)
        {
            _error = ("FPS-Messung nicht möglich: " + ex.Message, "FPS measurement not possible: " + ex.Message);
            Available = false;
        }
    }

    void OnEvent(TraceEvent e)
    {
        bool api = false, kernel = false;
        int id = (int)e.ID;
        if (e.ProviderGuid == DxgiProvider) api = id == DxgiPresentStart || id == DxgiPresentMpoStart;
        else if (e.ProviderGuid == D3D9Provider) api = id == D3D9PresentStart;
        else if (e.ProviderGuid == DxgKrnlProvider) kernel = id == DxgKrnlPresentInfo;
        if (!api && !kernel) return;

        double t = e.TimeStampRelativeMSec;
        int pid = e.ProcessID;
        lock (_lock)
        {
            if (t > _now) _now = t;
            if (!_frames.TryGetValue(pid, out var f)) _frames[pid] = f = new PidFrames();
            var q = api ? f.Api : f.Kernel;
            q.Enqueue(t);
            while (q.Count > 0 && q.Peek() < t - KeepMs) q.Dequeue();
        }
    }

    Queue<double> Pick(PidFrames f)
    {
        // Bevorzugt die API-Ereignisse; nur wenn ein Prozess keine liefert, die Kernel-Ereignisse
        bool apiRecent = f.Api.Count > 0 && f.Api.Last() > _now - 2000;
        return apiRecent ? f.Api : f.Kernel;
    }

    /// <summary>Bilder pro Sekunde je Prozess, gemittelt über die letzten 2 Sekunden.</summary>
    public Dictionary<int, double> Rates()
    {
        var r = new Dictionary<int, double>();
        lock (_lock)
        {
            var dead = new List<int>();
            foreach (var (pid, f) in _frames)
            {
                var q = Pick(f);
                int n = q.Count(t => t > _now - 2000);
                if (n > 0) r[pid] = n / 2.0;
                else if ((f.Api.Count == 0 || f.Api.Last() < _now - KeepMs) && (f.Kernel.Count == 0 || f.Kernel.Last() < _now - KeepMs))
                    dead.Add(pid);
            }
            foreach (var pid in dead) _frames.Remove(pid);
        }
        return r;
    }

    public readonly record struct FrameStats(double Fps, double FrameMs, double Low1, double MaxFrameMs, int Stutters);

    /// <summary>
    /// FPS der letzten Sekunde, mittlere Bildzeit und 1%-Low der letzten 10 Sekunden,
    /// längste Bildzeit und Ruckler der letzten Sekunde (Bild dauert mehr als doppelt so lange wie üblich und mindestens 25 ms).
    /// </summary>
    public FrameStats Stats(int pid)
    {
        lock (_lock)
        {
            if (!_frames.TryGetValue(pid, out var f)) return new(double.NaN, double.NaN, double.NaN, double.NaN, 0);
            var ts = Pick(f).Where(t => t > _now - 10000).ToArray();
            if (ts.Length < 2) return new(0, double.NaN, double.NaN, double.NaN, 0);
            double fps = ts.Count(t => t > _now - 1000);
            var gaps = new double[ts.Length - 1];
            for (int i = 1; i < ts.Length; i++) gaps[i - 1] = ts[i] - ts[i - 1];
            double frameMs = gaps.Average();

            var sorted = (double[])gaps.Clone();
            Array.Sort(sorted);
            double median = sorted[sorted.Length / 2];
            int worst = Math.Max(1, sorted.Length / 100);
            double worstAvg = sorted.Skip(sorted.Length - worst).Average();
            double low1 = worstAvg > 0 ? 1000.0 / worstAvg : double.NaN;

            double maxMs = 0; int stutters = 0;
            double limit = Math.Max(median * 2, 25);
            for (int i = 1; i < ts.Length; i++)
            {
                if (ts[i] <= _now - 1000) continue;
                double g = ts[i] - ts[i - 1];
                if (g > maxMs) maxMs = g;
                if (g > limit) stutters++;
            }
            return new(fps, frameMs, low1, maxMs, stutters);
        }
    }

    /// <summary>Testmodus: zählt einige Sekunden lang alle Ereignisse je Anbieter/ID/Prozess.</summary>
    public static string Probe(int seconds)
    {
        if (TraceEventSession.IsElevated() != true) return "Nicht als Administrator gestartet.";
        var counts = new Dictionary<string, int>();
        using var s = new TraceEventSession("Gamesmonitor-Test") { StopOnDispose = true };
        s.EnableProvider(DxgiProvider, TraceEventLevel.Informational);
        s.EnableProvider(D3D9Provider, TraceEventLevel.Informational);
        s.EnableProvider(DxgKrnlProvider, TraceEventLevel.Informational, DxgKrnlPresentKeyword);
        s.Source.AllEvents += e =>
        {
            string prov = e.ProviderGuid == DxgiProvider ? "DXGI" : e.ProviderGuid == D3D9Provider ? "D3D9" : e.ProviderGuid == DxgKrnlProvider ? "DxgKrnl" : e.ProviderGuid.ToString();
            string name;
            try { name = System.Diagnostics.Process.GetProcessById(e.ProcessID).ProcessName; } catch { name = "?"; }
            string key = $"{prov} id={(int)e.ID} {e.TaskName}/{e.OpcodeName} {name}({e.ProcessID})";
            lock (counts) counts[key] = counts.GetValueOrDefault(key) + 1;
        };
        var th = new Thread(() => s.Source.Process()) { IsBackground = true };
        th.Start();
        Thread.Sleep(seconds * 1000);
        s.Stop();
        th.Join(3000);
        lock (counts)
            return string.Join(Environment.NewLine, counts.OrderByDescending(k => k.Value).Take(80).Select(k => $"{k.Value / (double)seconds,8:F1}/s  {k.Key}"));
    }

    public void Dispose()
    {
        try { _session?.Dispose(); } catch { }
    }
}
