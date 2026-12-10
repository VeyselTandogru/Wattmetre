using System.Text.RegularExpressions;

namespace Wattmetre;

/// <summary>
/// Ölçüm döngüsü, güç modeli ve maliyet hesabı (Windows sürümündeki MainForm.Tick ile aynı model).
/// Aynı anda birden fazla wattmetre açıksa yalnızca biri günlük kayıt tutar (kayit.lock), çift sayım olmaz.
/// </summary>
sealed class Meter : IDisposable
{
    public const double AdapterEfficiency = 0.88; // prizden çekiş tahmini için
    const int CalibrationDelaySec = 15;           // fişten çekildikten sonra beklenecek süre
    const int RecentLen = 600;

    public readonly RaplSensor Rapl = new();
    public readonly NvidiaSensor Gpu = new();
    readonly BatterySensor _battery = new();
    readonly FileStream? _lock;

    public Settings Settings { get; } = Settings.Load();
    public HistoryStore Days { get; private set; } = HistoryStore.Load();
    public string CpuName { get; } = ReadCpuName();

    /// <summary>Günlük kaydı bu örnek mi tutuyor?</summary>
    public bool Recording => _lock is not null;

    public RaplSensor.Reading? Cpu { get; private set; }
    public double? GpuW { get; private set; }
    public BatteryReading Battery { get; private set; } = new(false, true, false, 0, null);
    public bool OnBattery => Battery is { Present: true, AcOnline: false };
    public double ChargeW { get; private set; }
    public double TotalW { get; private set; }
    public double WallW { get; private set; }
    public bool HasSample { get; private set; }

    public readonly List<double> Recent = new();
    public double SumW { get; private set; }
    public double MaxW { get; private set; }
    public int Count { get; private set; }

    // Maliyet (uygulama açıldığından / oturum sıfırlandığından beri), dilim başına
    public readonly double[] SesKwh = new double[Tariff.Count];
    public readonly double[] SesTl = new double[Tariff.Count];
    public DateTime SessionStart { get; private set; } = DateTime.Now;

    long _lastTickMs;
    int _secondsOnBattery, _ticks;
    double _cpuGpuEma = double.NaN;
    DateTime _lastReload = DateTime.Now;

    public Meter()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            // Linux'ta FileShare.None tavsiye niteliğinde bir dosya kilidi (flock) alır
            _lock = new FileStream(Path.Join(AppPaths.DataDir, "kayit.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _lock = null; // başka bir örnek kayıt tutuyor
        }
    }

    public void Tick()
    {
        long now = Environment.TickCount64;
        double dt = _lastTickMs == 0 ? 1.0 : Math.Clamp((now - _lastTickMs) / 1000.0, 0.1, 5.0);
        _lastTickMs = now;

        Cpu = Rapl.Read();
        GpuW = Gpu.Read();
        Battery = _battery.Read();

        double cpu = Cpu is { } c ? c.PackageW + c.DramW : 0;
        double gpu = GpuW ?? 0;
        bool onBattery = OnBattery;
        ChargeW = Battery is { AcOnline: true, Charging: true } b ? b.PowerW : 0;

        // Pildeyken gerçek toplam çekiş biliniyor → "diğer bileşenler" payını öğren.
        // Pilin bildirdiği değer gecikmeli/ortalamalı geldiği için CPU+GPU'yu da yumuşatıyoruz.
        _secondsOnBattery = onBattery ? _secondsOnBattery + 1 : 0;
        _cpuGpuEma = double.IsNaN(_cpuGpuEma) ? cpu + gpu : _cpuGpuEma + 0.1 * (cpu + gpu - _cpuGpuEma);
        if (onBattery && Battery.PowerW > 0.05 && _secondsOnBattery >= CalibrationDelaySec && Cpu is not null)
        {
            double residual = Math.Clamp(Battery.PowerW - _cpuGpuEma, 1, 80);
            if (!Settings.Calibrated)
            {
                Settings.OtherW = residual;
                Settings.Calibrated = true;
            }
            else
            {
                Settings.OtherW += 0.02 * (residual - Settings.OtherW);
            }
        }

        TotalW = cpu + gpu + Settings.OtherW + ChargeW;
        HasSample = true;
        Recent.Add(TotalW);
        if (Recent.Count > RecentLen) Recent.RemoveAt(0);
        SumW += TotalW;
        Count++;
        MaxW = Math.Max(MaxW, TotalW);

        // Maliyet: prizden çekilen tahmini güç × o anki tarife diliminin fiyatı.
        // Pildeyken prizden çekiş yok; harcanan enerji daha sonra şarj sırasında sayılır.
        WallW = onBattery ? 0 : TotalW / AdapterEfficiency;
        var localNow = DateTime.Now;
        int period = Tariff.PeriodAt(localNow);
        double kwh = WallW * dt / 3_600_000.0;
        double tl = kwh * Settings.Prices[period];
        SesKwh[period] += kwh;
        SesTl[period] += tl;

        if (Recording)
        {
            Settings.TotalKwh[period] += kwh;
            Settings.TotalTl[period] += tl;
            Days.Add(localNow, period, kwh, tl, dt); // gece yarısını geçen oturumlar doğru güne yazılır
            if (++_ticks % 60 == 0) Save();         // kapanışta da kaydedilir
        }
        else if ((localNow - _lastReload).TotalSeconds >= 30)
        {
            ReloadDays();
        }
    }

    /// <summary>Kaydı başka bir örnek tutuyorsa güncel geçmişi diskten oku.</summary>
    public void ReloadDays()
    {
        if (Recording) return;
        Days = HistoryStore.Load();
        _lastReload = DateTime.Now;
    }

    public void ResetSession()
    {
        Recent.Clear();
        SumW = MaxW = 0;
        Count = 0;
        Array.Clear(SesKwh);
        Array.Clear(SesTl);
        SessionStart = DateTime.Now;
    }

    public void Save()
    {
        if (!Recording) return;
        Settings.Save();
        Days.Save();
    }

    public void Dispose()
    {
        Save();
        Gpu.Dispose();
        _lock?.Dispose();
    }

    static string ReadCpuName()
    {
        try
        {
            string? line = File.ReadLines(SysFs.P("/proc/cpuinfo"))
                .FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
            if (line is null) return "İşlemci";
            string s = line[(line.IndexOf(':') + 1)..];
            s = Regex.Replace(s, @"\((R|TM)\)", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"@.*$", "");
            s = Regex.Replace(s, @"\b\d+(st|nd|rd|th) Gen\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\b(Intel|AMD|CPU|Processor|with Radeon Graphics|\d+-Core)\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > 0 ? s : "İşlemci";
        }
        catch
        {
            return "İşlemci";
        }
    }
}

/// <summary>
/// "sudo wattmetre --rapl-izni": RAPL enerji sayaçlarını root olmayan kullanıcılar için okunabilir yapar
/// (hemen ve bir udev kuralıyla her açılışta).
/// </summary>
static class RaplSetup
{
    const string RulePath = "/etc/udev/rules.d/99-wattmetre-rapl.rules";
    const string Rule =
        "# Wattmetre: RAPL enerji sayaçlarını (energy_uj) tüm kullanıcılar okuyabilsin\n" +
        "ACTION==\"add\", SUBSYSTEM==\"powercap\", KERNEL==\"intel-rapl:*\", RUN+=\"/usr/bin/chmod o+r /sys%p/energy_uj\"\n";

    public static int Run()
    {
        if (!Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine("Bu adım yönetici izni ister. Şöyle çalıştır:");
            Console.Error.WriteLine($"  sudo {Environment.ProcessPath} --rapl-izni");
            return 1;
        }

        int count = 0;
        foreach (string dir in SysFs.Dirs(SysFs.P("/sys/class/powercap")))
        {
            if (!Path.GetFileName(dir).StartsWith("intel-rapl:", StringComparison.Ordinal)) continue;
            string file = Path.Join(dir, "energy_uj");
            if (!File.Exists(file)) continue;
            File.SetUnixFileMode(file, File.GetUnixFileMode(file) | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            count++;
        }
        if (count == 0)
        {
            Console.Error.WriteLine("RAPL enerji sayacı bulunamadı (/sys/class/powercap/intel-rapl:*). Hiçbir şey değiştirilmedi.");
            return 1;
        }

        File.WriteAllText(RulePath, Rule);
        Console.WriteLine($"Tamam: {count} enerji sayacı okunabilir yapıldı.");
        Console.WriteLine($"Her açılışta uygulanması için kural yazıldı: {RulePath}");
        Console.WriteLine();
        Console.WriteLine("Not: Bu, bilgisayardaki tüm kullanıcıların işlemci enerji sayaçlarını okumasına izin verir.");
        Console.WriteLine("Çekirdek bunu yan kanal saldırılarına karşı varsayılan olarak kapatır; kişisel bir bilgisayarda");
        Console.WriteLine("genellikle sorun değildir. Geri almak için:");
        Console.WriteLine($"  sudo rm {RulePath}   (ve bilgisayarı yeniden başlat)");
        return 0;
    }
}
