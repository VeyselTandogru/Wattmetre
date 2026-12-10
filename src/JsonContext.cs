using System.Text.Json.Serialization;

namespace Wattmetre;

/// <summary>
/// Ayar ve geçmiş dosyaları için derleme zamanında üretilen JSON kodu.
/// Yansıma kullanmadığı için Linux'taki kırpılmış (trimmed) tek dosyalık derlemede de çalışır.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(HistoryStore))]
partial class WattmetreJson : JsonSerializerContext
{
}
