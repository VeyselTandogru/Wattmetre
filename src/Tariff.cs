namespace Wattmetre;

/// <summary>
/// Mesken üç zamanlı tarife dilimleri. Türkiye'de konut tarifesi ulusaldır;
/// Ankara (Başkent EDAŞ bölgesi) için de aynı fiyatlar geçerlidir.
/// </summary>
static class Tariff
{
    public const int Count = 3;
    public const int Gunduz = 0, Puant = 1, Gece = 2;

    /// <summary>
    /// EPDK 4 Nisan 2026 mesken üç zamanlı tarifesi, vergiler dahil (TL/kWh).
    /// (aktif enerji × 1,05 ETV + 2,4249 dağıtım) × 1,10 KDV.
    /// Temmuz ve Ekim 2026'da değişmedi.
    /// </summary>
    public static readonly double[] DefaultPrices = { 4.9204, 6.9958, 3.2607 };

    public static readonly string[] Names = { "Gündüz", "Puant", "Gece" };
    public static readonly string[] Hours = { "06–17", "17–22", "22–06" };

    public static int PeriodAt(DateTime localTime)
    {
        int h = localTime.Hour;
        if (h >= 6 && h < 17) return Gunduz;
        if (h >= 17 && h < 22) return Puant;
        return Gece;
    }
}
