# Wattmetre

Bilgisayarın **anlık güç tüketimini (watt)** ve bunun **elektrik faturasına maliyetini (TL)** gösteren küçük bir Windows uygulaması. CachyOS ve diğer Linux dağıtımları için [terminalde çalışan ayrı bir sürümü](#cachyos--linux-sürümü) de var.

## Özellikler

- **Anlık toplam güç**: işlemci, ekran kartı ve diğer bileşenlerin dökümüyle birlikte
- **Son 3 dakikanın grafiği**: bileşenlere göre yığılmış alan grafiği
- **Elektrik maliyeti (TL)**: üç zamanlı tarifeye göre (gündüz / puant / gece), uygulama açıldığından beri ve tüm oturumların toplamı
- **Şu anki tüketimle saatlik maliyet**
- **Ekranın köşesinde küçük TL göstergesi**: her zaman üstte, odağı çalmaz, sürükleyerek taşınır, açılıp kapatılabilir
- **Günlük kayıt ve geçmiş grafikleri**: her günün tüketimi (TL, kWh, dilim bazında) kaydedilir; ayrı pencerede haftalık ve aylık yığılmış çubuk grafiklerle, özet kartlarıyla ve gün ayrıntısıyla gösterilir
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

## Geçmiş grafikleri

Uygulama açıkken ölçülen enerji, ölçüldüğü günün ve tarife diliminin kaydına eklenir; gece yarısını geçen oturumlar doğru güne bölünür. Kayıtlar uygulama kapanırken ve ayrıca dakikada bir diske yazılır (çökme ya da elektrik kesintisinde en fazla bir dakikalık veri kaybolur).

Geçmiş penceresi (alt satırdaki **Geçmiş grafikleri ›** bağlantısı ya da sağ tık menüsü):

- **Haftalık / Aylık** görünüm, **TL / kWh** birimi
- Önceki dönemlere gitme (‹ ›, ya da klavyede ← →), **Bugüne dön**
- Özet: toplam, günlük ortalama, en yüksek gün, ölçülen süre
- Gündüz / puant / gece dilimlerine göre yığılmış günlük çubuklar; bir günün üzerine gelince dilim dilim TL ve kWh ayrıntısı

## CachyOS / Linux sürümü

`linux/` klasöründeki ayrı sürüm terminalde çalışır. Ölçüm modeli, maliyet hesabı ve günlük kayıtlar Windows sürümüyle aynıdır. Tek bir dosyadır, .NET kurulumu gerektirmez.

| Bileşen | Kaynak |
|---|---|
| İşlemci | Çekirdeğin RAPL enerji sayaçları (`/sys/class/powercap/intel-rapl:*`); Intel ve AMD |
| Ekran kartı | NVIDIA NVML (`libnvidia-ml.so.1`, NVIDIA sürücüsüyle gelir). Kart uykudayken uyandırılmaz, 0 W sayılır |
| Pil ve adaptör | `/sys/class/power_supply` |

### Kurulum

```sh
tar xzf wattmetre-1.1.0-linux-x64.tar.gz
install -Dm755 wattmetre ~/.local/bin/wattmetre
sudo ~/.local/bin/wattmetre --rapl-izni   # işlemci ölçümü için, bir kez
~/.local/bin/wattmetre
```

Linux 5.10'dan beri RAPL sayaçlarını yalnızca root okuyabilir. `--rapl-izni` sayaçları okunabilir yapar ve her açılışta uygulanması için `/etc/udev/rules.d/99-wattmetre-rapl.rules` kuralını yazar. Bu, bilgisayardaki tüm kullanıcıların enerji sayaçlarını okumasına izin verir; çekirdek bunu yan kanal saldırılarına karşı varsayılan olarak kapatır. Kişisel bir bilgisayarda genellikle sorun değildir. Geri almak için kural dosyasını silip bilgisayarı yeniden başlat.

Uygulamayı `sudo` ile çalıştırma; kayıtlar root kullanıcısının klasörüne gider.

### Tuşlar

| Ekran | Tuşlar |
|---|---|
| Canlı ölçüm | `g` geçmiş grafikleri · `r` oturumu sıfırla · `q` çıkış |
| Geçmiş | `←` `→` önceki / sonraki dönem · `↑` `↓` gün seç · `h` haftalık · `a` aylık · `t` TL / kWh · `b` bugüne dön · `g` ya da `Esc` geri |

Geçmiş ekranında her gün, gündüz / puant / gece dilimlerine göre renklendirilmiş yatay bir çubuktur; seçili günün dilim dilim TL ve kWh dökümü altta görünür. `wattmetre --gecmis` doğrudan bu ekranla açılır.

### Arka planda kayıt

Günlük kayıt yalnızca wattmetre açıkken tutulur. Terminal kapalıyken de kayıt tutmak için systemd kullanıcı servisini kur:

```sh
install -Dm644 wattmetre.service ~/.config/systemd/user/wattmetre.service
systemctl --user enable --now wattmetre
```

Servis çalışırken açılan terminal arayüzü canlı ölçümü gösterir ve kaydı servise bırakır. Aynı anda yalnızca bir wattmetre kayıt tutar, çift sayım olmaz.

### Waybar

Köşedeki küçük TL göstergesinin Linux karşılığı:

```jsonc
"custom/wattmetre": {
    "exec": "~/.local/bin/wattmetre --waybar",
    "return-type": "json",
    "restart-interval": 5
}
```

Modülün `class` değeri o anki dilime göre `gunduz`, `puant`, `gece` ya da `pilde` olur; CSS ile renklendirilebilir.

### Veriler

Ayarlar ve kayıtlar `~/.local/share/Wattmetre/` klasöründedir (`settings.json`, `history.json`). Tarife fiyatları `settings.json` içindeki `Prices` dizisinden (gündüz, puant, gece) değiştirilebilir. Windows ve Linux kayıtları ayrı tutulur.

## Gereksinimler (Windows)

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

Linux sürümü (Windows'tan da derlenebilir):

```powershell
dotnet publish linux/Wattmetre.Linux.csproj -c Release -r linux-x64 -o dist-linux
```

Çıktı: `dist-linux/wattmetre` (kendi içinde .NET barındıran tek dosya, yaklaşık 13 MB)

## Kullanım ipuçları

- **Sağ tık**: her zaman üstte, oturumu sıfırla, geçmiş grafikleri, tarifeyi düzenle, küçük göstergeyi aç/kapa, kalibrasyonu sıfırla, nasıl ölçülüyor
- **"Ekranda göster" anahtarı**: köşedeki küçük TL göstergesini açar/kapatır
- **Küçük gösterge**: sürükleyerek taşı, çift tıklayınca ana pencere açılır, sağ tıkla geçmiş grafikleri ya da gizle
- **Veri dosyaları**: `%LOCALAPPDATA%\Wattmetre\settings.json` (ayarlar, toplamlar) ve `history.json` (günlük kayıtlar)
- **Komut satırı**: `--history` geçmiş penceresini açılışta gösterir; `--data-dir <klasör>` ayarları ve kayıtları başka bir klasörde tutar

## Kod yapısı

| Dosya | İçerik |
|---|---|
| `src/Sensors.cs` | RAPL (PDH), NVML ve pil okuyucuları |
| `src/MainForm.cs` | Ana pencere, çizim, ölçüm döngüsü, maliyet hesabı |
| `src/CostOverlay.cs` | Köşedeki küçük TL göstergesi |
| `src/Tariff.cs` | Üç zamanlı tarife dilimleri ve varsayılan fiyatlar |
| `src/TariffDialog.cs` | Tarife düzenleme penceresi |
| `src/HistoryStore.cs` | Günlük kayıtlar (`history.json`) ve veri klasörü |
| `src/HistoryForm.cs` | Haftalık / aylık geçmiş grafikleri penceresi |
| `src/Settings.cs` | Ayarların kaydedilmesi ve yüklenmesi |
| `src/JsonContext.cs` | Ayar ve kayıt dosyaları için JSON kodu (iki sürümde ortak) |
| `linux/Sensors.cs` | Linux: RAPL (powercap), NVML ve pil okuyucuları |
| `linux/Meter.cs` | Linux: ölçüm döngüsü, maliyet hesabı, kayıt kilidi, `--rapl-izni` |
| `linux/Tui.cs` | Linux: terminal arayüzü (canlı ölçüm ve geçmiş) |
| `linux/Headless.cs` | Linux: Waybar çıktısı ve arka plan kaydı |
| `linux/wattmetre.service` | Linux: systemd kullanıcı servisi |
