using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Gamesmonitor;

public partial class OverlayWindow : Window
{
    const int HotkeyId = 0x5741;

    readonly Controller _c;
    readonly DispatcherTimer _timer;
    IntPtr _hwnd;
    bool _expanded;
    int _tick;
    DateTime _autoCollapseAt = DateTime.MaxValue;
    string _flash;
    DateTime _flashUntil;
    SettingsWindow _settingsWindow;

    internal OverlayWindow(Controller controller)
    {
        _c = controller;
        InitializeComponent();
        ApplyLook();
        _c.Changed += Refresh;

        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (s, e) =>
        {
            _c.Tick();
            if (++_tick % 5 == 0) Place(); // bleibt oben links auf Monitor 2 und im Vordergrund
        };
        _timer.Start();

        SourceInitialized += OnSourceInitialized;
        SizeChanged += (s, e) => Place();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) => Dispatcher.BeginInvoke(Place);
        Closed += (s, e) => { if (_hwnd != IntPtr.Zero) Native.UnregisterHotKey(_hwnd, HotkeyId); };
        Refresh();
    }

    internal void ApplyLook()
    {
        Opacity = Math.Clamp(_c.Settings.Opacity, 0.2, 1.0);
        double sc = Math.Clamp(_c.Settings.Scale, 0.75, 1.5);
        RootScale.ScaleX = RootScale.ScaleY = sc;
    }

    void OnSourceInitialized(object sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        // Klicks aktivieren das Fenster nicht -> das Spiel behält den Fokus und wird nicht minimiert
        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        Native.RegisterHotKey(_hwnd, HotkeyId, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 0x57); // Strg+Alt+W
        Place();
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            ToggleWhiteGuard();
            handled = true;
        }
        return IntPtr.Zero;
    }

    internal void ToggleWhiteGuard()
    {
        _c.Settings.WhiteGuard = !_c.Settings.WhiteGuard;
        _c.Settings.Save();
        _c.UpdateWhiteGuard();
        _flash = _c.Settings.WhiteGuard ? T("Weißschutz eingeschaltet", "White guard switched on") : T("Weißschutz ausgeschaltet", "White guard switched off");
        _flashUntil = DateTime.Now.AddSeconds(3);
        _settingsWindow?.SyncFromSettings();
        Refresh();
    }

    /// <summary>Oben links auf dem zweiten Monitor (sonst auf dem Hauptmonitor).</summary>
    void Place()
    {
        if (_hwnd == IntPtr.Zero) return;
        var mons = Native.GetMonitors();
        var target = mons.Where(m => !m.Primary).OrderBy(m => m.Bounds.Left).FirstOrDefault()
                     ?? mons.FirstOrDefault(m => m.Primary);
        if (target == null) return;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, target.Work.Left, target.Work.Top, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    internal Point SettingsAnchor()
    {
        // Rechts neben dem Overlay, in WPF-Einheiten
        var src = PresentationSource.FromVisual(this);
        var p = PointToScreen(new Point(ActualWidth, 0));
        return src?.CompositionTarget != null ? src.CompositionTarget.TransformFromDevice.Transform(p) : p;
    }

    // ---------------- Bedienung ----------------

    void Mini_Click(object sender, MouseButtonEventArgs e) => Expand();

    internal void Expand()
    {
        _expanded = true;
        if (_c.State is MonitorState.Idle or MonitorState.NotFound) _c.BeginSearch();
        else if (_c.State == MonitorState.Ended && !_c.CheckingCrash) _c.BeginSearch();
        Refresh();
    }

    void Collapse_Click(object sender, MouseButtonEventArgs e)
    {
        _expanded = false;
        _autoCollapseAt = DateTime.MaxValue;
        if (_c.State is MonitorState.Searching or MonitorState.NotFound) _c.Reset();
        else if (_c.State == MonitorState.Ended && !_c.CheckingCrash) _c.Reset();
        Refresh();
    }

    void Retry_Click(object sender, MouseButtonEventArgs e) => _c.BeginSearch();

    void Gear_Click(object sender, MouseButtonEventArgs e) => OpenSettings();

    internal void OpenSettings()
    {
        if (_settingsWindow != null) { _settingsWindow.Activate(); return; }
        _settingsWindow = new SettingsWindow(_c, this);
        _settingsWindow.Closed += (s, a) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    static string LimitText(string limit) => limit switch
    {
        "GPU" => T("Grafikkarte", "graphics card"),
        "CPU" => T("Prozessor", "processor"),
        "VRAM" => T("Grafikspeicher", "video memory"),
        "Begrenzt" => T("FPS-Limit/VSync", "FPS cap/VSync"),
        _ => Word(limit)
    };

    void Report_Click(object sender, MouseButtonEventArgs e)
    {
        var path = _c.LastCrash?.SessionReportPath;
        if (path != null && File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    void Crash_Click(object sender, MouseButtonEventArgs e)
    {
        var path = _c.LastCrash?.ReportPath;
        if (path != null && File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    // ---------------- Anzeige ----------------

    static string Pct(double v) => double.IsNaN(v) ? "–" : v.ToString("F0", Cul) + PctSign;
    static string Num(double v, string f = "F1") => double.IsNaN(v) ? "–" : v.ToString(f, Cul);

    void SetBar(Border bar, double pct)
    {
        double w = (bar.Parent as Border)?.ActualWidth ?? 0;
        if (w <= 0) w = 242;
        bar.Width = double.IsNaN(pct) ? 0 : Math.Clamp(pct, 0, 100) / 100.0 * w;
        bar.Background = (Brush)FindResource(pct >= 95 ? "Bad" : pct >= 85 ? "Warn" : "Ember");
    }

    static readonly Brush DefaultEdge = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0x7A, 0x3D));

    void RefreshWarnings()
    {
        var warns = _c.Warnings;
        bool any = warns.Count > 0;
        bool severe = warns.Any(w => w.Severe);
        Brush level = any ? (Brush)FindResource(severe ? "Bad" : "Warn") : null;

        // Zugeklappt: Punkt am Pfeil (grün = Spiel wird überwacht, gelb/rot = Warnung)
        MiniDot.Visibility = any || _c.State == MonitorState.Tracking ? Visibility.Visible : Visibility.Collapsed;
        MiniDot.Fill = level ?? (Brush)FindResource("Good");
        MiniDot.Width = MiniDot.Height = any ? 7 : 5;
        Mini.BorderBrush = level ?? DefaultEdge;
        PanelBox.BorderBrush = level ?? DefaultEdge;
        PanelBox.BorderThickness = any ? new Thickness(0, 0, 2, 2) : new Thickness(0, 0, 1, 1);

        WarnBox.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any) return;
        WarnBox.Background = (Brush)FindResource(severe ? "BadSoft" : "WarnSoft");
        WarnList.Children.Clear();
        foreach (var w in warns)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
            line.Children.Add(new TextBlock
            {
                Text = "\uE7BA", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10,
                Foreground = (Brush)FindResource(w.Severe ? "Bad" : "Warn"), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 6, 0)
            });
            line.Children.Add(new TextBlock
            {
                Text = w.Text, FontSize = 11, FontFamily = new FontFamily("Segoe UI Semibold"),
                Foreground = (Brush)FindResource(w.Severe ? "Bad" : "Warn")
            });
            WarnList.Children.Add(line);
        }
    }

    internal void Refresh()
    {
        var state = _c.State;
        RefreshWarnings();

        // Nach einem normalen Spielende nach 10 Sekunden von selbst zuklappen; bei Absturz offen lassen
        if (state == MonitorState.Ended && !_c.CheckingCrash && _c.LastCrash is { IsCrash: false })
        {
            if (_autoCollapseAt == DateTime.MaxValue) _autoCollapseAt = DateTime.Now.AddSeconds(10);
            if (DateTime.Now >= _autoCollapseAt)
            {
                _autoCollapseAt = DateTime.MaxValue;
                _expanded = false;
                _c.Reset();
                state = _c.State;
            }
        }
        else _autoCollapseAt = DateTime.MaxValue;

        Mini.Visibility = _expanded ? Visibility.Collapsed : Visibility.Visible;
        PanelBox.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        if (!_expanded) return;

        var s = _c.LastSample;
        var row = state == MonitorState.Tracking ? _c.LastRow : null;
        Retry.Visibility = state == MonitorState.NotFound ? Visibility.Visible : Visibility.Collapsed;

        switch (state)
        {
            case MonitorState.Idle:
                TitleText.Text = "Gamesmonitor";
                Status.Text = T("Bereit", "Ready");
                break;
            case MonitorState.Searching:
                TitleText.Text = "Gamesmonitor";
                Status.Text = T($"Suche laufendes Spiel … noch {_c.SearchRemaining} s", $"Looking for a running game … {_c.SearchRemaining} s left");
                break;
            case MonitorState.NotFound:
                TitleText.Text = "Gamesmonitor";
                Status.Text = T($"Kein Spiel gefunden ({Controller.SearchSeconds} s gesucht).", $"No game found (searched for {Controller.SearchSeconds} s).");
                break;
            case MonitorState.Tracking:
                var ses = _c.Session;
                TitleText.Text = ses.DisplayName;
                string drive = ses.Drive != null ? T($" · Laufwerk {ses.Drive}:", $" · drive {ses.Drive}:") : "";
                Status.Text = ses.NotRespondingFor.TotalSeconds >= 2
                    ? T($"⚠ reagiert seit {ses.NotRespondingFor.TotalSeconds:F0} s nicht", $"⚠ not responding for {ses.NotRespondingFor.TotalSeconds:F0} s")
                    : T($"läuft seit {Session.FormatDuration(ses.Duration)}{drive}", $"running for {Session.FormatDuration(ses.Duration)}{drive}");
                break;
            case MonitorState.Ended:
                TitleText.Text = T("Spiel beendet", "Game closed");
                Status.Text = _c.EndText + Environment.NewLine +
                              (_c.CheckingCrash ? T("Prüfe auf Absturz …", "Checking for a crash …") : _c.LastCrash?.IsCrash == true ? "" : T("Kein Absturz – Sitzung gespeichert.", "No crash – session saved."));
                break;
        }
        if (_flash != null && DateTime.Now < _flashUntil) Status.Text = _flash;

        // FPS
        if (!_c.Fps.Available)
        {
            FpsValue.Text = "–";
            Low1Value.Text = T("FPS: Adminrechte nötig", "FPS: needs admin rights");
            FrameValue.Text = "";
        }
        else if (row != null)
        {
            FpsValue.Text = Num(row.Fps, "F0");
            Low1Value.Text = "1% Low " + Num(row.Low1, "F0");
            FrameValue.Text = T("Bildzeit ", "Frame time ") + Num(row.FrameMs) + " ms";
        }
        else
        {
            FpsValue.Text = "–";
            Low1Value.Text = "1% Low –";
            FrameValue.Text = T("Bildzeit –", "Frame time –");
        }

        if (s != null)
        {
            CpuValue.Text = Pct(s.Cpu); SetBar(CpuBar, s.Cpu);
            GpuValue.Text = Pct(s.Gpu) + (double.IsNaN(s.GpuTemp) ? "" : $" · {s.GpuTemp:F0} °C") +
                            (double.IsNaN(s.GpuPowerW) ? "" : $" · {s.GpuPowerW:F0} W");
            SetBar(GpuBar, s.Gpu);
            VramValue.Text = s.VramTotalGb > 0
                ? $"{Num(s.VramGb)} / {Num(s.VramTotalGb, "F0")} GB · {Pct(s.VramPct)}"
                : $"{Num(s.VramGb)} GB";
            SetBar(VramBar, s.VramPct);
            var disk = s.DiskFor(state == MonitorState.Tracking ? _c.Session.Drive : null);
            if (disk != null)
            {
                var letters = disk.Name.Split(' ').Skip(1).Where(x => x.EndsWith(':'));
                DiskLabel.Text = T("Laufwerk ", "Drive ") + string.Join(" ", letters);
                DiskValue.Text = Pct(disk.Busy) + $" · {Num(disk.MBps)} MB/s";
                SetBar(DiskBar, disk.Busy);
            }
            RamValue.Text = $"{Num(s.RamUsedGb)} / {Num(s.RamTotalGb, "F0")} GB · {Pct(s.RamPct)}";
            SetBar(RamBar, s.RamPct);
        }

        if (row != null && !double.IsNaN(row.GameRamMb))
        {
            GameLine.Visibility = Visibility.Visible;
            GameLine.Text = T($"Spiel selbst: CPU {Pct(row.GameCpu)} · RAM {Num(row.GameRamMb / 1024.0)} GB", $"Game itself: CPU {Pct(row.GameCpu)} · RAM {Num(row.GameRamMb / 1024.0)} GB") +
                            (double.IsNaN(row.GameVramGb) ? "" : $" · VRAM {Num(row.GameVramGb)} GB") +
                            (string.IsNullOrEmpty(row.Limit) || row.Limit == "gemischt" ? "" : T($"{Environment.NewLine}Begrenzt durch: {LimitText(row.Limit)}", $"{Environment.NewLine}Limited by: {LimitText(row.Limit)}")) +
                            (string.IsNullOrEmpty(row.Throttle) ? "" : T($" · GPU drosselt ({row.Throttle})", $" · GPU throttling ({WordList(row.Throttle, true)})"));
        }
        else GameLine.Visibility = Visibility.Collapsed;

        if (_c.Settings.WhiteGuard)
        {
            GuardLine.Visibility = Visibility.Visible;
            var wg = _c.WhiteGuard;
            string st = wg.Running ? Word(wg.Status) : _c.Settings.WhiteGlobal ? T("startet", "starting") : T("startet mit dem Spiel", "starts with the game");
            GuardLine.Text = T($"Weißschutz: {st}", $"White guard: {st}") + (wg.Triggers > 0 ? T($" · {wg.Triggers}× ausgelöst", $" · triggered {wg.Triggers}×") : "");
            GuardLine.Foreground = (Brush)FindResource(wg.Darkened ? "Warn" : "Muted");
        }
        else GuardLine.Visibility = Visibility.Collapsed;

        ReportLine.Visibility = state == MonitorState.Ended && !_c.CheckingCrash && File.Exists(_c.LastCrash?.SessionReportPath ?? "")
            ? Visibility.Visible : Visibility.Collapsed;

        if (state == MonitorState.Ended && _c.LastCrash?.IsCrash == true)
        {
            CrashLine.Visibility = Visibility.Visible;
            CrashLine.Text = T($"⚠ {_c.LastCrash.Reason}. Bericht gespeichert – zum Öffnen klicken.", $"⚠ {_c.LastCrash.Reason}. Report saved – click to open.");
        }
        else CrashLine.Visibility = Visibility.Collapsed;
    }
}
