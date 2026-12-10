# Wattmetre

Bilgisayarın **anlık güç tüketimini (watt)** ve bunun **elektrik faturasına maliyetini (TL)** gösteren küçük bir Windows uygulaması.

## Özellikler

- **Anlık toplam güç**: işlemci, ekran kartı ve diğer bileşenlerin dökümüyle birlikte
- **Son 3 dakikanın grafiği**: bileşenlere göre yığılmış alan grafiği
- **Elektrik maliyeti (TL)**: üç zamanlı tarifeye göre (gündüz / puant / gece), uygulama açıldığından beri ve tüm oturumların toplamı
- **Şu anki tüketimle saatlik maliyet**
- **Ekranın köşesinde küçük TL göstergesi**: her zaman üstte, odağı çalmaz, sürükleyerek taşınır, açılıp kapatılabilir
- Tarife fiyatları uygulama içinden düzenlenebilir (sağ tık → *Tarifeyi düzenle…*)
- Koyu tema, yüksek DPI desteği; sürücü ya da yönetici izni gerektirmez

## Nasıl ölçülüyor?

| Bileşen | Kaynak | Tür |
|---|---|---|
| İşlemci | Windows "Energy Meter" performans sayaçları (Intel RAPL) | Gerçek ölçüm |
| Ekran kartı | NVIDIA NVML (`nvml.dll`, sürücüyle gelir) | Gerçek ölçüm |
| Pil | `CallNtPowerInformation` ile pilin bildirdiği şarj/deşarj hızı | Gerçek ölçüm |
| Diğer bileşenler (ekran, RAM, SSD, fanlar…) | Varsayılan 12 W; bilgisayar pildeyken pil ölçümüyle kalibre edilir | Tahmin |
| Prizden çekilen güç | Sistem gücü ÷ %88 adaptör verimi | Tahmin |

İşlemci ve ekran kartı değerleri doğrudan donanımın kendi sensörlerinden gelir. "Diğer bileşenler" ve adaptör kaybı tahmin olduğu için toplam değerde prizdeyken yaklaşık **±%10–20** sapma beklenebilir. Kesin değer için priz tipi bir enerji ölçer gerekir.

## Elektrik maliyeti

Varsayılan fiyatlar EPDK'nın **4 Nisan 2026** mesken üç zamanlı tarifesidir. Fiyatlara %5 Elektrik Tüketim Vergisi ve %10 KDV dahildir, aylık sabit sayaç bedeli dahil değildir:

| Dilim | Saat | TL/kWh |
|---|---|---|
| Gündüz | 06:00–17:00 | 4,9204 |
| Puant | 17:00–22:00 | 6,9958 |
| Gece | 22:00–06:00 | 3,2607 |

Konut tarifesi Türkiye genelinde aynıdır. Hesap şöyle yapılır: prizden çekilen tahmini güç her saniye o anki dilimin fiyatıyla çarpılır. Pildeyken prizden çekiş olmadığı için maliyet işlemez; o enerji daha sonra şarj sırasında sayılır.

Tarife değişirse ya da faturandaki fiyat farklıysa fiyatları uygulamadan güncelleyebilirsin. Yıllık tüketimi limiti aşan haneler (2026'da 4.000 kWh, 2027'de 3.000 kWh) Son Kaynak Tedarik Tarifesi'ne geçer ve farklı fiyat öder.

## Gereksinimler

- Windows 10 / 11 (64 bit)
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- İşlemci ölçümü için "Energy Meter" sayaçlarını sunan bir sistem (çoğu yeni Intel dizüstü)
- Ekran kartı ölçümü için NVIDIA sürücüsü (isteğe bağlı)

Intel Core i7-11800H ve GeForce RTX 3060 Laptop GPU üzerinde test edildi.

## Derleme

```powershell
dotnet publish src/Wattmetre.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

Çıktı: `dist/Wattmetre.exe`

## Kullanım ipuçları

- **Sağ tık**: her zaman üstte, oturumu sıfırla, tarifeyi düzenle, küçük göstergeyi aç/kapa, kalibrasyonu sıfırla, nasıl ölçülüyor
- **"Ekranda göster" anahtarı**: köşedeki küçük TL göstergesini açar/kapatır
- **Küçük gösterge**: sürükleyerek taşı, çift tıklayınca ana pencere açılır, sağ tıklayınca gizlenir
- **Ayarlar ve toplamlar**: `%LOCALAPPDATA%\Wattmetre\settings.json`

## Kod yapısı

| Dosya | İçerik |
|---|---|
| `src/Sensors.cs` | RAPL (PDH), NVML ve pil okuyucuları |
| `src/MainForm.cs` | Ana pencere, çizim, ölçüm döngüsü, maliyet hesabı |
| `src/CostOverlay.cs` | Köşedeki küçük TL göstergesi |
| `src/Tariff.cs` | Üç zamanlı tarife dilimleri ve varsayılan fiyatlar |
| `src/TariffDialog.cs` | Tarife düzenleme penceresi |
| `src/Settings.cs` | Ayarların kaydedilmesi ve yüklenmesi |
