using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Gamesmonitor;

/// <summary>
/// Weißschutz: liest jedes neue Bild des Monitors mit dem Spiel über die Desktopduplizierung, mittelt es auf der Grafikkarte
/// auf ein grobes Raster und legt bei einem weißen Bild sofort ein schwarzes, einstellbar durchsichtiges Fenster darüber.
/// Das schwarze Fenster ist von der Aufnahme ausgeschlossen, damit weiter gemessen werden kann, ob das Spiel noch weiß ist.
/// Bei exklusivem Vollbild wird statt des Fensters die Gammatabelle des Monitors verwendet. Hängt sich nicht ins Spiel ein.
/// </summary>
internal sealed class WhiteGuard : IDisposable
{
    volatile bool _stop;
    volatile int _threshold = 85;
    volatile int _dim = 80;
    int _appliedDim = -1;
    readonly GammaDimmer _gamma = new();
    string _monDevice;
    bool _exclusive;
    Thread _thread;
    IntPtr _targetMonitor;
    DateTime _failedAt;

    // Zustand für die Anzeige
    public volatile bool Darkened;
    public volatile string Status = "aus";
    public int Triggers;
    public DateTime LastTrigger;

    // Direct3D
    ID3D11Device _device;
    ID3D11DeviceContext _ctx;
    IDXGIOutputDuplication _dup;
    ID3D11Texture2D _mipTex, _staging;
    ID3D11ShaderResourceView _srv;
    int _mipLevel, _gridW, _gridH, _texW, _texH;
    Native.RECT _monRect;

    // Fenster
    IntPtr _hwnd;
    Native.WndProc _wndProc; // Verweis halten, sonst räumt der GC den Rückruf weg

    public bool Running => _thread != null && _thread.IsAlive;

    public int Threshold { set => _threshold = Math.Clamp(value, 50, 99); }

    /// <summary>Stärke der Abdunklung in Prozent; 100 = ganz schwarz.</summary>
    public int Dim { set => _dim = Math.Clamp(value, 30, 100); }

    public void Start(IntPtr hMonitor, int threshold)
    {
        Threshold = threshold;
        if (Running && hMonitor == _targetMonitor) return;
        // Nach einem Fehler nicht jede Sekunde neu versuchen (und jedes Mal ins Fehlerprotokoll schreiben)
        if ((DateTime.Now - _failedAt).TotalSeconds < 15) return;
        Stop();
        _targetMonitor = hMonitor;
        _stop = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "Weißschutz", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    public void Stop()
    {
        _stop = true;
        _thread?.Join(2000);
        _thread = null;
        Darkened = false;
        Status = "aus";
    }

    void Run()
    {
        try
        {
            var mon = Native.GetMonitor(_targetMonitor) ?? Native.GetMonitors().First(m => m.Primary);
            _targetMonitor = mon.Handle;
            _monRect = mon.Bounds;
            _monDevice = mon.Device;
            long exclusiveCheckedAt = -1000;
            CreateBlackWindow();

            var detector = new WhiteDetector();
            double lastMean = -1, whiteFrac = 0, lowSatFrac = 0;
            var sw = Stopwatch.StartNew();

            while (!_stop)
            {
                Pump();
                if (Darkened) ApplyDim(); // Regler wirkt auch, während abgedunkelt ist
                else if (sw.ElapsedMilliseconds - exclusiveCheckedAt >= 500)
                {
                    exclusiveCheckedAt = sw.ElapsedMilliseconds;
                    _exclusive = GammaDimmer.ExclusiveFullscreen();
                }
                if (_dup == null)
                {
                    if (!InitDuplication()) { Status = "wartet auf Bildschirm"; Thread.Sleep(500); continue; }
                    Status = "bereit";
                }

                var hr = _dup.AcquireNextFrame(Darkened ? 20u : 50u, out OutduplFrameInfo info, out IDXGIResource res);
                if (hr.Failure)
                {
                    if (hr == Vortice.DXGI.ResultCode.WaitTimeout)
                    {
                        // Standbild: Es kommt kein neues Bild, das letzte gilt weiter. Ohne das bliebe die Abdunklung hängen.
                        if (Darkened && lastMean >= 0 && !detector.Step(sw.ElapsedMilliseconds, lastMean, whiteFrac, lowSatFrac, _threshold / 100.0))
                            Darken(false);
                        continue;
                    }
                    ReleaseDuplication(); // z. B. Bildschirmwechsel, UAC, Vollbildwechsel
                    continue;
                }

                double mean = -1;
                try
                {
                    if (info.AccumulatedFrames > 0)
                    {
                        using var tex = res.QueryInterface<ID3D11Texture2D>();
                        Analyze(tex, out mean, out whiteFrac, out lowSatFrac);
                    }
                }
                finally
                {
                    res.Dispose();
                    _dup.ReleaseFrame();
                }
                if (mean < 0) continue;
                lastMean = mean;

                long now = sw.ElapsedMilliseconds;
                bool dark = detector.Step(now, mean, whiteFrac, lowSatFrac, _threshold / 100.0);
                if (dark == Darkened) continue;
                Darken(dark);
                if (dark)
                {
                    Triggers++;
                    LastTrigger = DateTime.Now;
                }
            }
        }
        catch (Exception ex)
        {
            Paths.LogError(T("Weißschutz", "White guard"), ex);
            _failedAt = DateTime.Now;
            Status = "Fehler: " + ex.Message;
        }
        finally
        {
            Darken(false);
            ReleaseDuplication();
            _mipTex?.Dispose(); _mipTex = null;
            _srv?.Dispose(); _srv = null;
            _staging?.Dispose(); _staging = null;
            _texW = _texH = 0;
            _device?.Dispose(); _device = null;
            _ctx?.Dispose(); _ctx = null;
            if (_hwnd != IntPtr.Zero) { Native.DestroyWindow(_hwnd); _hwnd = IntPtr.Zero; }
            if (!Status.StartsWith("Fehler")) Status = "aus";
        }
    }

    void ApplyDim()
    {
        int dim = _dim;
        if (dim == _appliedDim) return;
        Native.SetLayeredWindowAttributes(_hwnd, 0, (byte)Math.Round(dim * 2.55), Native.LWA_ALPHA);
        if (_gamma.Active) _gamma.Apply(_monDevice, dim);
        _appliedDim = dim;
    }

    void Darken(bool on)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (on) ApplyDim();
        if (on && _exclusive && _gamma.Apply(_monDevice, _dim)) { }
        else if (on)
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _monRect.Left, _monRect.Top, _monRect.Width, _monRect.Height,
                Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        else
        {
            _gamma.Restore();
            Native.ShowWindow(_hwnd, Native.SW_HIDE);
        }
        Darkened = on;
        if (_dup != null) Status = on ? "dunkelt ab" : "bereit";
    }

    void CreateBlackWindow()
    {
        _wndProc = (h, m, w, l) => Native.DefWindowProc(h, m, w, l);
        IntPtr inst = Native.GetModuleHandle(null);
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = inst,
            hbrBackground = Native.GetStockObject(Native.BLACK_BRUSH),
            lpszClassName = "GamesmonitorWeissschutz"
        };
        Native.RegisterClassEx(ref wc); // schlägt beim zweiten Mal fehl, die Klasse existiert dann schon
        uint ex = (uint)(Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
        _hwnd = Native.CreateWindowEx(ex, wc.lpszClassName, "Weißschutz", Native.WS_POPUP,
            _monRect.Left, _monRect.Top, _monRect.Width, _monRect.Height, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        _appliedDim = -1;
        ApplyDim();
        Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
    }

    void Pump()
    {
        while (Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, 1))
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
    }

    bool InitDuplication()
    {
        try
        {
            ReleaseDuplication();
            // Im Dauerbetrieb kann sich die Auflösung ändern
            var mon = Native.GetMonitor(_targetMonitor);
            if (mon == null) return false;
            _monRect = mon.Bounds;
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1 adapter).Success; a++)
            {
                using (adapter)
                {
                    for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
                    {
                        using (output)
                        {
                            if (output.Description.Monitor != _targetMonitor) continue;
                            if (_device == null)
                            {
                                D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                                    new[] { FeatureLevel.Level_11_0 }, out _device, out _ctx).CheckError();
                                // Die winzige Messung vor die Arbeit des Spiels ziehen, sonst wartet sie bei voller Grafiklast
                                try { using var dxgi = _device.QueryInterface<IDXGIDevice>(); dxgi.SetGPUThreadPriority(7); } catch { }
                            }
                            using var output1 = output.QueryInterface<IDXGIOutput1>();
                            _dup = output1.DuplicateOutput(_device);
                            var desc = _dup.Description.ModeDescription;
                            SetupTextures((int)desc.Width, (int)desc.Height);
                            return true;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Status = "Bildschirm nicht lesbar: " + ex.Message;
            ReleaseDuplication();
        }
        return false;
    }

    void SetupTextures(int w, int h)
    {
        if (_mipTex != null && w == _texW && h == _texH) return;
        _mipTex?.Dispose(); _srv?.Dispose(); _staging?.Dispose();
        _texW = w; _texH = h;
        _mipTex = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 0,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            MiscFlags = ResourceOptionFlags.GenerateMips
        });
        _srv = _device.CreateShaderResourceView(_mipTex);
        _mipLevel = 0;
        while ((w >> (_mipLevel + 1)) >= 16 && (h >> (_mipLevel + 1)) >= 9) _mipLevel++;
        _gridW = Math.Max(1, w >> _mipLevel);
        _gridH = Math.Max(1, h >> _mipLevel);
        _staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)_gridW,
            Height = (uint)_gridH,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read
        });
    }

    unsafe void Analyze(ID3D11Texture2D frame, out double mean, out double whiteFrac, out double lowSatFrac)
    {
        mean = -1; whiteFrac = 0; lowSatFrac = 0;
        var d = frame.Description;
        if (d.Format != Format.B8G8R8A8_UNorm) return;
        if ((int)d.Width != _texW || (int)d.Height != _texH) SetupTextures((int)d.Width, (int)d.Height);

        _ctx.CopySubresourceRegion(_mipTex, 0, 0, 0, 0, frame, 0);
        _ctx.GenerateMips(_srv);
        _ctx.CopySubresourceRegion(_staging, 0, 0, 0, 0, _mipTex, (uint)_mipLevel);
        var map = _ctx.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            double T = _threshold / 100.0, sum = 0;
            int white = 0, lowSat = 0, n = _gridW * _gridH;
            byte* basePtr = (byte*)map.DataPointer;
            for (int y = 0; y < _gridH; y++)
            {
                byte* row = basePtr + y * map.RowPitch;
                for (int x = 0; x < _gridW; x++)
                {
                    byte b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2];
                    double lum = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
                    int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                    bool grey = (max - min) / 255.0 < 0.20;
                    sum += lum;
                    if (grey) lowSat++;
                    if (grey && lum >= T) white++;
                }
            }
            mean = sum / n;
            whiteFrac = white / (double)n;
            lowSatFrac = lowSat / (double)n;
        }
        finally { _ctx.Unmap(_staging, 0); }
    }

    void ReleaseDuplication()
    {
        try { _dup?.Dispose(); } catch { }
        _dup = null;
    }

    public void Dispose() => Stop();
}
