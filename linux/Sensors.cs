using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Wattmetre;

/// <summary>sysfs / procfs okuma yardımcıları. Denemede --sysfs ile sahte bir kök klasör verilebilir.</summary>
static class SysFs
{
    public static string Root { get; set; } = "/";

    public static string P(string absolute) => Root == "/" ? absolute : Path.Join(Root, absolute);

    public static string? Text(string path)
    {
        try { return File.ReadAllText(path).Trim(); }
        catch { return null; }
    }

    public static long? Long(string path) =>
        long.TryParse(Text(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : null;

    /// <summary>Klasördeki alt klasörler (sysfs'teki sembolik bağlantılar dahil), ada göre sıralı.</summary>
    public static IReadOnlyList<string> Dirs(string dir)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(dir)
                .Where(Directory.Exists)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}

/// <summary>
/// İşlemci gücü: çekirdeğin powercap arayüzündeki RAPL enerji sayaçları
/// (/sys/class/powercap/intel-rapl:*/energy_uj). AMD Zen işlemciler de aynı arayüzü kullanır.
/// Linux 5.10'dan beri bu dosyaları yalnızca root okuyabilir; bkz. <see cref="RaplSetup"/>.
/// </summary>
sealed class RaplSensor
{
    public enum State { Ok, NoPermission, Missing }

    public sealed record Reading(double PackageW, double DramW, double? CoresW, double? IgpuW);

    sealed class Zone(string dir, string kind)
    {
        public readonly string EnergyPath = Path.Join(dir, "energy_uj");
        public readonly string Kind = kind;
        public readonly long MaxRange = SysFs.Long(Path.Join(dir, "max_energy_range_uj")) ?? 0;
        public long? LastUj;
        public long LastTimestamp;
        public double Watts;
    }

    readonly List<Zone> _zones = new();
    long _probeAfter;

    public State Status { get; private set; }
    public bool Available => Status == State.Ok;

    public RaplSensor()
    {
        foreach (string dir in SysFs.Dirs(SysFs.P("/sys/class/powercap")))
        {
            // "intel-rapl-mmio:*" aynı paketi ikinci kez gösterir; yalnızca MSR bölgelerini al
            string id = Path.GetFileName(dir);
            if (!id.StartsWith("intel-rapl:", StringComparison.Ordinal)) continue;
            bool top = id.Count(ch => ch == ':') == 1;
            string name = SysFs.Text(Path.Join(dir, "name")) ?? "";
            string? kind = name switch
            {
                _ when top && name.StartsWith("package", StringComparison.Ordinal) => "package",
                "dram" => "dram",
                "core" when !top => "core",
                "uncore" when !top => "uncore",
                _ => null, // psys gibi bölgeler paketi de kapsar, çift sayılmasın
            };
            if (kind is not null) _zones.Add(new Zone(dir, kind));
        }
        Status = _zones.Any(z => z.Kind == "package") ? State.Ok : State.Missing;
        if (Status == State.Ok) Read(); // ilk örnek: bir sonraki okumada fark alınabilsin
    }

    public Reading? Read()
    {
        if (Status == State.Missing) return null;
        long now = Stopwatch.GetTimestamp();
        if (Status == State.NoPermission)
        {
            // İzin sonradan verilmiş olabilir (sudo wattmetre --rapl-izni): 5 sn'de bir yeniden dene
            if (now < _probeAfter) return null;
            Status = State.Ok;
        }

        bool ready = true;
        foreach (var z in _zones)
        {
            long uj;
            try
            {
                uj = long.Parse(File.ReadAllText(z.EnergyPath).Trim(), CultureInfo.InvariantCulture);
            }
            catch (UnauthorizedAccessException)
            {
                Status = State.NoPermission;
                _probeAfter = now + 5 * Stopwatch.Frequency;
                foreach (var zone in _zones) zone.LastUj = null;
                return null;
            }
            catch
            {
                continue;
            }

            if (z.LastUj is long last)
            {
                long delta = uj - last;
                if (delta < 0 && z.MaxRange > 0) delta += z.MaxRange; // sayaç başa döndü
                double seconds = Stopwatch.GetElapsedTime(z.LastTimestamp, now).TotalSeconds;
                if (delta >= 0 && seconds > 0.05) z.Watts = delta / 1e6 / seconds;
            }
            else
            {
                ready = false;
            }
            z.LastUj = uj;
            z.LastTimestamp = now;
        }
        if (!ready) return null;

        double Sum(string kind) => _zones.Where(z => z.Kind == kind).Sum(z => z.Watts);
        bool Has(string kind) => _zones.Any(z => z.Kind == kind);
        return new Reading(Sum("package"), Sum("dram"), Has("core") ? Sum("core") : null, Has("uncore") ? Sum("uncore") : null);
    }
}

/// <summary>
/// NVIDIA ekran kartı gücü: sürücüyle gelen libnvidia-ml.so.1 (NVML).
/// Dizüstülerde kart boştayken kendini kapatır (runtime D3). NVML'i açık tutmak kartı uyanık tutacağı için
/// kart uykudaysa hiç dokunulmaz; boştayken 10 sn'de bir kısa bağlantıyla okunur.
/// </summary>
sealed class NvidiaSensor : IDisposable
{
    const string Lib = "libnvidia-ml.so.1";
    const double BusyW = 10;
    const int IdleReadSeconds = 10;

    readonly string? _pci; // /sys/bus/pci/devices/0000:01:00.0
    bool _libMissing, _inited;
    IntPtr _device;
    long _lastRead, _retryAfter;
    double _lastW;

    public bool Present { get; }
    public string Name { get; private set; } = "NVIDIA ekran kartı";
    /// <summary>"" (normal), "uykuda", "sürücü yok", "okunamıyor".</summary>
    public string State { get; private set; } = "";

    public NvidiaSensor()
    {
        foreach (string dir in SysFs.Dirs(SysFs.P("/sys/bus/pci/devices")))
        {
            if (SysFs.Text(Path.Join(dir, "vendor")) == "0x10de" &&
                (SysFs.Text(Path.Join(dir, "class")) ?? "").StartsWith("0x03", StringComparison.Ordinal))
            {
                _pci = dir;
                break;
            }
        }

        if (_pci is not null)
        {
            Present = true;
            // Modeli kartı uyandırmadan sürücünün proc dosyasından oku
            string? info = SysFs.Text(SysFs.P($"/proc/driver/nvidia/gpus/{Path.GetFileName(_pci)}/information"));
            string? model = info?.Split('\n').FirstOrDefault(l => l.StartsWith("Model:", StringComparison.Ordinal));
            if (model is not null) Name = Shorten(model["Model:".Length..]);
        }
        else if (SysFs.Root == "/" && EnsureInit(Stopwatch.GetTimestamp()))
        {
            Present = true; // PCI bilgisi yok ama NVML çalışıyor (ör. sanal makine)
        }
    }

    public double? Read()
    {
        if (!Present) return null;
        long now = Stopwatch.GetTimestamp();

        string? status = _pci is null ? null : SysFs.Text(Path.Join(_pci, "power", "runtime_status"));
        if (status == "suspended")
        {
            Release();
            State = "uykuda";
            _lastW = 0;
            return 0;
        }

        bool runtimePm = _pci is not null && SysFs.Text(Path.Join(_pci, "power", "control")) == "auto";
        bool due = !runtimePm || _lastRead == 0 || _lastW >= BusyW ||
                   Stopwatch.GetElapsedTime(_lastRead, now).TotalSeconds >= IdleReadSeconds;
        if (!due) return _lastW;
        if (!EnsureInit(now)) return null;

        if (nvmlDeviceGetPowerUsage(_device, out uint milliwatts) == 0)
        {
            _lastW = milliwatts / 1000.0;
            State = "";
        }
        else
        {
            State = "okunamıyor";
        }
        _lastRead = now;

        // Kart boştaysa bağlantıyı kapat ki uykuya geçebilsin
        if (runtimePm && _lastW < BusyW) Release();
        return State == "" ? _lastW : null;
    }

    bool EnsureInit(long now)
    {
        if (_inited) return true;
        if (_libMissing || now < _retryAfter) return false;
        try
        {
            if (nvmlInit_v2() != 0)
            {
                State = "okunamıyor";
                _retryAfter = now + 30 * Stopwatch.Frequency;
                return false;
            }
            if (nvmlDeviceGetHandleByIndex_v2(0, out _device) != 0)
            {
                nvmlShutdown();
                State = "okunamıyor";
                _retryAfter = now + 30 * Stopwatch.Frequency;
                return false;
            }
            _inited = true;
            if (_pci is null || Name == "NVIDIA ekran kartı")
            {
                var buffer = new byte[96];
                if (nvmlDeviceGetName(_device, buffer, (uint)buffer.Length) == 0)
                {
                    int end = Array.IndexOf(buffer, (byte)0);
                    Name = Shorten(Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end));
                }
            }
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // Açık kaynak nouveau sürücüsünde NVML yoktur
            _libMissing = true;
            State = "sürücü yok";
            return false;
        }
    }

    void Release()
    {
        if (!_inited) return;
        _inited = false;
        try { nvmlShutdown(); } catch { }
    }

    static string Shorten(string name) =>
        name.Replace("NVIDIA ", "").Replace("GeForce ", "").Trim();

    public void Dispose() => Release();

    [DllImport(Lib)] static extern int nvmlInit_v2();
    [DllImport(Lib)] static extern int nvmlShutdown();
    [DllImport(Lib)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Lib)] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport(Lib)] static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
}

sealed record BatteryReading(bool Present, bool AcOnline, bool Charging, double PowerW, int? Percent);

/// <summary>Pil ve adaptör: /sys/class/power_supply.</summary>
sealed class BatterySensor
{
    public BatteryReading Read()
    {
        string? battery = null;
        bool? ac = null;
        foreach (string dir in SysFs.Dirs(SysFs.P("/sys/class/power_supply")))
        {
            string? type = SysFs.Text(Path.Join(dir, "type"));
            if (type == "Battery")
            {
                // Kablosuz fare / kulaklık pilleri "Device" kapsamındadır
                if (battery is null && SysFs.Text(Path.Join(dir, "scope")) != "Device") battery = dir;
            }
            else if (type is "Mains" or "USB" && SysFs.Long(Path.Join(dir, "online")) is long online)
            {
                ac = (ac ?? false) || online == 1;
            }
        }

        if (battery is null) return new BatteryReading(false, ac ?? true, false, 0, null);

        string status = SysFs.Text(Path.Join(battery, "status")) ?? "Unknown";
        double watts = 0;
        if (SysFs.Long(Path.Join(battery, "power_now")) is long microwatts)
            watts = microwatts / 1e6;
        else if (SysFs.Long(Path.Join(battery, "current_now")) is long microamps &&
                 SysFs.Long(Path.Join(battery, "voltage_now")) is long microvolts)
            watts = microamps / 1e6 * (microvolts / 1e6);

        int? percent = SysFs.Long(Path.Join(battery, "capacity")) is long c ? (int)c : null;
        bool acOnline = ac ?? status != "Discharging";
        return new BatteryReading(true, acOnline, status == "Charging", Math.Abs(watts), percent);
    }
}
