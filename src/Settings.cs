using System.Text.Json;

namespace Wattmetre;

sealed class Settings
{
    public const double DefaultOtherW = 12.0;

    /// <summary>Doğrudan ölçülemeyen bileşenlerin (ekran, RAM, SSD, fan…) tahmini gücü.</summary>
    public double OtherW { get; set; } = DefaultOtherW;

    /// <summary>OtherW pil ölçümüyle en az bir kez kalibre edildi mi?</summary>
    public bool Calibrated { get; set; }

    public bool TopMost { get; set; }

    /// <summary>Ekranın köşesindeki küçük TL göstergesi açık mı, nerede?</summary>
    public bool OverlayEnabled { get; set; } = true;
    public int? OverlayX { get; set; }
    public int? OverlayY { get; set; }

    /// <summary>Gündüz, puant, gece birim fiyatları (TL/kWh, vergiler dahil).</summary>
    public double[] Prices { get; set; } = (double[])Tariff.DefaultPrices.Clone();

    /// <summary>Tüm oturumların toplamı (dilim başına), uygulama kapatılıp açılsa da korunur.</summary>
    public double[] TotalKwh { get; set; } = new double[Tariff.Count];
    public double[] TotalTl { get; set; } = new double[Tariff.Count];
    public DateTime TotalSince { get; set; } = DateTime.Now;

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Wattmetre", "settings.json");

    public static Settings Load()
    {
        Settings s = new();
        try
        {
            if (File.Exists(FilePath))
                s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { }

        if (s.Prices is not { Length: Tariff.Count }) s.Prices = (double[])Tariff.DefaultPrices.Clone();
        if (s.TotalKwh is not { Length: Tariff.Count } || s.TotalTl is not { Length: Tariff.Count })
        {
            s.TotalKwh = new double[Tariff.Count];
            s.TotalTl = new double[Tariff.Count];
            s.TotalSince = DateTime.Now;
        }
        return s;
    }

    public void ResetTotals()
    {
        TotalKwh = new double[Tariff.Count];
        TotalTl = new double[Tariff.Count];
        TotalSince = DateTime.Now;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
