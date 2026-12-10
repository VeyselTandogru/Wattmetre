using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wattmetre;

/// <summary>Uygulamanın veri klasörü (ayarlar ve geçmiş). --data-dir ile değiştirilebilir.</summary>
static class AppPaths
{
    public static string DataDir { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wattmetre");

    /// <summary>Dosyayı önce geçici dosyaya yazıp sonra yerine koyar; yarım kalmış yazma eski veriyi bozmaz.</summary>
    public static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Bir günün tüketimi, tarife dilimine göre (gündüz, puant, gece).</summary>
sealed class DayRecord
{
    public double[] Kwh { get; set; } = new double[Tariff.Count];
    public double[] Tl { get; set; } = new double[Tariff.Count];

    /// <summary>O gün uygulamanın açık kaldığı (ölçüm yaptığı) süre, saniye.</summary>
    public double Seconds { get; set; }

    [JsonIgnore] public double TotalKwh => Kwh.Sum();
    [JsonIgnore] public double TotalTl => Tl.Sum();
}

/// <summary>Günlük tüketim kayıtları: %LOCALAPPDATA%\Wattmetre\history.json (Linux: ~/.local/share/Wattmetre)</summary>
sealed class HistoryStore
{
    public int Version { get; set; } = 1;

    /// <summary>Anahtar: yyyy-MM-dd (yerel tarih).</summary>
    public Dictionary<string, DayRecord> Days { get; set; } = new();

    static string FilePath => Path.Combine(AppPaths.DataDir, "history.json");

    public static string Key(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public DayRecord? Get(DateTime date) => Days.TryGetValue(Key(date), out var r) ? r : null;

    /// <summary>Ölçülen enerjiyi, ölçüldüğü günün ve dilimin kaydına ekler.</summary>
    public void Add(DateTime localTime, int period, double kwh, double tl, double seconds)
    {
        string key = Key(localTime);
        if (!Days.TryGetValue(key, out var record))
            Days[key] = record = new DayRecord();
        record.Kwh[period] += kwh;
        record.Tl[period] += tl;
        record.Seconds += seconds;
    }

    public static HistoryStore Load()
    {
        string path = FilePath;
        if (!File.Exists(path)) return new HistoryStore();
        try
        {
            var store = JsonSerializer.Deserialize(File.ReadAllText(path), WattmetreJson.Default.HistoryStore) ?? new HistoryStore();
            store.Days ??= new();
            foreach (var record in store.Days.Values)
            {
                if (record.Kwh is not { Length: Tariff.Count }) record.Kwh = new double[Tariff.Count];
                if (record.Tl is not { Length: Tariff.Count }) record.Tl = new double[Tariff.Count];
            }
            return store;
        }
        catch
        {
            // Bozuk dosyanın üzerine yazmamak için kenara al
            try { File.Move(path, path + $".bozuk-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true); } catch { }
            return new HistoryStore();
        }
    }

    public void Save()
    {
        try
        {
            var sorted = Days.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                             .ToDictionary(kv => kv.Key, kv => kv.Value);
            var snapshot = new HistoryStore { Version = Version, Days = sorted };
            AppPaths.WriteAtomic(FilePath, JsonSerializer.Serialize(snapshot, WattmetreJson.Default.HistoryStore));
        }
        catch { }
    }
}
