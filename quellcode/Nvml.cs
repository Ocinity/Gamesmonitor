using System.Runtime.InteropServices;
using System.Text;

namespace Spielmonitor;

/// <summary>NVIDIA-Werte über die NVML-Bibliothek des Treibers (Temperatur, Takt, Leistung, Drosselung, VRAM).</summary>
internal sealed class Nvml : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct NvmlMemory { public ulong Total, Free, Used; }

    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlShutdown();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory mem);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);

    IntPtr _dev;
    public bool Available { get; }
    public string Name { get; } = "";
    public double PowerLimitW { get; }

    public Nvml()
    {
        try
        {
            if (nvmlInit_v2() != 0) return;
            if (nvmlDeviceGetHandleByIndex_v2(0, out _dev) != 0) return;
            var sb = new StringBuilder(96);
            if (nvmlDeviceGetName(_dev, sb, 96) == 0) Name = sb.ToString();
            if (nvmlDeviceGetEnforcedPowerLimit(_dev, out uint pl) == 0) PowerLimitW = pl / 1000.0;
            Available = true;
        }
        catch { Available = false; } // kein NVIDIA-Treiber
    }

    public void Fill(MetricSample s)
    {
        if (!Available) return;
        try
        {
            if (nvmlDeviceGetTemperature(_dev, 0, out uint t) == 0) s.GpuTemp = t;
            if (nvmlDeviceGetClockInfo(_dev, 0, out uint clk) == 0) s.GpuClock = clk;
            if (nvmlDeviceGetClockInfo(_dev, 2, out uint mclk) == 0) s.GpuMemClock = mclk;
            if (nvmlDeviceGetPowerUsage(_dev, out uint mw) == 0) s.GpuPowerW = mw / 1000.0;
            if (nvmlDeviceGetFanSpeed(_dev, out uint fan) == 0) s.GpuFan = fan;
            if (nvmlDeviceGetMemoryInfo(_dev, out var mem) == 0 && mem.Total > 0)
            {
                s.VramTotalGb = mem.Total / 1073741824.0;
                s.VramGb = mem.Used / 1073741824.0;
            }
            if (nvmlDeviceGetCurrentClocksThrottleReasons(_dev, out ulong r) == 0) s.Throttle = DescribeThrottle(r);
        }
        catch { }
    }

    static string DescribeThrottle(ulong r)
    {
        // Leerlauf (0x1) und „Anwendungstakt“ (0x2) sind normal und werden nicht gemeldet
        var list = new List<string>();
        if ((r & 0x4) != 0) list.Add("Leistungslimit");
        if ((r & 0x20) != 0 || (r & 0x40) != 0) list.Add("Temperatur");
        if ((r & 0x8) != 0) list.Add("Hardware");
        if ((r & 0x80) != 0) list.Add("Netzteil");
        return string.Join("+", list);
    }

    public void Dispose()
    {
        try { if (Available) nvmlShutdown(); } catch { }
    }
}
