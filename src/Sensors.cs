using System.Runtime.InteropServices;
using System.Text;

namespace Wattmetre;

/// <summary>
/// İşlemci gücü: Windows "Energy Meter" performans sayaçları (Intel/AMD RAPL).
/// Sürücü veya yönetici izni gerekmez. Değerler mW cinsindendir.
/// </summary>
sealed class RaplSensor : IDisposable
{
    public sealed record Reading(double PackageW, double CoresW, double IgpuW, double DramW);

    const uint PDH_FMT_DOUBLE = 0x00000200;
    const uint PDH_FMT_NOCAP100 = 0x00008000;
    const uint PDH_MORE_DATA = 0x800007D2;

    IntPtr _query;
    IntPtr _counter;

    public bool Available { get; }

    public RaplSensor()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) return;
            // İngilizce yol: Türkçe Windows'ta da çalışır ("Enerji Ölçer").
            if (PdhAddEnglishCounterW(_query, @"\Energy Meter(*)\Power", IntPtr.Zero, out _counter) != 0)
            {
                PdhCloseQuery(_query);
                _query = IntPtr.Zero;
                return;
            }
            PdhCollectQueryData(_query);
            Available = Read() is not null;
        }
        catch (DllNotFoundException) { }
    }

    public Reading? Read()
    {
        if (_query == IntPtr.Zero) return null;
        if (PdhCollectQueryData(_query) != 0) return null;

        const uint flags = PDH_FMT_DOUBLE | PDH_FMT_NOCAP100;
        uint size = 0;
        uint status = PdhGetFormattedCounterArrayW(_counter, flags, ref size, out _, IntPtr.Zero);
        if (status != PDH_MORE_DATA || size == 0) return null;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            status = PdhGetFormattedCounterArrayW(_counter, flags, ref size, out uint count, buffer);
            if (status != 0) return null;

            int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            double pkg = 0, cores = 0, igpu = 0, dram = 0;
            bool hasPackage = false;
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buffer + i * itemSize);
                if (item.Value.CStatus > 1) continue; // 0 = VALID_DATA, 1 = NEW_DATA
                string name = Marshal.PtrToStringUni(item.Name) ?? "";
                double watts = Math.Max(0, item.Value.DoubleValue / 1000.0);

                if (name.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)) { pkg += watts; hasPackage = true; }
                else if (name.EndsWith("_PP0", StringComparison.OrdinalIgnoreCase)) cores += watts;
                else if (name.EndsWith("_PP1", StringComparison.OrdinalIgnoreCase)) igpu += watts;
                else if (name.EndsWith("_DRAM", StringComparison.OrdinalIgnoreCase)) dram += watts;
            }
            return hasPackage ? new Reading(pkg, cores, igpu, dram) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public IntPtr Name;
        public PDH_FMT_COUNTERVALUE Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(IntPtr query);
}

/// <summary>
/// NVIDIA ekran kartı gücü: kartın kendi sensörü (NVML, sürücüyle gelir).
/// </summary>
sealed class NvidiaSensor : IDisposable
{
    readonly List<IntPtr> _devices = new();
    readonly bool _initialized;

    public bool Available => _devices.Count > 0;
    public string Name { get; } = "NVIDIA GPU";

    public NvidiaSensor()
    {
        try
        {
            if (nvmlInit_v2() != 0) return;
            _initialized = true;
            if (nvmlDeviceGetCount_v2(out uint count) != 0) return;

            var names = new List<string>();
            for (uint i = 0; i < count; i++)
            {
                if (nvmlDeviceGetHandleByIndex_v2(i, out IntPtr device) != 0) continue;
                if (nvmlDeviceGetPowerUsage(device, out _) != 0) continue; // güç sensörü yok
                _devices.Add(device);

                var buf = new byte[96];
                if (nvmlDeviceGetName(device, buf, (uint)buf.Length) == 0)
                {
                    int len = Array.IndexOf(buf, (byte)0);
                    names.Add(Encoding.ASCII.GetString(buf, 0, len < 0 ? buf.Length : len));
                }
            }
            if (names.Count > 0)
                Name = string.Join(" + ", names.Select(n => n.Replace("NVIDIA ", "").Replace("GeForce ", "").Trim()));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    public double? Read()
    {
        double sum = 0;
        bool any = false;
        foreach (var device in _devices)
        {
            if (nvmlDeviceGetPowerUsage(device, out uint milliwatts) == 0)
            {
                sum += milliwatts / 1000.0;
                any = true;
            }
        }
        return any ? sum : null;
    }

    public void Dispose()
    {
        if (_initialized)
        {
            try { nvmlShutdown(); } catch { }
        }
    }

    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlShutdown();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
}

/// <summary>
/// Pil durumu. Pildeyken RateW negatiftir ve bilgisayarın gerçek toplam çekişini verir.
/// </summary>
sealed class BatterySensor
{
    public sealed record Reading(bool AcOnline, bool Present, bool Charging, double RateW, int Percent);

    public Reading? Read()
    {
        try
        {
            uint size = (uint)Marshal.SizeOf<SYSTEM_BATTERY_STATE>();
            if (CallNtPowerInformation(SystemBatteryState, IntPtr.Zero, 0, out SYSTEM_BATTERY_STATE st, size) != 0)
                return null;

            double rate = st.Rate == int.MinValue ? 0 : st.Rate / 1000.0; // BATTERY_UNKNOWN_RATE
            int percent = st.MaxCapacity > 0
                ? (int)Math.Round(100.0 * st.RemainingCapacity / st.MaxCapacity)
                : -1;
            return new Reading(st.AcOnLine != 0, st.BatteryPresent != 0, st.Charging != 0, rate, Math.Clamp(percent, -1, 100));
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }

    const int SystemBatteryState = 5;

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_BATTERY_STATE
    {
        public byte AcOnLine;
        public byte BatteryPresent;
        public byte Charging;
        public byte Discharging;
        public byte Spare1, Spare2, Spare3;
        public byte Tag;
        public uint MaxCapacity;
        public uint RemainingCapacity;
        public int Rate; // mW; pozitif = şarj, negatif = deşarj
        public uint EstimatedTime;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
    }

    [DllImport("powrprof.dll")]
    static extern uint CallNtPowerInformation(int level, IntPtr inputBuffer, uint inputLength, out SYSTEM_BATTERY_STATE output, uint outputLength);
}
