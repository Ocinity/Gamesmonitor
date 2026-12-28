using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Spielmonitor;

public partial class SettingsWindow : Window
{
    readonly Controller _c;
    readonly OverlayWindow _overlay;
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    bool _loading, _modal, _closing;
    string _recentSignature = "", _currentShownFor = null;

    internal SettingsWindow(Controller c, OverlayWindow overlay)
    {
        _c = c;
        _overlay = overlay;
        InitializeComponent();

        _toastTimer.Tick += (s, e) => { Toast.Text = ""; _toastTimer.Stop(); };
        SyncFromSettings();
        SetupStatic();
        SelectTab(_c.Settings.SettingsTab);
        RefreshExcludes();
        RefreshRecent(force: true);
        RefreshLive();

        var a = overlay.SettingsAnchor();
        Left = a.X - 2;  // Fensterrand (Schatten) ausgleichen
        Top = a.Y - 10;

        _c.Changed += OnControllerChanged;
        Closed += (s, e) => _c.Changed -= OnControllerChanged;
        // Beim Schließen verliert das Fenster den Fokus und löst Deactivated aus – dann nicht noch einmal schließen
        Closing += (s, e) => _closing = true;
        Deactivated += (s, e) => { if (IsLoaded && !_modal && !_closing) Close(); };
        KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
    }

    void OnControllerChanged()
    {
        RefreshLive();
        RefreshRecent(force: false);
    }

    // ================= Allgemein =================

    internal void SyncFromSettings()
    {
        _loading = true;
        var s = _c.Settings;
        TransSlider.Value = Math.Round((1 - s.Opacity) * 100);
        ScaleSlider.Value = Math.Round(s.Scale * 100);
        GuardCheck.IsChecked = s.WhiteGuard;
        WarnCheck.IsChecked = s.LiveWarnings;
        ThreshSlider.Value = s.WhiteThreshold;
        DimSlider.Value = s.WhiteDim;
        GlobalCheck.IsChecked = s.WhiteGlobal;
        DimGlobalSlider.Value = s.WhiteDimGlobal;
        LangDe.IsChecked = !Loc.English;
        LangEn.IsChecked = Loc.English;
        UpdateLabels();
        _loading = false;
    }

    void SetupStatic()
    {
        bool fps = _c.Fps.Available;
        FpsDot.Fill = (Brush)FindResource(fps ? "Good" : "Bad");
        FpsInfo.Text = fps
            ? T("Aktiv. Die Bildausgaben werden über Windows gezählt – ohne Eingriff ins Spiel.", "Active. Frames are counted through Windows, without touching the game.")
            : T("Aus: ", "Off: ") + _c.Fps.Error + T(". Über die Desktop-Verknüpfung „Spielmonitor“ starten – dann läuft er mit Administratorrechten.", ". Start it with the “Spielmonitor” desktop shortcut – it then runs with administrator rights.");

        MonitorPathText.Text = Paths.Root;
        LimitsText.Text = T("• Plötzliches Weiß blitzt noch 1–3 Bilder lang auf.\n• Schnelles Aufblenden wird abgefangen, bevor es ganz weiß ist.\n• Schnee oder helle Menüs können ihn auslösen.",
            "• Sudden white still flashes for 1–3 frames.\n• Fast fades are caught before they are fully white.\n• Snow or bright menus can trigger it.");
        if (!GammaDimmer.Unlocked)
            LimitsText.Text += T($"\n• Exklusives Vollbild: höchstens {GammaDimmer.LockedMax} % Abdunklung (Windows-Sperre).", $"\n• Exclusive fullscreen: {GammaDimmer.LockedMax}% dimming at most (Windows restriction).");
        var builtIn = Controller.BuiltInExclude.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        BuiltInText.Text = string.Join(" · ", builtIn);
        SetBuiltInToggle(BuiltInCard.Visibility == Visibility.Visible, builtIn.Count);
        SetRunningToggle();
    }

    void UpdateLabels()
    {
        TransValue.Text = $"{TransSlider.Value:F0}{PctSign}";
        ScaleValue.Text = $"{ScaleSlider.Value:F0}{PctSign}";
        ThreshValue.Text = $"{ThreshSlider.Value:F0}{PctSign}";
        DimValue.Text = $"{DimSlider.Value:F0}{PctSign}";
        DimGlobalValue.Text = $"{DimGlobalSlider.Value:F0}{PctSign}";
        ThreshSlider.IsEnabled = DimSlider.IsEnabled = GlobalCheck.IsEnabled = DimGlobalSlider.IsEnabled = GuardCheck.IsChecked == true;
        GlobalDimPanel.Visibility = GlobalCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void SaveFromControls()
    {
        if (_loading || !IsInitialized) return;
        var s = _c.Settings;
        s.Opacity = 1 - TransSlider.Value / 100.0;
        s.Scale = ScaleSlider.Value / 100.0;
        s.WhiteGuard = GuardCheck.IsChecked == true;
        s.LiveWarnings = WarnCheck.IsChecked == true;
        s.WhiteThreshold = (int)ThreshSlider.Value;
        s.WhiteDim = (int)DimSlider.Value;
        s.WhiteGlobal = GlobalCheck.IsChecked == true;
        s.WhiteDimGlobal = (int)DimGlobalSlider.Value;
        s.Save();
        _overlay.ApplyLook();
        _c.UpdateWhiteGuard();
        UpdateLabels();
    }

    void Trans_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => SaveFromControls();
    void Scale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => SaveFromControls();
    void Thresh_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => SaveFromControls();
    void Guard_Changed(object sender, RoutedEventArgs e) => SaveFromControls();
    void Warn_Changed(object sender, RoutedEventArgs e) => SaveFromControls();

    void Header_MouseDown(object sender, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left) DragMove(); }
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void ShowToast(string text, bool warn = false)
    {
        Toast.Text = text;
        Toast.Foreground = (Brush)FindResource(warn ? "Warn" : "Good");
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ================= Sprache =================

    void Lang_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsInitialized) return;
        _c.Settings.Language = (string)((RadioButton)sender).Tag;
        _c.Settings.Save();
        Loc.Set(_c.Settings.Language);

        // Im Code gesetzte Texte neu aufbauen; die übrigen wechseln über DynamicResource
        Toast.Text = "";
        SetupStatic();
        UpdateLabels();
        RefreshExcludes();
        RefreshRecent(force: true);
        RefreshRunningIfOpen();
        _folderShownFor = null;
        UpdateFolderInfo();
        _overlay.Refresh();
    }

    // ================= Reiter =================

    void SelectTab(string tab)
    {
        var map = new Dictionary<string, RadioButton>
        {
            ["Anzeige"] = TabAnzeige, ["Weißschutz"] = TabWeiss, ["Ausnahmen"] = TabAusnahmen, ["Ordner"] = TabOrdner
        };
        (map.TryGetValue(tab ?? "", out var rb) ? rb : TabAnzeige).IsChecked = true;
    }

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        string tab = (string)((RadioButton)sender).Tag;
        PageAnzeige.Visibility = tab == "Anzeige" ? Visibility.Visible : Visibility.Collapsed;
        PageWeiss.Visibility = tab == "Weißschutz" ? Visibility.Visible : Visibility.Collapsed;
        PageAusnahmen.Visibility = tab == "Ausnahmen" ? Visibility.Visible : Visibility.Collapsed;
        PageOrdner.Visibility = tab == "Ordner" ? Visibility.Visible : Visibility.Collapsed;
        if (_c.Settings.SettingsTab != tab)
        {
            _c.Settings.SettingsTab = tab;
            _c.Settings.Save();
        }
    }

    // ================= Live-Teile (laufendes Spiel, Ordner) =================

    void RefreshLive()
    {
        bool tracking = _c.State == MonitorState.Tracking && _c.Session != null;
        string key = tracking ? _c.Session.ExeName + "|" + _c.Session.Pid : null;
        if (key != _currentShownFor)
        {
            _currentShownFor = key;
            CurrentCard.Visibility = tracking ? Visibility.Visible : Visibility.Collapsed;
            if (tracking)
            {
                CurrentName.Text = _c.Session.DisplayName;
                CurrentExe.Text = _c.Session.ExeName + ".exe";
                CurrentIcon.Source = IconHelper.Get(_c.Session.ExePath);
            }
        }
        UpdateFolderInfo();
    }

    // ================= Ausnahmen =================

    static FrameworkElement IconBox(string path)
    {
        var box = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.FindResource("Input"),
            Margin = new Thickness(0, 0, 10, 0)
        };
        var img = IconHelper.Get(path);
        box.Child = img != null
            ? new Image { Source = img, Width = 20, Height = 20 }
            : new TextBlock
            {
                Text = "\uE7C3", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12,
                Foreground = (Brush)Application.Current.FindResource("Faint"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        return box;
    }

    static Border MakeRow(string path, string title, string subtitle, FrameworkElement action)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = IconBox(path);
        grid.Children.Add(icon);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = title, Style = (Style)Application.Current.FindResource("Heading"), FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrEmpty(subtitle))
            text.Children.Add(new TextBlock
            {
                Text = subtitle, Style = (Style)Application.Current.FindResource("Label"), FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = subtitle
            });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (action != null)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            action.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(action, 2);
            grid.Children.Add(action);
        }

        var row = new Border { Child = grid, CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 5, 4, 5), Background = Brushes.Transparent };
        var hover = (Brush)Application.Current.FindResource("CardHover");
        row.MouseEnter += (s, e) => row.Background = hover;
        row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;
        return row;
    }

    static string DisplayNameFor(string name, string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var vi = FileVersionInfo.GetVersionInfo(path);
                string n = !string.IsNullOrWhiteSpace(vi.ProductName) ? vi.ProductName : vi.FileDescription;
                if (!string.IsNullOrWhiteSpace(n) && n.Length <= 40) return n.Trim();
            }
        }
        catch { }
        return name;
    }

    void RefreshExcludes()
    {
        var s = _c.Settings;
        ExcludeList.Children.Clear();
        ExcludeHeader.Text = s.Exclude.Count == 0 ? T("AUSGESCHLOSSEN", "EXCLUDED") : T($"AUSGESCHLOSSEN ({s.Exclude.Count})", $"EXCLUDED ({s.Exclude.Count})");
        ExcludeEmpty.Visibility = s.Exclude.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var name in s.Exclude.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            string path = s.ExcludePaths.GetValueOrDefault(name) ?? "";
            string title = DisplayNameFor(name, path);
            string sub = name + ".exe" + (path.Length > 0 ? " · " + Path.GetDirectoryName(path) : "");
            var remove = new Button { Style = (Style)FindResource("BtnIcon"), Content = "\uE711", ToolTip = T("Ausnahme entfernen – wird wieder als Spiel erkannt", "Remove exclusion – will be detected as a game again") };
            string n = name;
            remove.Click += (o, e) =>
            {
                _c.Settings.RemoveExclude(n);
                RefreshExcludes();
                RefreshRecent(force: true);
                ShowToast(T($"„{n}“ wird wieder als Spiel erkannt.", $"“{n}” will be detected as a game again."));
            };
            ExcludeList.Children.Add(MakeRow(path, title, sub, remove));
        }
    }

    void RefreshRecent(bool force)
    {
        var s = _c.Settings;
        string sig = string.Join("|", s.RecentDetected.Select(r => r.Name + r.LastSeen.Ticks)) + "#" + string.Join(",", s.Exclude);
        if (!force && sig == _recentSignature) return;
        _recentSignature = sig;

        RecentList.Children.Clear();
        RecentEmpty.Visibility = s.RecentDetected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var r in s.RecentDetected)
        {
            bool excluded = s.IsExcluded(r.Name);
            bool running = _c.State == MonitorState.Tracking && _c.Session != null &&
                           _c.Session.ExeName.Equals(r.Name, StringComparison.OrdinalIgnoreCase);
            FrameworkElement action;
            if (excluded)
                action = new TextBlock { Text = T("ausgeschlossen", "excluded"), Style = (Style)FindResource("Label"), FontSize = 10.5, Margin = new Thickness(0, 0, 6, 0) };
            else
            {
                var b = new Button { Style = (Style)FindResource("BtnSmall"), Content = running ? T("Ist kein Spiel", "Not a game") : T("Ausschließen", "Exclude") };
                var rr = r;
                b.Click += (o, e) =>
                {
                    if (_c.State == MonitorState.Tracking && _c.Session != null &&
                        _c.Session.ExeName.Equals(rr.Name, StringComparison.OrdinalIgnoreCase))
                        ExcludeCurrent();
                    else
                    {
                        _c.Settings.AddExclude(rr.Name, rr.Path);
                        ShowToast(T($"„{rr.Name}“ wird nicht mehr als Spiel erkannt.", $"“{rr.Name}” will no longer be detected as a game."));
                    }
                    RefreshExcludes();
                    RefreshRecent(force: true);
                };
                action = b;
            }
            string title = string.IsNullOrEmpty(r.DisplayName) ? r.Name : r.DisplayName;
            string sub = $"{r.Name}.exe · {(running ? T("läuft gerade", "running now") : T("zuletzt " + r.LastSeen.ToString("dd.MM. HH:mm"), "last seen " + r.LastSeen.ToString("yyyy-MM-dd HH:mm")))}";
            var row = MakeRow(r.Path, title, sub, action);
            if (excluded) row.Opacity = 0.55;
            RecentList.Children.Add(row);
        }
    }

    void ExcludeCurrent()
    {
        string name = _c.ExcludeCurrentAndResearch();
        if (name != null) ShowToast(T($"„{name}“ ausgeschlossen – suche weiter …", $"“{name}” excluded – searching on …"));
        _currentShownFor = "";
        RefreshLive();
        RefreshExcludes();
        RefreshRecent(force: true);
        RefreshRunningIfOpen();
    }

    void ExcludeCurrent_Click(object sender, RoutedEventArgs e) => ExcludeCurrent();

    void AddBox_TextChanged(object sender, TextChangedEventArgs e) =>
        AddPlaceholder.Visibility = AddBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void AddBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { AddFromInput(AddBox.Text, null); e.Handled = true; }
    }

    void Add_Click(object sender, RoutedEventArgs e) => AddFromInput(AddBox.Text, null);

    void AddFromInput(string input, string knownPath)
    {
        string name = Settings.NormalizeName(input);
        if (name == null) { ShowToast(T("Bitte einen gültigen Programmnamen eingeben, z. B. launcher.exe", "Please enter a valid program name, e.g. launcher.exe"), warn: true); return; }
        if (Controller.BuiltInExclude.Contains(name)) { ShowToast(T($"„{name}“ ist schon fest ausgeschlossen.", $"“{name}” is already excluded by default."), warn: true); return; }
        if (_c.Settings.IsExcluded(name)) { ShowToast(T($"„{name}“ ist bereits in der Liste.", $"“{name}” is already in the list."), warn: true); return; }

        // Pfad für Symbol und Anzeige: angegeben, aus der Eingabe oder von einem laufenden Prozess
        string path = knownPath;
        if (path == null && File.Exists(input.Trim().Trim('"'))) path = input.Trim().Trim('"');
        if (path == null)
            foreach (var p in Process.GetProcessesByName(name))
                using (p) { path ??= Native.GetProcessPath(p.Id); }

        if (_c.State == MonitorState.Tracking && _c.Session != null && _c.Session.ExeName.Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            ExcludeCurrent();
        }
        else
        {
            _c.Settings.AddExclude(name, path);
            ShowToast(T($"„{name}“ wird nicht mehr als Spiel erkannt.", $"“{name}” will no longer be detected as a game."));
            RefreshExcludes();
            RefreshRecent(force: true);
            RefreshRunningIfOpen();
        }
        AddBox.Text = "";
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = T("Programm auswählen, das nie als Spiel erkannt werden soll", "Choose a program that should never be detected as a game"),
            Filter = T("Programme (*.exe)|*.exe", "Programs (*.exe)|*.exe"),
            CheckFileExists = true
        };
        _modal = true;
        bool ok = dlg.ShowDialog(this) == true;
        _modal = false;
        Activate();
        if (ok) AddFromInput(dlg.FileName, dlg.FileName);
    }

    // ---- Laufende Programme ----

    void RunningToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = RunningCard.Visibility != Visibility.Visible;
        RunningCard.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SetRunningToggle();
        if (open) FillRunning();
    }

    void SetRunningToggle() => RunningToggleText.Text = RunningCard.Visibility == Visibility.Visible
        ? T("Liste schließen", "Close list") : T("Aus laufenden Programmen", "From running programs");

    void RefreshRunningIfOpen()
    {
        if (RunningCard.Visibility == Visibility.Visible) FillRunning();
    }

    void FillRunning()
    {
        RunningList.Children.Clear();
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        int self = Environment.ProcessId;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<(string Name, string Path, string Title)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == self || p.MainWindowHandle == IntPtr.Zero || !Native.IsWindowVisible(p.MainWindowHandle)) continue;
                    string name = p.ProcessName;
                    if (seen.Contains(name) || Controller.BuiltInExclude.Contains(name) || _c.Settings.IsExcluded(name)) continue;
                    string path = Native.GetProcessPath(p.Id) ?? "";
                    if (path.StartsWith(win, StringComparison.OrdinalIgnoreCase)) continue;
                    seen.Add(name);
                    items.Add((name, path, DisplayNameFor(name, path)));
                }
                catch { }
            }
        }
        RunningEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var it in items.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase))
        {
            var b = new Button { Style = (Style)FindResource("BtnSmall"), Content = T("Ausschließen", "Exclude") };
            var item = it;
            b.Click += (o, e) => AddFromInput(item.Name, item.Path);
            RunningList.Children.Add(MakeRow(it.Path, it.Title, it.Name + ".exe", b));
        }
    }

    // ---- Integrierte ----

    void SetBuiltInToggle(bool open, int count) =>
        BuiltInToggle.Content = (open ? T("Integrierte Ausnahmen ausblenden", "Hide built-in exclusions") : T($"Integrierte Ausnahmen anzeigen ({count})", $"Show built-in exclusions ({count})"));

    void BuiltInToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = BuiltInCard.Visibility != Visibility.Visible;
        BuiltInCard.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SetBuiltInToggle(open, Controller.BuiltInExclude.Count);
    }

    // ================= Ordner =================

    static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    void Reports_Click(object sender, RoutedEventArgs e) => Open(Paths.Reports);
    void Logs_Click(object sender, RoutedEventArgs e) => Open(Paths.Logs);
    void MonitorFolder_Click(object sender, RoutedEventArgs e) => Open(Paths.Root);

    /// <summary>Laufendes Spiel, sonst das zuletzt erkannte (bleibt auch nach einem Neustart gespeichert).</summary>
    string GamePath() =>
        _c.State == MonitorState.Tracking && !string.IsNullOrEmpty(_c.Session?.ExePath) ? _c.Session.ExePath : _c.Settings.LastGamePath;

    void GameFolder_Click(object sender, RoutedEventArgs e)
    {
        string p = GamePath();
        if (File.Exists(p)) Process.Start("explorer.exe", $"/select,\"{p}\"");
        else if (!string.IsNullOrEmpty(p) && Directory.Exists(Path.GetDirectoryName(p))) Open(Path.GetDirectoryName(p));
        else ShowToast(T("Der Spielordner existiert nicht mehr.", "The game folder no longer exists."), warn: true);
    }

    void LastReport_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_c.Settings.LastSessionReport)) Open(_c.Settings.LastSessionReport);
    }

    string _folderShownFor;

    void UpdateFolderInfo()
    {
        string p = GamePath();
        bool running = _c.State == MonitorState.Tracking;
        string key = (running ? "1" : "0") + p + _c.Settings.LastSessionReport;
        if (key == _folderShownFor) return;
        _folderShownFor = key;

        if (string.IsNullOrEmpty(p))
        {
            GameTitle.Text = T("Noch kein Spiel erkannt", "No game detected yet");
            GamePathText.Text = T("Sobald ein Spiel erkannt wurde, lässt sich sein Ordner hier öffnen – auch nach einem Neustart.", "Once a game has been detected, you can open its folder here – even after a restart.");
            GameIcon.Source = null;
        }
        else
        {
            string name = Path.GetFileNameWithoutExtension(p);
            GameTitle.Text = (running ? T("Läuft: ", "Running: ") : T("Zuletzt: ", "Last: ")) + DisplayNameFor(name, p);
            GamePathText.Text = p;
            GameIcon.Source = IconHelper.Get(p);
        }
        GameFolderButton.IsEnabled = !string.IsNullOrEmpty(p);
        LastReportButton.IsEnabled = File.Exists(_c.Settings.LastSessionReport);
    }

    // ================= Beenden =================

    void Quit_Click(object sender, RoutedEventArgs e)
    {
        if (_c.State == MonitorState.Tracking)
        {
            _modal = true;
            var r = MessageBox.Show(this, T("Gerade wird ein Spiel überwacht. Trotzdem beenden?", "A game is being monitored right now. Quit anyway?"), "Spielmonitor",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            _modal = false;
            if (r != MessageBoxResult.Yes) return;
        }
        Application.Current.Shutdown();
    }
}
