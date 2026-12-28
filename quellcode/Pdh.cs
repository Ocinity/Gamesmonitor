using System.Runtime.InteropServices;

namespace Gamesmonitor;

/// <summary>Windows-Leistungsindikatoren über PDH, mit englischen Namen (funktioniert auf deutschem Windows).</summary>
internal sealed class PdhQuery : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(IntPtr query);

    const uint PDH_FMT_DOUBLE = 0x200;
    const uint PDH_FMT_NOCAP100 = 0x8000;
    const uint PDH_MORE_DATA = 0x800007D2;

    IntPtr _query;

    public PdhQuery()
    {
        PdhOpenQueryW(null, IntPtr.Zero, out _query);
    }

    public IntPtr Add(string path)
    {
        if (_query == IntPtr.Zero) return IntPtr.Zero;
        return PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;
    }

    public bool Collect() => _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0;

    public List<(string Name, double Value)> Read(IntPtr counter)
    {
        var list = new List<(string, double)>();
        if (counter == IntPtr.Zero) return list;
        uint size = 0;
        uint r = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, IntPtr.Zero);
        if (r != PDH_MORE_DATA || size == 0) return list;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            r = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, buf);
            if (r != 0) return list;
            // PDH_FMT_COUNTERVALUE_ITEM_W (x64): szName (8) | CStatus (4) + Ausrichtung (4) | double (8) = 24 Byte
            const int itemSize = 24;
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buf + i * itemSize;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                uint status = (uint)Marshal.ReadInt32(item + 8);
                if (status > 1) continue; // nur gültige Werte
                double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + 16));
                list.Add((name, value));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }
}
