using System.Diagnostics;

namespace Gamesmonitor;

internal enum MonitorState { Idle, Searching, NotFound, Tracking, Ended }

/// <summary>Spielsuche, Sitzungen und Messwerte. Läuft im Takt von einer Sekunde auf dem UI-Thread.</summary>
internal sealed class Controller : IDisposable
{
    public const int SearchSeconds = 60;

    // Programme, die Bilder ausgeben, aber keine Spiele sind
    public static readonly HashSet<string> BuiltInExclude = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "explorer", "gamesmonitor", "spielmonitor", "csrss", "winlogon", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "textinputhost", "applicationframehost", "systemsettings", "taskmgr", "lockapp", "widgets", "widgetservice", "searchapp",
        "msedge", "msedgewebview2", "chrome", "firefox", "opera", "opera_gx", "brave", "vivaldi", "iexplore",
        "steam", "steamwebhelper", "upc", "ubisoftconnect", "uplaywebcore", "ubisoftgamelauncher", "epicgameslauncher", "epicwebhelper",
        "eadesktop", "eabackgroundservice", "origin", "galaxyclient", "galaxyclient helper", "battle.net", "agent", "riotclientservices",
        "riotclientux", "riotclientuxrender", "amazongames", "playnite.desktopapp", "playnite.fullscreenapp", "gog galaxy",
        "discord", "spotify", "teams", "ms-teams", "slack", "whatsapp", "telegram", "zoom",
        "obs64", "obs32", "streamlabs obs", "nvidia app", "nvidia overlay", "nvcontainer", "nvsphelper64", "nvidia share",
        "rtss", "msiafterburner", "rtsshooksloader64", "rtsshooksloader", "xboxgamebar", "gamebar", "gamebarftserver",
        "code", "devenv", "rider64", "powershell", "pwsh", "windowsterminal", "cmd", "conhost",
        "vlc", "mpc-hc64", "mpc-hc", "potplayermini64", "potplayermini", "mpv", "wmplayer", "video.ui", "photos", "microsoft.photos",
        "wallpaper32", "wallpaper64", "wallpaperengine", "lively", "rainmeter", "msiexec", "setup", "unitycrashhandler64",
        "crashreportclient", "acrobat", "acrord32", "winword", "excel", "powerpnt", "outlook", "olk", "onenote", "notepad",
    };

    readonly SystemMetrics _metrics = new();
    public string GpuName => _metrics.GpuName;
    public readonly FpsTracker Fps = new();
    public readonly WhiteGuard WhiteGuard = new();
    public Settings Settings { get; }

    public MonitorState State { get; private set; } = MonitorState.Idle;
    public Session Session { get; private set; }
    public MetricSample LastSample { get; private set; }
    public Row LastRow { get; private set; }
    public DateTime SearchStart { get; private set; }
    public string EndText { get; private set; }
    public Session.CrashInfo LastCrash { get; private set; }
    public bool CheckingCrash { get; private set; }

    int _candidatePid, _candidateTicks;
    int _switchPid, _switchTicks;
    bool _researchAfterLauncher;

    public event Action Changed;

    public Controller(Settings settings)
    {
        Settings = settings;
        Fps.Start();
    }

    public int SearchRemaining => Math.Max(0, SearchSeconds - (int)(DateTime.Now - SearchStart).TotalSeconds);

    public void BeginSearch()
    {
        if (State == MonitorState.Tracking) return;
        State = MonitorState.Searching;
        SearchStart = DateTime.Now;
        _candidatePid = 0; _candidateTicks = 0;
        LastCrash = null;
        EndText = null;
        Changed?.Invoke();
    }

    public void Reset()
    {
        if (State == MonitorState.Tracking) return;
        State = MonitorState.Idle;
        Changed?.Invoke();
    }

    public void Tick()
    {
        try
        {
            LastSample = _metrics.Sample();
            switch (State)
            {
                case MonitorState.Searching: TickSearch(); break;
                case MonitorState.Tracking: TickTracking(); break;
            }
            UpdateWarnings();
            UpdateWhiteGuard();
        }
        catch (Exception ex) { Paths.LogError(T("Takt", "Tick"), ex); }
        Changed?.Invoke();
    }

    // ---------------- Spielsuche ----------------

    sealed class Candidate
    {
        public Process Proc;
        public double Score, Gpu, Rate;
    }

    List<Candidate> FindCandidates()
    {
        var rates = Fps.Available ? Fps.Rates() : new Dictionary<int, double>();
        var gpu = LastSample.Gpu3dByPid;
        var pids = new HashSet<int>(rates.Keys);
        pids.UnionWith(gpu.Keys);
        int self = Environment.ProcessId;
        var list = new List<Candidate>();
        foreach (int pid in pids)
        {
            if (pid <= 4 || pid == self) continue;
            double r = rates.GetValueOrDefault(pid), g = gpu.GetValueOrDefault(pid);
            // Ein Spiel gibt laufend Bilder aus oder lastet die Grafikkarte aus
            if (r < 20 && g < 10) continue;
            Process p;
            try { p = Process.GetProcessById(pid); } catch { continue; }
            if (BuiltInExclude.Contains(p.ProcessName) || Settings.IsExcluded(p.ProcessName)) { p.Dispose(); continue; }
            string path = Native.GetProcessPath(pid) ?? "";
            if (path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) { p.Dispose(); continue; }
            IntPtr wnd;
            try { wnd = p.MainWindowHandle; } catch { wnd = IntPtr.Zero; }
            if (wnd == IntPtr.Zero || !Native.IsWindowVisible(wnd)) { p.Dispose(); continue; }
            list.Add(new Candidate { Proc = p, Gpu = g, Rate = r, Score = g + Math.Min(r, 300) / 3.0 });
        }
        return list.OrderByDescending(c => c.Score).ToList();
    }

    void TickSearch()
    {
        var cands = FindCandidates();
        var best = cands.FirstOrDefault();
        foreach (var c in cands.Skip(1)) c.Proc.Dispose();

        if (best != null)
        {
            if (best.Proc.Id == _candidatePid) _candidateTicks++;
            else { _candidatePid = best.Proc.Id; _candidateTicks = 1; }

            if (_candidateTicks >= 3) // 3 Sekunden stabil vorne -> das ist das Spiel
            {
                StartSession(best.Proc);
                return;
            }
            best.Proc.Dispose();
        }
        else { _candidatePid = 0; _candidateTicks = 0; }

        if ((DateTime.Now - SearchStart).TotalSeconds >= SearchSeconds)
            State = MonitorState.NotFound;
    }

    /// <summary>Testmodus: behandelt einen beliebigen Prozess wie ein erkanntes Spiel.</summary>
    public void ForceSession(int pid)
    {
        StartSession(Process.GetProcessById(pid));
        Changed?.Invoke();
    }

    void StartSession(Process p)
    {
        Session?.Dispose();
        Session = new Session(p);
        State = MonitorState.Tracking;
        _switchPid = 0; _switchTicks = 0;
        if (_researchAfterLauncher) Session.Notes.Add(T("Gefunden nach Neustart der Suche (vorheriges Programm war vermutlich ein Launcher).", "Found after restarting the search (the previous program was probably a launcher)."));
        _researchAfterLauncher = false;
        ResetWarningHistory();
        Settings.RememberDetected(Session.ExeName, Session.ExePath, Session.DisplayName);
    }

    /// <summary>
    /// Das gerade erkannte Programm ist kein Spiel: dauerhaft ausschließen, Sitzung ohne Bericht verwerfen und sofort weitersuchen.
    /// </summary>
    public string ExcludeCurrentAndResearch()
    {
        if (State != MonitorState.Tracking || Session == null) return null;
        var s = Session;
        Settings.AddExclude(s.ExeName, s.ExePath);
        s.Discard();
        Session = null;
        LastRow = null;
        State = MonitorState.Idle;
        BeginSearch();
        UpdateWhiteGuard();
        return s.ExeName;
    }

    // ---------------- Live-Warnungen ----------------

    public sealed record LiveWarning(string Key, string Text, bool Severe);

    public IReadOnlyList<LiveWarning> Warnings { get; private set; } = Array.Empty<LiveWarning>();
    readonly Dictionary<string, (DateTime Seen, LiveWarning W)> _warnSeen = new();
    readonly Queue<int> _recentStutters = new();
    readonly List<double> _fpsHistory = new();
    int _diskFullTicks;

    void ResetWarningHistory()
    {
        _recentStutters.Clear();
        _fpsHistory.Clear();
        _diskFullTicks = 0;
        _warnSeen.Clear();
        Warnings = Array.Empty<LiveWarning>();
    }

    void UpdateWarnings()
    {
        if (!Settings.LiveWarnings)
        {
            _warnSeen.Clear();
            Warnings = Array.Empty<LiveWarning>();
            return;
        }
        var now = DateTime.Now;
        var cur = new List<LiveWarning>();
        var s = LastSample;
        if (s != null)
        {
            if (s.VramPct >= 95) cur.Add(new("vram", T($"VRAM fast voll ({s.VramPct:F0} %)", $"VRAM almost full ({s.VramPct:F0}%)"), true));
            else if (s.VramPct >= 90) cur.Add(new("vram", T($"VRAM wird knapp ({s.VramPct:F0} %)", $"VRAM running low ({s.VramPct:F0}%)"), false));
            if (s.RamPct >= 95) cur.Add(new("ram", T($"Arbeitsspeicher fast voll ({s.RamPct:F0} %)", $"Memory almost full ({s.RamPct:F0}%)"), true));
            else if (s.RamPct >= 90) cur.Add(new("ram", T($"Arbeitsspeicher wird knapp ({s.RamPct:F0} %)", $"Memory running low ({s.RamPct:F0}%)"), false));
            // Das Leistungslimit greift bei Volllast immer und ist normal – gemeldet werden nur echte Probleme
            var bad = s.Throttle.Split('+', StringSplitOptions.RemoveEmptyEntries).Where(t => t != "Leistungslimit").ToList();
            if (bad.Count > 0) cur.Add(new("throttle", T($"GPU drosselt ({string.Join(", ", bad)})", $"GPU throttling ({string.Join(", ", bad.Select(x => Word(x)))})"), true));
            if (s.GpuTemp >= 90) cur.Add(new("temp", T($"GPU sehr heiß ({s.GpuTemp:F0} °C)", $"GPU very hot ({s.GpuTemp:F0} °C)"), true));
            else if (s.GpuTemp >= 85) cur.Add(new("temp", T($"GPU heiß ({s.GpuTemp:F0} °C)", $"GPU hot ({s.GpuTemp:F0} °C)"), false));
        }
        if (State == MonitorState.Tracking && Session != null && LastRow != null)
        {
            var r = LastRow;
            if (Session.NotRespondingFor.TotalSeconds >= 2)
                cur.Add(new("hang", T($"Spiel reagiert nicht ({Session.NotRespondingFor.TotalSeconds:F0} s)", $"Game not responding ({Session.NotRespondingFor.TotalSeconds:F0} s)"), true));

            _recentStutters.Enqueue(r.Stutters);
            while (_recentStutters.Count > 5) _recentStutters.Dequeue();
            int st = _recentStutters.Sum();
            if (st >= 3) cur.Add(new("stutter", T($"Ruckler ({st} in 5 s)", $"Stutter ({st} in 5 s)"), false));

            if (!double.IsNaN(r.Fps) && r.Fps > 0)
            {
                if (_fpsHistory.Count >= 30)
                {
                    var sorted = _fpsHistory.OrderBy(x => x).ToList();
                    double median = sorted[sorted.Count / 2];
                    if (median >= 30 && r.Fps < median * 0.5)
                        cur.Add(new("fpsdrop", T($"FPS-Einbruch ({r.Fps:F0} statt ~{median:F0})", $"FPS drop ({r.Fps:F0} instead of ~{median:F0})"), false));
                }
                _fpsHistory.Add(r.Fps);
                if (_fpsHistory.Count > 120) _fpsHistory.RemoveAt(0);
            }

            _diskFullTicks = r.DiskBusy >= 95 ? _diskFullTicks + 1 : 0;
            if (_diskFullTicks >= 5) cur.Add(new("disk", T($"Laufwerk am Limit ({_diskFullTicks} s)", $"Drive at its limit ({_diskFullTicks} s)"), false));
        }

        foreach (var w in cur)
        {
            if (!_warnSeen.ContainsKey(w.Key)) Session?.LogWarning(w.Text);
            _warnSeen[w.Key] = (now, w);
        }
        // 3 Sekunden nachhalten, damit die Anzeige nicht flackert
        foreach (var k in _warnSeen.Where(kv => (now - kv.Value.Seen).TotalSeconds > 3).Select(kv => kv.Key).ToList())
            _warnSeen.Remove(k);
        Warnings = _warnSeen.Values.Select(v => v.W).OrderByDescending(w => w.Severe).ToList();
    }

    // ---------------- Laufende Sitzung ----------------

    void TickTracking()
    {
        var s = Session;
        if (s.HasExited(out int? exitCode))
        {
            EndSession(exitCode);
            return;
        }
        LastRow = s.Measure(LastSample, Fps);
        if (!string.IsNullOrEmpty(s.ExePath) && Settings.LastGamePath != s.ExePath)
        {
            Settings.LastGamePath = s.ExePath;
            Settings.Save();
        }

        // In den ersten 3 Minuten: Wenn ein anderes Programm deutlich mehr Bilder ausgibt (Launcher -> Spiel), wechseln
        if ((DateTime.Now - s.Start).TotalSeconds < 180)
        {
            var cands = FindCandidates();
            var cur = cands.FirstOrDefault(c => c.Proc.Id == s.Pid);
            double curScore = cur?.Score ?? 0;
            var other = cands.FirstOrDefault(c => c.Proc.Id != s.Pid);
            if (other != null && other.Score > curScore * 1.5 + 10)
            {
                if (other.Proc.Id == _switchPid) _switchTicks++;
                else { _switchPid = other.Proc.Id; _switchTicks = 1; }
                if (_switchTicks >= 5)
                {
                    s.Retarget(other.Proc);
                    Settings.RememberDetected(s.ExeName, s.ExePath, s.DisplayName);
                    _switchPid = 0; _switchTicks = 0;
                    cands.Remove(other);
                }
            }
            else { _switchPid = 0; _switchTicks = 0; }
            foreach (var c in cands) c.Proc.Dispose();
        }
    }

    void EndSession(int? exitCode)
    {
        var s = Session;
        s.MarkEnded();
        State = MonitorState.Ended;
        CheckingCrash = true;
        EndText = T($"{s.DisplayName} beendet · {Session.FormatDuration(s.Duration)}", $"{s.DisplayName} closed · {Session.FormatDuration(s.Duration)}") +
                  (double.IsNaN(s.AvgFps) ? "" : T($" · Ø {s.AvgFps:F0} FPS", $" · avg {s.AvgFps:F0} FPS"));
        UpdateWhiteGuard();
        // Windows braucht einige Sekunden, bis der Fehlerbericht im Ereignisprotokoll steht
        Task.Run(async () =>
        {
            await Task.Delay(12000);
            Session.CrashInfo info;
            try { info = s.CheckCrash(exitCode); }
            catch (Exception ex) { Paths.LogError(T("Absturzprüfung", "Crash check"), ex); info = new Session.CrashInfo(); }
            s.Dispose();
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                CheckingCrash = false;
                LastCrash = info;
                if (!string.IsNullOrEmpty(info.SessionReportPath))
                {
                    Settings.LastSessionReport = info.SessionReportPath;
                    Settings.Save();
                }
                // Kurz nach dem Start ohne Absturz beendet: war vermutlich ein Launcher -> weiter suchen
                if (!info.IsCrash && s.Duration.TotalSeconds < 180 && State == MonitorState.Ended)
                {
                    _researchAfterLauncher = true;
                    BeginSearch();
                    return;
                }
                Changed?.Invoke();
            });
        });
    }

    // ---------------- Weißschutz ----------------

    public void UpdateWhiteGuard()
    {
        bool inGame = State == MonitorState.Tracking;
        bool want = Settings.WhiteGuard && (inGame || Settings.WhiteGlobal);
        if (!want)
        {
            if (WhiteGuard.Running) WhiteGuard.Stop();
            return;
        }
        WhiteGuard.Threshold = Settings.WhiteThreshold;
        WhiteGuard.Dim = inGame ? Settings.WhiteDim : Settings.WhiteDimGlobal;
        // Im Spiel der Monitor mit dem Spiel, sonst der Hauptmonitor
        IntPtr wnd = inGame ? Session?.MainWindow ?? IntPtr.Zero : IntPtr.Zero;
        IntPtr mon = wnd != IntPtr.Zero
            ? Native.MonitorFromWindow(wnd, Native.MONITOR_DEFAULTTOPRIMARY)
            : Native.GetMonitors().First(m => m.Primary).Handle;
        WhiteGuard.Start(mon, Settings.WhiteThreshold);
    }

    public void Dispose()
    {
        WhiteGuard.Dispose();
        Fps.Dispose();
        _metrics.Dispose();
        Session?.Dispose();
    }
}
