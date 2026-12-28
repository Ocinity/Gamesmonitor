using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text;

namespace Gamesmonitor;

internal sealed class Row
{
    public DateTime Time;
    public double Fps = double.NaN, Low1 = double.NaN, FrameMs = double.NaN, MaxFrameMs = double.NaN;
    public int Stutters;
    public double Cpu, CpuMaxCore, Gpu, VramGb, VramPct = double.NaN, DiskBusy, DiskMBps, RamGb, RamPct = double.NaN;
    public double GpuTemp = double.NaN, GpuClock = double.NaN, GpuPowerW = double.NaN;
    public string Throttle = "";
    public double GameCpu = double.NaN, GameRamMb = double.NaN, GameVramGb = double.NaN;
    public double Dpc, DpcMaxCore, Interrupt;
    /// <summary>CPU-Anteil je Programm in dieser Sekunde (gleichnamige Prozesse zusammengefasst).</summary>
    public Dictionary<string, double> ProcCpu = new();
    public bool Responding = true;
    public string Limit = "";

    /// <summary>Was in dieser Sekunde die Bildrate begrenzt hat.</summary>
    public static string Classify(Row r)
    {
        if (double.IsNaN(r.Fps) || r.Fps <= 0) return "";
        if (!double.IsNaN(r.VramPct) && r.VramPct >= 95) return "VRAM";
        if (r.Gpu >= 95) return "GPU";
        if (r.CpuMaxCore >= 90 && r.Gpu < 85) return "CPU";
        if (r.Gpu < 85 && r.CpuMaxCore < 85) return "Begrenzt";
        return "gemischt";
    }
}

/// <summary>Eine Spielsitzung: Messprotokoll (CSV), letzte 60 Sekunden, geladene Module, Absturzprüfung.</summary>
internal sealed class Session : IDisposable
{
    /// <summary>Sprache des Messprotokolls: beim Start festgelegt, damit eine Datei einheitlich bleibt.</summary>
    readonly bool _csvEn = Loc.English;

    public int Pid { get; private set; }
    public string ExeName { get; private set; }
    public string ExePath { get; private set; }
    public string DisplayName { get; private set; }
    public char? Drive { get; private set; }
    public DateTime Start { get; } = DateTime.Now;
    public DateTime End { get; private set; }
    public IntPtr MainWindow { get; private set; }
    public readonly List<string> Notes = new();

    Process _proc;
    DateTime _procStart;
    TimeSpan _lastCpu;
    DateTime _lastCpuAt;
    StreamWriter _csv;
    public string CsvPath { get; private set; }
    readonly Queue<Row> _last60 = new();
    readonly CpuProfiler _profiler = new();
    List<string> _modules = new();
    string _modulesError;
    DateTime _modulesAt;
    DateTime _notRespondingSince = DateTime.MinValue;
    public bool WasHungAtEnd { get; private set; }

    // Zusammenfassung
    double _fpsSum, _cpuSum, _gpuSum; int _fpsN, _n;
    double _low1Min = double.MaxValue;

    public Session(Process p)
    {
        Attach(p);
        string safe = string.Concat(ExeName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        CsvPath = Path.Combine(Paths.Logs, $"{Start:yyyy-MM-dd_HH-mm-ss}_{safe}.csv");
        _csv = new StreamWriter(CsvPath, false, new UTF8Encoding(true)) { AutoFlush = true };
        _csv.WriteLine(T("Zeit;FPS;1%_Low;Bildzeit_ms;Max_Bildzeit_ms;Ruckler;CPU_%;CPU_max_Kern_%;GPU_%;GPU_Temp_C;GPU_Takt_MHz;GPU_Watt;GPU_Drosselung;" +
                       "VRAM_GB;VRAM_%;Laufwerk_%;Laufwerk_MB/s;RAM_GB;RAM_%;Spiel_CPU_%;Spiel_RAM_MB;Spiel_VRAM_GB;Reagiert;Begrenzt_durch;DPC_%;DPC_max_Kern_%;Interrupt_%;CPU_Programme",
                         "Time;FPS;1%_Low;Frame_time_ms;Max_frame_time_ms;Stutters;CPU_%;CPU_max_core_%;GPU_%;GPU_temp_C;GPU_clock_MHz;GPU_watts;GPU_throttling;" +
                         "VRAM_GB;VRAM_%;Drive_%;Drive_MB/s;RAM_GB;RAM_%;Game_CPU_%;Game_RAM_MB;Game_VRAM_GB;Responding;Limited_by;DPC_%;DPC_max_core_%;Interrupt_%;CPU_programs"));
    }

    void Attach(Process p)
    {
        _proc = p;
        Pid = p.Id;
        ExeName = p.ProcessName;
        ExePath = Native.GetProcessPath(p.Id) ?? "";
        try { _procStart = p.StartTime; } catch { _procStart = DateTime.MinValue; }
        DisplayName = ExeName;
        try
        {
            if (ExePath.Length > 0)
            {
                var vi = FileVersionInfo.GetVersionInfo(ExePath);
                string n = !string.IsNullOrWhiteSpace(vi.ProductName) ? vi.ProductName : vi.FileDescription;
                if (!string.IsNullOrWhiteSpace(n) && n.Length <= 40) DisplayName = n.Trim();
            }
        }
        catch { }
        Drive = ExePath.Length > 1 && ExePath[1] == ':' ? ExePath[0] : null;
        try { _lastCpu = p.TotalProcessorTime; _lastCpuAt = DateTime.Now; } catch { _lastCpu = TimeSpan.Zero; }
        _modules = new List<string>();
        _modulesAt = DateTime.MinValue;
    }

    /// <summary>Wechselt auf einen anderen Prozess (z. B. vom Launcher zum eigentlichen Spiel).</summary>
    public void Retarget(Process p)
    {
        string old = $"{ExeName} ({Pid})";
        Attach(p);
        Notes.Add(T($"{DateTime.Now:HH:mm:ss} Wechsel von {old} zu {ExeName} ({Pid})", $"{DateTime.Now:HH:mm:ss} Switched from {old} to {ExeName} ({Pid})"));
        _csv.WriteLine($"# {Notes[^1]}");
    }

    /// <summary>Prüft, ob der Prozess noch läuft. Liefert den Exit-Code, wenn er lesbar ist.</summary>
    public bool HasExited(out int? exitCode)
    {
        exitCode = null;
        try
        {
            if (_proc.HasExited)
            {
                try { exitCode = _proc.ExitCode; } catch { }
                return true;
            }
            return false;
        }
        catch
        {
            // Kein Zugriff auf den Prozess (z. B. Anti-Cheat): über die Prozessliste prüfen
            try
            {
                var p = Process.GetProcessById(Pid);
                return _procStart != DateTime.MinValue && p.StartTime != _procStart;
            }
            catch { return true; }
        }
    }

    public Row Measure(MetricSample s, FpsTracker fps)
    {
        var row = new Row
        {
            Time = DateTime.Now,
            Cpu = s.Cpu,
            CpuMaxCore = s.CpuMaxCore,
            Dpc = s.Dpc, DpcMaxCore = s.DpcMaxCore, Interrupt = s.Interrupt,
            Gpu = s.Gpu,
            GpuTemp = s.GpuTemp,
            GpuClock = s.GpuClock,
            GpuPowerW = s.GpuPowerW,
            Throttle = s.Throttle,
            VramGb = s.VramGb,
            VramPct = s.VramPct,
            RamGb = s.RamUsedGb,
            RamPct = s.RamPct,
            GameVramGb = s.VramGbByPid.TryGetValue(Pid, out var gv) ? gv : double.NaN
        };
        var disk = s.DiskFor(Drive);
        if (disk != null) { row.DiskBusy = disk.Busy; row.DiskMBps = disk.MBps; }

        if (fps.Available)
        {
            var st = fps.Stats(Pid);
            row.Fps = st.Fps; row.FrameMs = st.FrameMs; row.Low1 = st.Low1;
            row.MaxFrameMs = st.MaxFrameMs; row.Stutters = st.Stutters;
        }
        row.Limit = Row.Classify(row);

        try
        {
            _proc.Refresh();
            var cpu = _proc.TotalProcessorTime;
            var now = DateTime.Now;
            double secs = (now - _lastCpuAt).TotalSeconds;
            if (secs > 0.2 && _lastCpu != TimeSpan.Zero)
                row.GameCpu = Math.Clamp((cpu - _lastCpu).TotalSeconds / secs / Environment.ProcessorCount * 100, 0, 100);
            _lastCpu = cpu; _lastCpuAt = now;
            row.GameRamMb = _proc.WorkingSet64 / 1048576.0;
            MainWindow = _proc.MainWindowHandle;
        }
        catch { }

        try
        {
            var procs = _profiler.Sample();
            foreach (var (pid, name, pct) in procs)
            {
                row.ProcCpu[name] = row.ProcCpu.GetValueOrDefault(name) + pct;
                if (pid == Pid) row.GameCpu = Math.Clamp(pct, 0, 100);
            }
        }
        catch (Exception ex) { if (!_profilerFailed) { _profilerFailed = true; Paths.LogError(T("CPU je Programm", "CPU per program"), ex); } }

        if (MainWindow != IntPtr.Zero && Native.IsWindow(MainWindow) && Native.IsHungAppWindow(MainWindow))
        {
            row.Responding = false;
            if (_notRespondingSince == DateTime.MinValue) _notRespondingSince = row.Time;
        }
        else _notRespondingSince = DateTime.MinValue;

        // Auflösung und Fenstermodus alle 5 s prüfen, Änderungen ins Protokoll schreiben
        if ((DateTime.Now - _windowAt).TotalSeconds >= 5)
        {
            _windowAt = DateTime.Now;
            string w = DescribeWindow(MainWindow);
            if (w != null && w != WindowMode)
            {
                WindowMode = w;
                WindowModes.Add($"{DateTime.Now:HH:mm:ss} {w}");
                _csv.WriteLine(T($"# {DateTime.Now:HH:mm:ss} Anzeige: {w}", $"# {DateTime.Now:HH:mm:ss} Display: {w}"));
            }
        }

        // Module 5 s nach dem Start und dann alle 30 s erfassen (für den Absturzbericht)
        if ((DateTime.Now - Start).TotalSeconds >= 5 && (DateTime.Now - _modulesAt).TotalSeconds >= 30)
        {
            var mods = Native.GetModules(Pid, out var err);
            if (mods.Count > 0) { _modules = mods; _modulesError = null; }
            else if (_modules.Count == 0) _modulesError = err;
            _modulesAt = DateTime.Now;
        }

        Add(row);
        return row;
    }

    bool _profilerFailed;
    DateTime _windowAt = DateTime.MinValue;
    public string WindowMode { get; private set; }
    public readonly List<string> WindowModes = new();

    /// <summary>Auflösung und Modus des Spielfensters, z. B. „2560×1440 Vollbild/randlos auf \\.\DISPLAY1“.</summary>
    static string DescribeWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd) || !Native.GetWindowRect(hwnd, out var r)) return null;
        var mon = Native.GetMonitor(Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTOPRIMARY));
        long style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64();
        bool caption = (style & Native.WS_CAPTION) == Native.WS_CAPTION;
        bool coversMonitor = mon != null && r.Left <= mon.Bounds.Left && r.Top <= mon.Bounds.Top
                             && r.Right >= mon.Bounds.Right && r.Bottom >= mon.Bounds.Bottom;
        string mode = coversMonitor && !caption ? T("Vollbild/randlos", "fullscreen/borderless") : caption ? T("Fenster", "windowed") : T("randloses Fenster", "borderless window");
        int w = coversMonitor && mon != null ? mon.Bounds.Width : r.Width;
        int h = coversMonitor && mon != null ? mon.Bounds.Height : r.Height;
        return $"{w}×{h} {mode}" + (mon != null ? T($" auf {mon.Device}", $" on {mon.Device}") + (mon.Primary ? T(" (Hauptmonitor)", " (main monitor)") : "") : "");
    }

    public TimeSpan NotRespondingFor =>
        _notRespondingSince == DateTime.MinValue ? TimeSpan.Zero : DateTime.Now - _notRespondingSince;

    readonly List<Row> _all = new();

    void Add(Row r)
    {
        _all.Add(r);
        _last60.Enqueue(r);
        while (_last60.Count > 60) _last60.Dequeue();
        _n++; _cpuSum += r.Cpu; _gpuSum += r.Gpu;
        if (!double.IsNaN(r.Fps) && r.Fps > 0) { _fpsSum += r.Fps; _fpsN++; }
        if (!double.IsNaN(r.Low1) && r.Low1 > 0 && (DateTime.Now - Start).TotalSeconds > 15) _low1Min = Math.Min(_low1Min, r.Low1);
        _csv.WriteLine(Format(r));
    }

    static string N(double v, string f = "F1", CultureInfo c = null) => double.IsNaN(v) ? "" : v.ToString(f, c ?? Cul);

    string Format(Row r)
    {
        var cul = CultureFor(_csvEn);
        string N(double v, string f = "F1") => Session.N(v, f, cul);
        return string.Join(";",
        r.Time.ToString("HH:mm:ss"), N(r.Fps, "F0"), N(r.Low1, "F0"), N(r.FrameMs), N(r.MaxFrameMs), r.Stutters.ToString(),
        N(r.Cpu, "F0"), N(r.CpuMaxCore, "F0"), N(r.Gpu, "F0"), N(r.GpuTemp, "F0"), N(r.GpuClock, "F0"), N(r.GpuPowerW, "F0"), WordList(r.Throttle, _csvEn),
        N(r.VramGb, "F2"), N(r.VramPct, "F0"), N(r.DiskBusy, "F0"), N(r.DiskMBps), N(r.RamGb), N(r.RamPct, "F0"),
        N(r.GameCpu, "F0"), N(r.GameRamMb, "F0"), N(r.GameVramGb, "F2"), r.Responding ? (_csvEn ? "yes" : "ja") : (_csvEn ? "no" : "nein"), Word(r.Limit, _csvEn),
        N(r.Dpc), N(r.DpcMaxCore), N(r.Interrupt),
        string.Join(", ", r.ProcCpu.Where(p => p.Value >= 0.3).OrderByDescending(p => p.Value).Take(6).Select(p => $"{p.Key} {N(p.Value)}")));
    }

    public double AvgFps => _fpsN > 0 ? _fpsSum / _fpsN : double.NaN;
    public TimeSpan Duration => (End == default ? DateTime.Now : End) - Start;

    public void MarkEnded()
    {
        End = DateTime.Now;
        WasHungAtEnd = NotRespondingFor.TotalSeconds >= 3;
    }

    // ---------------- Absturzprüfung ----------------

    public sealed class CrashInfo
    {
        public bool IsCrash;
        public string Reason;
        public string ReportPath;
        public string SessionReportPath;
    }

    static readonly Dictionary<uint, (string De, string En)> KnownCodes = new()
    {
        [0xC0000005] = ("Zugriffsverletzung (Speicherzugriff auf ungültige Adresse)", "Access violation (memory access to an invalid address)"),
        [0xC0000409] = ("Pufferüberlauf / absichtlicher Abbruch durch das Programm (Stack Buffer Overrun)", "Buffer overrun / deliberate abort by the program (stack buffer overrun)"),
        [0xC0000374] = ("Heap beschädigt", "Heap corrupted"),
        [0xC00000FD] = ("Stapelüberlauf (Stack Overflow)", "Stack overflow"),
        [0xC0000094] = ("Division durch null", "Division by zero"),
        [0xC000001D] = ("Ungültiger Prozessorbefehl", "Illegal processor instruction"),
        [0xC0000135] = ("Benötigte DLL nicht gefunden", "Required DLL not found"),
        [0xC0000142] = ("DLL-Initialisierung fehlgeschlagen", "DLL initialization failed"),
        [0xC0000417] = ("Ungültiger Parameter an die C-Laufzeitbibliothek", "Invalid parameter passed to the C runtime library"),
        [0xE06D7363] = ("Nicht abgefangene C++-Ausnahme", "Unhandled C++ exception"),
        [0x887A0005] = ("Grafikkarte entfernt / Treiber zurückgesetzt (DXGI_ERROR_DEVICE_REMOVED)", "Graphics card removed / driver reset (DXGI_ERROR_DEVICE_REMOVED)"),
        [0x887A0006] = ("Grafikkarte hängt (DXGI_ERROR_DEVICE_HUNG)", "Graphics card hung (DXGI_ERROR_DEVICE_HUNG)"),
        [0x887A0007] = ("Grafikkarte zurückgesetzt (DXGI_ERROR_DEVICE_RESET)", "Graphics card reset (DXGI_ERROR_DEVICE_RESET)"),
        [0xCFFFFFFF] = ("Programm wurde über den Task-Manager oder als „reagiert nicht“ beendet", "Program was ended through Task Manager or as “not responding”"),
    };

    static readonly (string File, string De, string En)[] KnownHooks =
    {
        ("overlay.dll", "Ubisoft-Connect-Overlay", "Ubisoft Connect overlay"),
        ("overlay64.dll", "Ubisoft-Connect-Overlay", "Ubisoft Connect overlay"),
        ("gameoverlayrenderer.dll", "Steam-Overlay", "Steam overlay"),
        ("gameoverlayrenderer64.dll", "Steam-Overlay", "Steam overlay"),
        ("rtsshooks.dll", "RivaTuner Statistics Server", "RivaTuner Statistics Server"),
        ("rtsshooks64.dll", "RivaTuner Statistics Server", "RivaTuner Statistics Server"),
        ("discordhook.dll", "Discord-Overlay", "Discord overlay"),
        ("discordhook64.dll", "Discord-Overlay", "Discord overlay"),
        ("graphics-hook32.dll", "OBS-Spielaufnahme", "OBS game capture"),
        ("graphics-hook64.dll", "OBS-Spielaufnahme", "OBS game capture"),
        ("eosoverlayrenderer-win32-shipping.dll", "Epic-Overlay", "Epic overlay"),
        ("eosoverlayrenderer-win64-shipping.dll", "Epic-Overlay", "Epic overlay"),
        ("nvspcap.dll", "NVIDIA-Aufnahme/Overlay", "NVIDIA recording/overlay"),
        ("nvspcap64.dll", "NVIDIA-Aufnahme/Overlay", "NVIDIA recording/overlay"),
        ("igo32.dll", "EA-App-Overlay", "EA app overlay"),
        ("igo64.dll", "EA-App-Overlay", "EA app overlay"),
        ("reshade.dll", "ReShade", "ReShade"),
        ("reshade32.dll", "ReShade", "ReShade"),
        ("reshade64.dll", "ReShade", "ReShade"),
        ("medal-hook64.dll", "Medal-Aufnahme", "Medal recording"),
    };

    static bool IsSystemModule(string path)
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return path.StartsWith(win, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Wartet kurz auf die Windows-Fehlerberichte, entscheidet ob es ein Absturz war und schreibt ggf. den Bericht.</summary>
    public CrashInfo CheckCrash(int? exitCode)
    {
        var info = new CrashInfo();
        string pidHex = Pid.ToString("X");
        string event1000 = null, event1002 = null, wer1001 = null;
        try
        {
            var since = Start.AddSeconds(-5).ToUniversalTime().ToString("o");
            var q = new EventLogQuery("Application", PathType.LogName,
                $"*[System[(EventID=1000 or EventID=1001 or EventID=1002) and TimeCreated[@SystemTime>='{since}']]]");
            using var reader = new EventLogReader(q);
            var events = new List<(int id, string msg)>();
            for (EventRecord e = reader.ReadEvent(); e != null; e = reader.ReadEvent())
            {
                using (e)
                {
                    string msg;
                    try { msg = e.FormatDescription(); } catch { msg = null; }
                    msg ??= string.Join(" | ", e.Properties.Select(p => p.Value?.ToString()));
                    events.Add((e.Id, msg));
                }
            }
            // Ereignis 1000 nennt die PID als "0x0x1398", Ereignis 1002 als "1398" (beides hexadezimal)
            bool Mine(string m) => m.Contains(ExeName, StringComparison.OrdinalIgnoreCase)
                                   && System.Text.RegularExpressions.Regex.IsMatch(m, $@"(?i)(?<![0-9a-f]){pidHex}(?![0-9a-f])");
            event1000 = events.LastOrDefault(e => e.id == 1000 && Mine(e.msg)).msg;
            event1002 = events.LastOrDefault(e => e.id == 1002 && Mine(e.msg)).msg;
            if (event1000 != null)
            {
                // passenden Windows-Fehlerbericht (1001) über die Berichtskennung finden
                var m = System.Text.RegularExpressions.Regex.Match(event1000, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                if (m.Success) wer1001 = events.LastOrDefault(e => e.id == 1001 && e.msg.Contains(m.Value, StringComparison.OrdinalIgnoreCase)).msg;
            }
        }
        catch (Exception ex) { Notes.Add(T("Ereignisprotokoll nicht lesbar: ", "Cannot read event log: ") + ex.Message); }

        uint? code = exitCode.HasValue ? unchecked((uint)exitCode.Value) : null;
        bool badCode = code.HasValue && code.Value >= 0xC0000000 && code.Value != 0xC000013A;
        if (event1000 != null) { info.IsCrash = true; info.Reason = T("Absturz (Windows-Fehlerbericht)", "Crash (Windows error report)"); }
        else if (event1002 != null) { info.IsCrash = true; info.Reason = T("Hänger – Programm reagierte nicht mehr", "Hang – program stopped responding"); }
        else if (badCode) { info.IsCrash = true; info.Reason = T("Absturz (Fehlercode ", "Crash (error code ") + Hex(code.Value) + ")"; }
        else if (WasHungAtEnd) { info.IsCrash = true; info.Reason = T("Hänger – reagierte vor dem Beenden nicht mehr", "Hang – not responding before it closed"); }

        if (info.IsCrash)
            info.ReportPath = WriteReport(info.Reason, code, event1000, event1002, wer1001);
        try { info.SessionReportPath = WriteSessionReport(info, code); }
        catch (Exception ex) { Paths.LogError(T("Sitzungsbericht", "Session report"), ex); }
        WriteSummary(info, code);
        return info;
    }

    // ---------------- Sitzungsbericht (für Grafikeinstellungen) ----------------

    static double Pctl(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? double.NaN : sorted[Math.Clamp((int)Math.Round(p * (sorted.Count - 1)), 0, sorted.Count - 1)];

    static string Avg(IEnumerable<double> v, string f = "F0")
    {
        var l = v.Where(x => !double.IsNaN(x)).ToList();
        return l.Count == 0 ? "–" : l.Average().ToString(f, Cul);
    }

    static string Max(IEnumerable<double> v, string f = "F0")
    {
        var l = v.Where(x => !double.IsNaN(x)).ToList();
        return l.Count == 0 ? "–" : l.Max().ToString(f, Cul);
    }

    string WriteSessionReport(CrashInfo info, uint? code)
    {
        // Die ersten 20 Sekunden (Laden) nicht bewerten, wenn genug Daten da sind
        var rows = _all.Count > 60 ? _all.Where(r => (r.Time - Start).TotalSeconds >= 20).ToList() : _all.ToList();
        var fpsRows = rows.Where(r => !double.IsNaN(r.Fps) && r.Fps > 0).ToList();
        var sb = new StringBuilder();
        string line = new('-', 60);

        sb.AppendLine(T("GAMESMONITOR – SITZUNGSBERICHT", "GAMESMONITOR – SESSION REPORT"));
        sb.AppendLine(new string('=', 60));
        sb.AppendLine(T($"Spiel:       {DisplayName}", $"Game:        {DisplayName}"));
        sb.AppendLine(T($"Programm:    {ExePath}", $"Program:     {ExePath}"));
        sb.AppendLine(T($"Zeitraum:    {DateTimeText(Start)} – {End:HH:mm:ss} ({FormatDuration(Duration)})", $"Period:      {DateTimeText(Start)} – {End:HH:mm:ss} ({FormatDuration(Duration)})"));
        sb.AppendLine(T($"Ende:        {(info.IsCrash ? info.Reason + " → " + info.ReportPath : "normal" + (code.HasValue ? $" (Exit-Code {Hex(code.Value)})" : ""))}", $"End:         {(info.IsCrash ? info.Reason + " → " + info.ReportPath : "normal" + (code.HasValue ? $" (exit code {Hex(code.Value)})" : ""))}"));
        foreach (var w in WindowModes) sb.AppendLine(T($"Anzeige:     {w}", $"Display:     {w}"));
        sb.AppendLine();

        sb.AppendLine(T("BILDRATE", "FRAME RATE"));
        sb.AppendLine(line);
        if (fpsRows.Count == 0)
            sb.AppendLine(T("Keine FPS-Daten (Gamesmonitor lief ohne Administratorrechte oder das Spiel gibt keine erkennbaren Bilder aus).", "No FPS data (Gamesmonitor ran without administrator rights or the game shows no detectable frames)."));
        else
        {
            var fps = fpsRows.Select(r => r.Fps).OrderBy(x => x).ToList();
            var lows = fpsRows.Where(r => !double.IsNaN(r.Low1)).Select(r => r.Low1).OrderBy(x => x).ToList();
            int stut = rows.Sum(r => r.Stutters);
            double minutes = Math.Max(rows.Count / 60.0, 1 / 60.0);
            var worstFrame = rows.Where(r => !double.IsNaN(r.MaxFrameMs)).OrderByDescending(r => r.MaxFrameMs).FirstOrDefault();
            sb.AppendLine(T($"Durchschnitt:                 {fps.Average().ToString("F1", Cul)} FPS", $"Average:                      {fps.Average().ToString("F1", Cul)} FPS"));
            sb.AppendLine(T($"Median:                       {Pctl(fps, 0.5).ToString("F0", Cul)} FPS", $"Median:                       {Pctl(fps, 0.5).ToString("F0", Cul)} FPS"));
            sb.AppendLine(T($"Schlechteste 5 % der Sekunden: {Pctl(fps, 0.05).ToString("F0", Cul)} FPS oder weniger", $"Worst 5% of seconds:          {Pctl(fps, 0.05).ToString("F0", Cul)} FPS or less"));
            sb.AppendLine(T($"1% Low (Median / schlechtester Wert): {Pctl(lows, 0.5).ToString("F0", Cul)} / {(lows.Count > 0 ? lows[0].ToString("F0", Cul) : "–")} FPS", $"1% low (median / worst):      {Pctl(lows, 0.5).ToString("F0", Cul)} / {(lows.Count > 0 ? lows[0].ToString("F0", Cul) : "–")} FPS"));
            sb.AppendLine(T($"Ø Bildzeit:                   {Avg(fpsRows.Select(r => r.FrameMs), "F1")} ms", $"Avg frame time:               {Avg(fpsRows.Select(r => r.FrameMs), "F1")} ms"));
            sb.AppendLine(T($"Ruckler:                      {stut} gesamt, {(stut / minutes).ToString("F1", Cul)} pro Minute", $"Stutters:                     {stut} total, {(stut / minutes).ToString("F1", Cul)} per minute"));
            if (worstFrame != null)
                sb.AppendLine(T($"Längstes Einzelbild:          {worstFrame.MaxFrameMs.ToString("F0", Cul)} ms um {worstFrame.Time:HH:mm:ss}", $"Longest single frame:         {worstFrame.MaxFrameMs.ToString("F0", Cul)} ms at {worstFrame.Time:HH:mm:ss}"));
        }
        sb.AppendLine();

        sb.AppendLine(T("AUSLASTUNG                       Ø        Maximum", "USAGE                             Avg      Max"));
        sb.AppendLine(line);
        void L(string name, IEnumerable<double> v, string unit, string f = "F0") =>
            sb.AppendLine($"{name,-28} {Avg(v, f),8} {Max(v, f),8}  {unit}");
        L(T("CPU gesamt", "CPU total"), rows.Select(r => r.Cpu), "%");
        L(T("CPU stärkster Kern", "CPU busiest core"), rows.Select(r => r.CpuMaxCore), "%");
        L("GPU", rows.Select(r => r.Gpu), "%");
        L(T("GPU-Temperatur", "GPU temperature"), rows.Select(r => r.GpuTemp), "°C");
        L(T("GPU-Takt", "GPU clock"), rows.Select(r => r.GpuClock), "MHz");
        L(T("GPU-Leistung", "GPU power"), rows.Select(r => r.GpuPowerW), "W");
        L(T("VRAM gesamt belegt", "VRAM used in total"), rows.Select(r => r.VramGb), "GB", "F1");
        L(T("VRAM gesamt belegt", "VRAM used in total"), rows.Select(r => r.VramPct), "%");
        L(T("VRAM durch das Spiel", "VRAM used by the game"), rows.Select(r => r.GameVramGb), "GB", "F1");
        L(T("Arbeitsspeicher belegt", "Memory used"), rows.Select(r => r.RamGb), "GB", "F1");
        L(T("Arbeitsspeicher belegt", "Memory used"), rows.Select(r => r.RamPct), "%");
        L(T("RAM durch das Spiel", "Memory used by the game"), rows.Select(r => r.GameRamMb / 1024.0), "GB", "F1");
        L(T("CPU durch das Spiel", "CPU used by the game"), rows.Select(r => r.GameCpu), "%");
        L(T($"Laufwerk {(Drive != null ? Drive + ":" : "")} Auslastung", $"Drive {(Drive != null ? Drive + ":" : "")} usage"), rows.Select(r => r.DiskBusy), "%");
        L(T($"Laufwerk {(Drive != null ? Drive + ":" : "")} Durchsatz", $"Drive {(Drive != null ? Drive + ":" : "")} throughput"), rows.Select(r => r.DiskMBps), "MB/s", "F1");
        var throttled = rows.Where(r => !string.IsNullOrEmpty(r.Throttle)).ToList();
        if (rows.Count > 0 && throttled.Count > 0)
            foreach (var g in throttled.SelectMany(r => r.Throttle.Split('+')).GroupBy(x => x))
                sb.AppendLine(T($"GPU drosselte wegen {g.Key}: {(g.Count() * 100.0 / rows.Count).ToString("F0", Cul)} % der Zeit", $"GPU throttled due to {Word(g.Key)}: {(g.Count() * 100.0 / rows.Count).ToString("F0", Cul)}% of the time"));
        sb.AppendLine();

        AppendCpuByProgram(sb, rows, line);

        var shares = new Dictionary<string, double>();
        if (fpsRows.Count > 0)
        {
            sb.AppendLine(T("WAS HAT DIE BILDRATE BEGRENZT (Anteil der Spielzeit)", "WHAT LIMITED THE FRAME RATE (share of playtime)"));
            sb.AppendLine(line);
            foreach (var g in fpsRows.GroupBy(r => r.Limit).OrderByDescending(g => g.Count()))
            {
                double share = g.Count() * 100.0 / fpsRows.Count;
                shares[g.Key] = share;
                string what = g.Key switch
                {
                    "GPU" => T("Grafikkarte voll ausgelastet (≥ 95 %)", "Graphics card fully used (≥ 95%)"),
                    "CPU" => T("Prozessor (ein Kern ≥ 90 %, Grafikkarte < 85 %)", "Processor (one core ≥ 90%, graphics card < 85%)"),
                    "VRAM" => T("Grafikspeicher voll (≥ 95 %)", "Video memory full (≥ 95%)"),
                    "Begrenzt" => T("Nichts ausgelastet → FPS-Limit, VSync oder Spiel-Engine", "Nothing fully used → FPS cap, VSync or game engine"),
                    _ => T("Gemischt / nicht eindeutig", "Mixed / unclear")
                };
                sb.AppendLine($"{share.ToString("F0", Cul),4} %  {what}");
            }
            sb.AppendLine();
        }

        sb.AppendLine(T("EINSCHÄTZUNG UND TIPPS", "ASSESSMENT AND TIPS"));
        sb.AppendLine(line);
        foreach (var tip in Tips(rows, fpsRows, shares)) sb.AppendLine("• " + tip);
        sb.AppendLine();

        sb.AppendLine(T("WARNUNGEN WÄHREND DER SITZUNG", "WARNINGS DURING THE SESSION"));
        sb.AppendLine(line);
        if (WarningLog.Count == 0) sb.AppendLine(T("Keine.", "None."));
        else
        {
            foreach (var w in WarningLog.Take(60)) sb.AppendLine(w);
            if (WarningLog.Count > 60) sb.AppendLine(T($"… und {WarningLog.Count - 60} weitere (siehe Messprotokoll, Zeilen mit #).", $"… and {WarningLog.Count - 60} more (see the measurement log, lines starting with #)."));
        }
        sb.AppendLine();

        sb.AppendLine(T("VERLAUF PRO MINUTE", "MINUTE BY MINUTE"));
        sb.AppendLine(line);
        sb.AppendLine(T("Minute  Uhrzeit  ØFPS  min1%Low  Ruckler  GPU%  Kern%  VRAM%  GPU°C  Disk%  meist begrenzt durch", "Minute  Time    avgFPS min1%Low  Stutter  GPU%  Core%  VRAM%  GPU°C  Disk%  mostly limited by"));
        foreach (var m in _all.GroupBy(r => (int)((r.Time - Start).TotalSeconds / 60)))
        {
            var mr = m.ToList();
            var mf = mr.Where(r => !double.IsNaN(r.Fps) && r.Fps > 0).ToList();
            string lim = mf.Count > 0 ? mf.GroupBy(r => r.Limit).OrderByDescending(g => g.Count()).First().Key : "";
            string minLow = mf.Any(r => !double.IsNaN(r.Low1)) ? mf.Where(r => !double.IsNaN(r.Low1)).Min(r => r.Low1).ToString("F0", Cul) : "–";
            sb.AppendLine($"{m.Key + 1,6}  {mr[0].Time:HH:mm}   {Avg(mf.Select(r => r.Fps)),5}  {minLow,8}  {mr.Sum(r => r.Stutters),7}  {Avg(mr.Select(r => r.Gpu)),4}  {Avg(mr.Select(r => r.CpuMaxCore)),5}  {Avg(mr.Select(r => r.VramPct)),5}  {Avg(mr.Select(r => r.GpuTemp)),5}  {Avg(mr.Select(r => r.DiskBusy)),5}  {Word(lim)}");
        }
        sb.AppendLine();
        sb.AppendLine("SYSTEM");
        sb.AppendLine(line);
        sb.AppendLine(SystemInfo.Text);
        sb.AppendLine(T($"Sekundengenaues Messprotokoll: {CsvPath}", $"Per-second measurement log: {CsvPath}"));

        string path = Path.ChangeExtension(CsvPath, null) + T("_bericht.txt", "_report.txt");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    /// <summary>Ab dieser Bildzeit gilt eine Sekunde als Sekunde mit Hänger.</summary>
    const double HitchMs = 80;

    /// <summary>Wer die CPU belegt hat, getrennt nach Sekunden mit und ohne Hänger.</summary>
    static void AppendCpuByProgram(StringBuilder sb, List<Row> rows, string line)
    {
        var data = rows.Where(r => r.ProcCpu.Count > 0).ToList();
        if (data.Count == 0) return;
        var hitch = data.Where(r => r.MaxFrameMs >= HitchMs).ToList();
        var calm = data.Where(r => !(r.MaxFrameMs >= HitchMs)).ToList();

        sb.AppendLine(T("WER HAT DIE CPU BELEGT (in % der gesamten CPU)", "WHAT USED THE CPU (in % of the whole CPU)"));
        sb.AppendLine(line);
        sb.AppendLine(T($"Sekunden mit Hänger (ein Bild ≥ {HitchMs:F0} ms): {hitch.Count} von {data.Count}", $"Seconds with a hitch (one frame ≥ {HitchMs:F0} ms): {hitch.Count} of {data.Count}"));
        sb.AppendLine(T($"{"Programm",-32} {"Ø",7} {"mit",7} {"ohne",7} {"Max.",7}", $"{"Program",-32} {"Avg",7} {"with",7} {"w/o",7} {"Max",7}"));
        void P(string name, Func<Row, double> f) =>
            sb.AppendLine($"{(name.Length > 32 ? name[..32] : name),-32} {Avg(data.Select(f), "F1"),7} {Avg(hitch.Select(f), "F1"),7} {Avg(calm.Select(f), "F1"),7} {Max(data.Select(f), "F1"),7}");
        // Die im Schnitt größten Verbraucher und dazu die, die bei Hängern am stärksten zulegen
        var names = data.SelectMany(r => r.ProcCpu.Keys).Distinct().ToList();
        double Mean(List<Row> l, string n) => l.Count == 0 ? 0 : l.Average(r => r.ProcCpu.GetValueOrDefault(n));
        var top = names.OrderByDescending(n => Mean(data, n)).Take(8);
        var rising = names.Where(n => Mean(hitch, n) - Mean(calm, n) >= 0.1).OrderByDescending(n => Mean(hitch, n) - Mean(calm, n)).Take(4);
        foreach (var n in top.Union(rising).ToList()) P(n, r => r.ProcCpu.GetValueOrDefault(n));
        P(T("Alle Programme zusammen", "All programs together"), r => r.ProcCpu.Values.Sum());
        P(T("CPU gesamt", "CPU total"), r => r.Cpu);
        P(T("Treiber (DPC)", "Drivers (DPC)"), r => r.Dpc);
        P(T("Treiber (DPC), stärkster Kern", "Drivers (DPC), busiest core"), r => r.DpcMaxCore);
        P("Interrupts", r => r.Interrupt);
        sb.AppendLine();
    }

    static List<string> Tips(List<Row> rows, List<Row> fpsRows, Dictionary<string, double> shares)
    {
        var tips = new List<string>();
        double S(string k) => shares.GetValueOrDefault(k);
        if (fpsRows.Count == 0)
        {
            tips.Add(T("Ohne FPS-Daten ist keine Bewertung der Grafikeinstellungen möglich. Gamesmonitor über die Desktop-Verknüpfung starten (Administratorrechte).", "Without FPS data the graphics settings cannot be assessed. Start Gamesmonitor with the desktop shortcut (administrator rights)."));
            return tips;
        }
        double avgFps = fpsRows.Average(r => r.Fps);

        if (S("GPU") >= 50)
            tips.Add(T($"Die Grafikkarte ist {S("GPU"):F0} % der Zeit voll ausgelastet – sie bestimmt die FPS. Für mehr FPS wirken am stärksten: Upscaling (DLSS/FSR) bzw. Auflösung, Raytracing, Schatten, Umgebungsverdeckung, Kantenglättung, volumetrische Effekte. Jede höhere Einstellung kostet hier direkt FPS.", $"The graphics card is fully used {S("GPU"):F0}% of the time – it determines the FPS. These help most: upscaling (DLSS/FSR) or resolution, ray tracing, shadows, ambient occlusion, anti-aliasing, volumetric effects. Every higher setting directly costs FPS here."));
        if (S("CPU") >= 30)
            tips.Add(T($"Der Prozessor bremst {S("CPU"):F0} % der Zeit (ein Kern am Limit, Grafikkarte nicht ausgelastet). Grafikeinstellungen kannst du hier erhöhen, fast ohne FPS zu verlieren. Mehr FPS bringen nur CPU-lastige Optionen: Sichtweite/Detaildistanz, Menschen- und Verkehrsdichte, Physik, Schattendistanz – oder Frame Generation.", $"The processor holds things back {S("CPU"):F0}% of the time (one core at its limit, graphics card not fully used). You can raise graphics settings here with almost no FPS loss. Only CPU-heavy options bring more FPS: view/detail distance, crowd and traffic density, physics, shadow distance – or frame generation."));
        if (S("Begrenzt") >= 50)
        {
            string cap = "";
            foreach (int c in new[] { 30, 60, 75, 90, 120, 144, 165 })
                if (Math.Abs(avgFps - c) <= Math.Max(2, c * 0.03)) cap = T($" Die Bildrate liegt bei etwa {c} – das passt zu einer Begrenzung auf {c} FPS (VSync oder FPS-Limit).", $" The frame rate is around {c}, which fits a cap at {c} FPS (VSync or FPS limit).");
            tips.Add(T($"In {S("Begrenzt"):F0} % der Zeit war weder Grafikkarte noch Prozessor ausgelastet – die Bildrate wird begrenzt.{cap} Du hast Reserven: Grafikeinstellungen können höher, ohne dass die FPS sinken.", $"Neither graphics card nor processor was fully used {S("Begrenzt"):F0}% of the time – the frame rate is being capped.{cap} You have headroom: graphics settings can go up without lowering the FPS."));
        }

        double vramMax = rows.Where(r => !double.IsNaN(r.VramPct)).Select(r => r.VramPct).DefaultIfEmpty(double.NaN).Max();
        if (!double.IsNaN(vramMax) && vramMax >= 90)
            tips.Add(T($"Der Grafikspeicher war mit bis zu {vramMax:F0} % fast voll. Texturqualität eine Stufe senken; volles VRAM führt zu Nachladerucklern und Einbrüchen.", $"Video memory was almost full at up to {vramMax:F0}%. Lower texture quality by one step; full VRAM causes loading stutter and FPS drops."));
        else if (!double.IsNaN(vramMax) && vramMax < 60 && S("GPU") < 50)
            tips.Add(T($"Der Grafikspeicher war höchstens zu {vramMax:F0} % belegt – Texturen können ohne Risiko auf die höchste Stufe.", $"Video memory was {vramMax:F0}% used at most – textures can go to the highest setting without risk."));

        double minutes = Math.Max(rows.Count / 60.0, 1 / 60.0);
        int stut = rows.Sum(r => r.Stutters);
        if (stut / minutes >= 5)
        {
            var sr = rows.Where(r => r.Stutters > 0).ToList();
            double diskInStutter = sr.Average(r => r.DiskBusy), diskAll = rows.Average(r => r.DiskBusy);
            double vramInStutter = sr.Where(r => !double.IsNaN(r.VramPct)).Select(r => r.VramPct).DefaultIfEmpty(0).Average();
            string cause = diskInStutter >= 50 && diskInStutter > diskAll * 1.5
                ? T("Viele Ruckler fallen mit hoher Laufwerkslast zusammen – Nachladeruckler beim Streaming. Das Spiel auf eine schnellere SSD (NVMe) zu legen hilft.", "Many stutters coincide with high drive load – loading stutter while streaming. Moving the game to a faster SSD (NVMe) helps.")
                : vramInStutter >= 90
                    ? T("Die Ruckler treten bei fast vollem Grafikspeicher auf – Texturqualität senken.", "The stutters occur while video memory is almost full – lower the texture quality.")
                    : sr.Count(r => r.CpuMaxCore >= 90) > sr.Count / 2
                        ? T("Die Ruckler treten auf, wenn ein Prozessorkern am Limit ist – CPU-lastige Einstellungen senken oder ein FPS-Limit etwas unter dem Durchschnitt setzen.", "The stutters occur when a processor core is at its limit – lower CPU-heavy settings or set an FPS cap slightly below the average.")
                        : T("Keine klare Ursache bei Laufwerk, VRAM oder Prozessor – häufig ist das Shader-Kompilierung (wird bei weiteren Starts besser) oder ein Hintergrundprogramm/Overlay.", "No clear cause in drive, VRAM or processor – often this is shader compilation (improves with further starts) or a background program/overlay.");
            tips.Add(T($"Spürbare Ruckler: {(stut / minutes).ToString("F1", Cul)} pro Minute. {cause}", $"Noticeable stutter: {(stut / minutes).ToString("F1", Cul)} per minute. {cause}"));
        }

        var lows = fpsRows.Where(r => !double.IsNaN(r.Low1)).Select(r => r.Low1).OrderBy(x => x).ToList();
        if (lows.Count > 0)
        {
            double medLow = Pctl(lows, 0.5);
            if (medLow < avgFps * 0.5)
                tips.Add(T($"Einzelne lange Hänger: Das 1% Low liegt typischerweise bei nur {medLow:F0} FPS (Durchschnitt {avgFps:F0}). Das sind Standbilder, keine zu niedrige Bildrate. Welche Programme oder Treiber dabei auffallen, steht unter „Wer hat die CPU belegt“.", $"Single long hitches: the 1% low is typically only {medLow:F0} FPS (average {avgFps:F0}). These are freezes, not a frame rate that is too low. See “What used the CPU” for programs or drivers that stand out."));
        }

        double tempMax = rows.Where(r => !double.IsNaN(r.GpuTemp)).Select(r => r.GpuTemp).DefaultIfEmpty(double.NaN).Max();
        double thermalShare = rows.Count(r => r.Throttle.Contains("Temperatur")) * 100.0 / Math.Max(1, rows.Count);
        if (thermalShare >= 5 || (!double.IsNaN(tempMax) && tempMax >= 84))
            tips.Add(T($"Die Grafikkarte wurde bis {tempMax:F0} °C warm und drosselte {thermalShare:F0} % der Zeit wegen Temperatur – Gehäuselüftung/Lüfterkurve prüfen.", $"The graphics card reached {tempMax:F0} °C and throttled {thermalShare:F0}% of the time due to temperature – check case airflow/fan curve."));

        double ramMax = rows.Where(r => !double.IsNaN(r.RamPct)).Select(r => r.RamPct).DefaultIfEmpty(double.NaN).Max();
        if (!double.IsNaN(ramMax) && ramMax >= 90)
            tips.Add(T($"Der Arbeitsspeicher war zu bis zu {ramMax:F0} % belegt – Hintergrundprogramme (Browser!) vor dem Spielen schließen.", $"Memory was up to {ramMax:F0}% used – close background programs (browsers!) before playing."));

        if (tips.Count == 0)
            tips.Add(T("Keine Auffälligkeiten: ausgeglichene Auslastung ohne klaren Engpass.", "Nothing unusual: balanced usage without a clear bottleneck."));
        return tips;
    }

    static string Hex(uint c) => "0x" + c.ToString("X8");

    string WriteReport(string reason, uint? code, string ev1000, string ev1002, string wer)
    {
        var sb = new StringBuilder();
        sb.AppendLine(T("GAMESMONITOR – ABSTURZBERICHT", "GAMESMONITOR – CRASH REPORT"));
        sb.AppendLine(new string('=', 60));
        sb.AppendLine(T($"Spiel:           {DisplayName}", $"Game:            {DisplayName}"));
        sb.AppendLine(T($"Programm:        {ExeName}.exe (PID {Pid})", $"Program:         {ExeName}.exe (PID {Pid})"));
        sb.AppendLine(T($"Pfad:            {ExePath}", $"Path:            {ExePath}"));
        sb.AppendLine(T($"Gestartet:       {DateTimeText(Start)} (erkannt)", $"Started:         {DateTimeText(Start)} (detected)"));
        sb.AppendLine(T($"Beendet:         {DateTimeText(End)}", $"Closed:          {DateTimeText(End)}"));
        sb.AppendLine(T($"Spieldauer:      {FormatDuration(Duration)}", $"Playtime:        {FormatDuration(Duration)}"));
        sb.AppendLine(T($"Ergebnis:        {reason}", $"Result:          {reason}"));
        if (code.HasValue)
        {
            string meaning = KnownCodes.TryGetValue(code.Value, out var m) ? " – " + T(m.De, m.En) : "";
            sb.AppendLine(T($"Exit-Code:       {Hex(code.Value)}{meaning}", $"Exit code:       {Hex(code.Value)}{meaning}"));
        }
        else sb.AppendLine(T("Exit-Code:       nicht lesbar", "Exit code:       not readable"));
        sb.AppendLine();

        if (ev1000 != null)
        {
            sb.AppendLine(T("WINDOWS-FEHLERMELDUNG (Ereignis 1000)", "WINDOWS ERROR MESSAGE (event 1000)"));
            sb.AppendLine(new string('-', 60));
            sb.AppendLine(ev1000.Trim());
            var mc = System.Text.RegularExpressions.Regex.Match(ev1000, @"0x([0-9a-fA-F]{8})");
            if (mc.Success && uint.TryParse(mc.Groups[1].Value, NumberStyles.HexNumber, null, out var ec) && KnownCodes.TryGetValue(ec, out var em))
                sb.AppendLine(T($"→ Bedeutung des Ausnahmecodes: {T(em.De, em.En)}", $"→ Meaning of the exception code: {T(em.De, em.En)}"));
            sb.AppendLine();
        }
        if (ev1002 != null)
        {
            sb.AppendLine(T("WINDOWS-HÄNGERMELDUNG (Ereignis 1002)", "WINDOWS HANG MESSAGE (event 1002)"));
            sb.AppendLine(new string('-', 60));
            sb.AppendLine(ev1002.Trim());
            sb.AppendLine();
        }
        if (wer != null)
        {
            sb.AppendLine(T("WINDOWS-FEHLERBERICHT (Ereignis 1001)", "WINDOWS ERROR REPORT (event 1001)"));
            sb.AppendLine(new string('-', 60));
            sb.AppendLine(wer.Trim());
            sb.AppendLine();
        }

        sb.AppendLine(T("EINGEHÄNGTE FREMDPROGRAMME (Overlays, Aufnahme, Mods)", "INJECTED THIRD-PARTY PROGRAMS (overlays, recording, mods)"));
        sb.AppendLine(new string('-', 60));
        if (_modules.Count == 0) sb.AppendLine(_modulesError ?? T("Module konnten nicht erfasst werden.", "Modules could not be read."));
        else
        {
            var hooks = _modules.Select(p => (p, f: Path.GetFileName(p).ToLowerInvariant()))
                .SelectMany(m => KnownHooks.Where(k => k.File == m.f).Select(k => $"{T(k.De, k.En)}: {m.p}"))
                .Distinct().ToList();
            string gameDir = Path.GetDirectoryName(ExePath) ?? "";
            foreach (var proxy in new[] { "dxgi.dll", "d3d9.dll", "d3d11.dll", "d3d12.dll", "dinput8.dll", "opengl32.dll", "winmm.dll", "version.dll" })
            {
                var hit = _modules.FirstOrDefault(p => Path.GetFileName(p).Equals(proxy, StringComparison.OrdinalIgnoreCase) && !IsSystemModule(p));
                if (hit != null) hooks.Add(T($"Ersatz-DLL im Spielordner (Mod/ReShade/Wrapper?): {hit}", $"Replacement DLL in the game folder (mod/ReShade/wrapper?): {hit}"));
            }
            sb.AppendLine(hooks.Count == 0 ? T("Keine bekannten Overlays oder Mods gefunden.", "No known overlays or mods found.") : string.Join(Environment.NewLine, hooks));
            sb.AppendLine();
            sb.AppendLine(T($"Alle nicht zu Windows gehörenden Module (Stand {_modulesAt:HH:mm:ss}):", $"All modules that are not part of Windows (as of {_modulesAt:HH:mm:ss}):"));
            foreach (var p in _modules.Where(p => !IsSystemModule(p)).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine("  " + p);
        }
        sb.AppendLine();

        sb.AppendLine(T("LETZTE 60 SEKUNDEN VOR DEM ENDE", "LAST 60 SECONDS BEFORE THE END"));
        sb.AppendLine(new string('-', 60));
        sb.AppendLine(T("Zeit      FPS 1%Low MaxMs Ruck CPU% Kern% GPU% GPU°C  Watt VRAM_GB VRAM% Disk% RAM% Spiel_RAM_MB Spiel_VRAM Reagiert Drosselung", "Time      FPS 1%Low MaxMs Stut CPU% Core% GPU% GPU°C  Watt VRAM_GB VRAM% Disk% RAM%  Game_RAM_MB  Game_VRAM Responds Throttling"));
        foreach (var r in _last60)
            sb.AppendLine($"{r.Time:HH:mm:ss} {N(r.Fps, "F0"),4} {N(r.Low1, "F0"),5} {N(r.MaxFrameMs, "F0"),5} {r.Stutters,4} {N(r.Cpu, "F0"),4} {N(r.CpuMaxCore, "F0"),5} {N(r.Gpu, "F0"),4} {N(r.GpuTemp, "F0"),5} {N(r.GpuPowerW, "F0"),5} {N(r.VramGb, "F2"),7} {N(r.VramPct, "F0"),5} {N(r.DiskBusy, "F0"),5} {N(r.RamPct, "F0"),4} {N(r.GameRamMb, "F0"),12} {N(r.GameVramGb, "F2"),10} {(r.Responding ? T("ja", "yes") : T("NEIN", "NO")),8} {WordList(r.Throttle, Loc.English)}");
        sb.AppendLine();
        if (WindowModes.Count > 0)
        {
            sb.AppendLine(T("ANZEIGE (Auflösung / Fenstermodus)", "DISPLAY (resolution / window mode)"));
            sb.AppendLine(new string('-', 60));
            foreach (var w in WindowModes) sb.AppendLine(w);
            sb.AppendLine();
        }

        if (WarningLog.Count > 0)
        {
            sb.AppendLine(T("WARNUNGEN WÄHREND DER SITZUNG (letzte 30)", "WARNINGS DURING THE SESSION (last 30)"));
            sb.AppendLine(new string('-', 60));
            foreach (var w in WarningLog.TakeLast(30)) sb.AppendLine(w);
            sb.AppendLine();
        }

        if (Notes.Count > 0)
        {
            sb.AppendLine(T("HINWEISE", "NOTES"));
            sb.AppendLine(new string('-', 60));
            foreach (var n in Notes) sb.AppendLine(n);
            sb.AppendLine();
        }

        sb.AppendLine("SYSTEM");
        sb.AppendLine(new string('-', 60));
        sb.AppendLine(SystemInfo.Text);
        sb.AppendLine(T($"Messprotokoll der Sitzung: {CsvPath}", $"Measurement log of the session: {CsvPath}"));

        string safe = string.Concat(ExeName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        string path = Path.Combine(Paths.Reports, $"{End:yyyy-MM-dd_HH-mm-ss}_{safe}.txt");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    void WriteSummary(CrashInfo info, uint? code)
    {
        try
        {
            string ende = info.IsCrash ? $"{info.Reason} → {Path.GetFileName(info.ReportPath)}" :
                code.HasValue ? T($"normal (Exit-Code {Hex(code.Value)})", $"normal (exit code {Hex(code.Value)})") : "normal";
            string line = $"{Start:yyyy-MM-dd HH:mm}–{End:HH:mm} | {DisplayName} ({ExeName}.exe) | {FormatDuration(Duration)} | " +
                          T($"Ø FPS {(double.IsNaN(AvgFps) ? "–" : N(AvgFps, "F0"))} | niedrigstes 1% Low {(_low1Min == double.MaxValue ? "–" : _low1Min.ToString("F0", Cul))} | ", $"avg FPS {(double.IsNaN(AvgFps) ? "–" : N(AvgFps, "F0"))} | lowest 1% low {(_low1Min == double.MaxValue ? "–" : _low1Min.ToString("F0", Cul))} | ") +
                          T($"Ø CPU {(_n > 0 ? (_cpuSum / _n).ToString("F0", Cul) : "–")} % | Ø GPU {(_n > 0 ? (_gpuSum / _n).ToString("F0", Cul) : "–")} % | Ende: {ende}", $"avg CPU {(_n > 0 ? (_cpuSum / _n).ToString("F0", Cul) : "–")}% | avg GPU {(_n > 0 ? (_gpuSum / _n).ToString("F0", Cul) : "–")}% | end: {ende}");
            File.AppendAllText(Path.Combine(Paths.Logs, "sitzungen.txt"), line + Environment.NewLine, new UTF8Encoding(true));
        }
        catch (Exception ex) { Paths.LogError(T("Zusammenfassung", "Summary"), ex); }
    }

    public static string FormatDuration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:D2} min" : $"{(int)t.TotalMinutes} min {t.Seconds:D2} s";

    // ---------------- Warnungen ----------------

    public readonly List<string> WarningLog = new();

    /// <summary>Eine neu aufgetretene Live-Warnung ins Messprotokoll und in die Berichte übernehmen.</summary>
    public void LogWarning(string text)
    {
        string line = $"{DateTime.Now:HH:mm:ss} {text}";
        if (WarningLog.Count < 500) WarningLog.Add(line);
        try { _csv?.WriteLine($"# {line}"); } catch { }
    }

    /// <summary>Fehlerkennung: Protokoll löschen, keine Berichte, kein Eintrag in sitzungen.txt.</summary>
    public void Discard()
    {
        Dispose();
        try { if (File.Exists(CsvPath)) File.Delete(CsvPath); } catch { }
    }

    public void Dispose()
    {
        try { _csv?.Dispose(); } catch { }
        _csv = null;
    }
}

internal static class SystemInfo
{
    static string _text;
    static bool _textEn;

    public static string Text
    {
        get
        {
            if (_text == null || _textEn != Loc.English) { _textEn = Loc.English; _text = Build(); }
            return _text;
        }
    }

    static string Build()
    {
        var sb = new StringBuilder();
        try
        {
            sb.AppendLine($"Windows:   {Environment.OSVersion.VersionString}");
            sb.AppendLine(T($"Prozessor: {Environment.ProcessorCount} logische Kerne", $"Processor: {Environment.ProcessorCount} logical cores"));
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("ProcessorNameString") is string cpu) sb.AppendLine($"           {cpu.Trim()}");
            // Nur tatsächlich vorhandene Grafikkarten (DXGI), Treiberdaten aus der Registry dazu
            var present = new List<string>();
            using (var f = Vortice.DXGI.DXGI.CreateDXGIFactory1<Vortice.DXGI.IDXGIFactory1>())
                for (uint i = 0; f.EnumAdapters1(i, out var a).Success; i++)
                    using (a)
                        if ((a.Description1.Flags & Vortice.DXGI.AdapterFlags.Software) == 0)
                            present.Add(a.Description1.Description);
            using var gpuKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in present.Distinct())
            {
                string drv = "";
                if (gpuKey != null)
                    foreach (var sub in gpuKey.GetSubKeyNames().Where(n => n.Length == 4))
                    {
                        using var g = gpuKey.OpenSubKey(sub);
                        if (g?.GetValue("DriverDesc") is string desc && desc == name)
                            drv = T($", Treiber {g.GetValue("DriverVersion")} vom {g.GetValue("DriverDate")}", $", driver {g.GetValue("DriverVersion")} from {g.GetValue("DriverDate")}");
                    }
                sb.AppendLine(T($"Grafik:    {name}{drv}", $"Graphics:  {name}{drv}"));
            }
        }
        catch { }
        return sb.ToString().TrimEnd();
    }
}
