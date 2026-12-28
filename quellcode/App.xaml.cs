using System.Windows;

namespace Gamesmonitor;

public partial class App : Application
{
    Mutex _mutex;
    Controller _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Paths.Ensure();

        // Testmodus für die FPS-Messung: Gamesmonitor.exe --etwtest <Sekunden> <Ausgabedatei>
        if (e.Args.Length >= 3 && e.Args[0] == "--etwtest")
        {
            File.WriteAllText(e.Args[2], FpsTracker.Probe(int.Parse(e.Args[1])));
            Shutdown();
            return;
        }

        // --vorschau <Reiter>: Testansicht des Einstellungsfensters, darf neben der laufenden Instanz starten
        int vi = Array.IndexOf(e.Args, "--vorschau");
        bool preview = vi >= 0;
        bool first = true;
        // Mutex unter dem früheren Namen, damit alte und neue Version nicht gleichzeitig laufen
        if (!preview) _mutex = new Mutex(true, @"Local\Spielmonitor-Instanz", out first);
        if (!first)
        {
            Shutdown();
            return;
        }
        if (!preview) GammaDimmer.RestoreLeftover();

        DispatcherUnhandledException += (s, ex) => { Paths.LogError(T("Oberfläche", "User interface"), ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (s, ex) => Paths.LogError(T("Unbehandelt", "Unhandled"), ex.ExceptionObject as Exception);

        var settings = Settings.Load();
        Loc.Set(settings.Language);
        _controller = new Controller(settings);
        var overlay = new OverlayWindow(_controller);
        overlay.Show();
        if (e.Args.Contains("--offen")) overlay.Expand(); // startet aufgeklappt und sucht sofort
        int ti = Array.IndexOf(e.Args, "--sitzungstest"); // --sitzungstest <PID>: Prozess wie ein Spiel überwachen
        if (ti >= 0 && ti + 1 < e.Args.Length && int.TryParse(e.Args[ti + 1], out int testPid))
        {
            overlay.Expand();
            _controller.ForceSession(testPid);
        }
        if (preview)
        {
            if (vi + 1 < e.Args.Length) _controller.Settings.SettingsTab = e.Args[vi + 1];
            overlay.Dispatcher.BeginInvoke(() => overlay.OpenSettings(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _controller?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
