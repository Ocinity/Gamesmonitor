namespace Gamesmonitor;

internal sealed class DiskSample
{
    public string Name;      // z. B. "1 D:"
    public double Busy;      // 0–100 %
    public double MBps;
}

internal sealed class MetricSample
{
    public double Cpu;
    public double CpuMaxCore;            // am stärksten ausgelasteter logischer Kern
    public double Dpc, DpcMaxCore, Interrupt; // Zeit in Treiber-Routinen, in % der gesamten CPU bzw. des stärksten Kerns
    public double Gpu;
    public double VramGb;
    public double VramTotalGb;
    public double RamUsedGb;
    public double RamTotalGb;
    public double GpuTemp = double.NaN, GpuClock = double.NaN, GpuMemClock = double.NaN, GpuPowerW = double.NaN, GpuFan = double.NaN;
    public string Throttle = "";
    public List<DiskSample> Disks = new();
    public Dictionary<int, double> Gpu3dByPid = new();
    public Dictionary<int, double> VramGbByPid = new();

    public double VramPct => VramTotalGb > 0 ? VramGb / VramTotalGb * 100 : double.NaN;
    public double RamPct => RamTotalGb > 0 ? RamUsedGb / RamTotalGb * 100 : double.NaN;

    /// <summary>Auslastung des Laufwerks mit dem angegebenen Buchstaben, sonst das am stärksten ausgelastete.</summary>
    public DiskSample DiskFor(char? letter)
    {
        if (letter != null)
        {
            string tag = char.ToUpperInvariant(letter.Value) + ":";
            var d = Disks.FirstOrDefault(x => x.Name.ToUpperInvariant().Split(' ').Contains(tag));
            if (d != null) return d;
        }
        return Disks.OrderByDescending(x => x.Busy).FirstOrDefault();
    }
}

/// <summary>Systemweite Messwerte, wie sie auch der Task-Manager zeigt. Braucht keine Administratorrechte.</summary>
internal sealed class SystemMetrics : IDisposable
{
    readonly PdhQuery _q = new();
    readonly IntPtr _cpuPerf, _cpuCores, _dpc, _interrupt, _gpu, _vram, _procVram, _diskIdle, _diskBytes;
    readonly Nvml _nvml = new();
    readonly double _dxgiVramTotalGb;

    public string GpuName => _nvml.Available ? _nvml.Name : "";
    public double GpuPowerLimitW => _nvml.PowerLimitW;

    public SystemMetrics()
    {
        // "% Processor Time" übersieht viele kurze Rechenphasen (Far Cry 3: 5 statt 37 %). "% Processor Utility" erfasst sie,
        // rechnet aber den Turbotakt ein – deshalb durch "% Processor Performance" (Takt im Verhältnis zum Basistakt) teilen.
        _cpuPerf = _q.Add(@"\Processor Information(*)\% Processor Performance");
        _cpuCores = _q.Add(@"\Processor Information(*)\% Processor Utility");
        _dpc = _q.Add(@"\Processor Information(*)\% DPC Time");
        _interrupt = _q.Add(@"\Processor Information(_Total)\% Interrupt Time");
        _gpu = _q.Add(@"\GPU Engine(*)\Utilization Percentage");
        _vram = _q.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _procVram = _q.Add(@"\GPU Process Memory(*)\Dedicated Usage");
        _diskIdle = _q.Add(@"\PhysicalDisk(*)\% Idle Time");
        _diskBytes = _q.Add(@"\PhysicalDisk(*)\Disk Bytes/sec");
        _q.Collect();
        _dxgiVramTotalGb = ReadDxgiVramTotal();
    }

    static double ReadDxgiVramTotal()
    {
        try
        {
            using var f = Vortice.DXGI.DXGI.CreateDXGIFactory1<Vortice.DXGI.IDXGIFactory1>();
            ulong max = 0;
            for (uint i = 0; f.EnumAdapters1(i, out var a).Success; i++)
                using (a) max = Math.Max(max, (ulong)a.Description1.DedicatedVideoMemory);
            return max / 1073741824.0;
        }
        catch { return 0; }
    }

    public MetricSample Sample()
    {
        var s = new MetricSample();
        _q.Collect();

        var perf = _q.Read(_cpuPerf).GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First().Value);
        var cores = _q.Read(_cpuCores).Where(c => !c.Name.Contains("_Total"))
            .Select(c => Math.Clamp(perf.TryGetValue(c.Name, out var p) && p > 1 ? c.Value / p * 100 : c.Value, 0, 100)).ToList();
        if (cores.Count > 0) { s.Cpu = cores.Average(); s.CpuMaxCore = cores.Max(); }

        var dpc = _q.Read(_dpc);
        s.Dpc = dpc.Where(c => c.Name == "_Total").Select(c => c.Value).FirstOrDefault();
        s.DpcMaxCore = dpc.Where(c => !c.Name.Contains("_Total")).Select(c => c.Value).DefaultIfEmpty(0).Max();
        s.Interrupt = _q.Read(_interrupt).Select(c => c.Value).FirstOrDefault();

        // GPU: Pro Engine die Summe aller Prozesse, angezeigt wird die am stärksten ausgelastete Engine (wie im Task-Manager)
        var perEngine = new Dictionary<string, double>();
        foreach (var (name, value) in _q.Read(_gpu))
        {
            int luid = name.IndexOf("luid_", StringComparison.Ordinal);
            if (luid < 0) continue;
            string key = name.Substring(luid);
            perEngine[key] = perEngine.GetValueOrDefault(key) + value;

            int eng = name.IndexOf("engtype_", StringComparison.Ordinal);
            string engType = eng >= 0 ? name.Substring(eng + 8) : "";
            if ((engType.StartsWith("3D", StringComparison.OrdinalIgnoreCase) || engType.StartsWith("Graphics", StringComparison.OrdinalIgnoreCase))
                && TryPid(name, out int pid))
                s.Gpu3dByPid[pid] = s.Gpu3dByPid.GetValueOrDefault(pid) + value;
        }
        s.Gpu = perEngine.Count > 0 ? Math.Clamp(perEngine.Values.Max(), 0, 100) : 0;

        var vram = _q.Read(_vram);
        if (vram.Count > 0) s.VramGb = vram.Max(v => v.Value) / 1073741824.0;
        s.VramTotalGb = _dxgiVramTotalGb;
        foreach (var (name, value) in _q.Read(_procVram))
            if (TryPid(name, out int pid))
                s.VramGbByPid[pid] = s.VramGbByPid.GetValueOrDefault(pid) + value / 1073741824.0;

        var bytes = _q.Read(_diskBytes).Where(x => x.Name != "_Total").GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().Value);
        foreach (var (name, idle) in _q.Read(_diskIdle))
        {
            if (name == "_Total") continue;
            s.Disks.Add(new DiskSample
            {
                Name = name,
                Busy = Math.Clamp(100 - idle, 0, 100),
                MBps = bytes.GetValueOrDefault(name) / 1048576.0
            });
        }

        var mem = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (Native.GlobalMemoryStatusEx(ref mem))
        {
            s.RamTotalGb = mem.ullTotalPhys / 1073741824.0;
            s.RamUsedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0;
        }

        _nvml.Fill(s); // überschreibt VRAM mit den genaueren Treiberwerten, wenn vorhanden
        return s;
    }

    static bool TryPid(string instance, out int pid)
    {
        pid = 0;
        if (!instance.StartsWith("pid_", StringComparison.Ordinal)) return false;
        int end = instance.IndexOf('_', 4);
        return end > 4 && int.TryParse(instance.AsSpan(4, end - 4), out pid);
    }

    public void Dispose()
    {
        _q.Dispose();
        _nvml.Dispose();
    }
}
