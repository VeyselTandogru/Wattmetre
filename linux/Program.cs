using System.Reflection;
using System.Runtime.Versioning;
using System.Text;

[assembly: SupportedOSPlatform("linux")]

namespace Wattmetre;

static class Program
{
    static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    static string Help => $"""
        wattmetre {Version} · bilgisayarın anlık güç tüketimi ve elektrik maliyeti (CachyOS / Linux)

        Kullanım:
          wattmetre                    terminal arayüzü (canlı ölçüm, g ile geçmiş grafikleri)
          wattmetre --gecmis           doğrudan geçmiş grafikleriyle açılır
          wattmetre --waybar           Waybar için her saniye bir JSON satırı yazar
          wattmetre --kayit            arayüzsüz çalışır, yalnızca günlük kayıt tutar (systemd servisi için)
          sudo wattmetre --rapl-izni   işlemci enerji sayaçlarını sudo'suz okunabilir yapar (bir kez)

        Seçenekler:
          --data-dir <klasör>          ayarlar ve kayıtlar için klasör (varsayılan ~/.local/share/Wattmetre)
          -v, --version                sürümü yazar
          -h, --help                   bu yardımı yazar
        """;

    static int Main(string[] args)
    {
        string mode = "tui";
        bool history = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--gecmis" or "--history": history = true; break;
                case "--waybar": mode = "waybar"; break;
                case "--kayit": mode = "kayit"; break;
                case "--rapl-izni": mode = "rapl"; break;
                case "--data-dir" when i + 1 < args.Length: AppPaths.DataDir = Path.GetFullPath(args[++i]); break;
                case "--sysfs" when i + 1 < args.Length: SysFs.Root = Path.GetFullPath(args[++i]); break; // deneme için
                case "-v" or "--version": Console.WriteLine($"wattmetre {Version}"); return 0;
                case "-h" or "--help": Console.WriteLine(Help); return 0;
                default:
                    Console.Error.WriteLine($"Bilinmeyen seçenek: {args[i]}");
                    Console.Error.WriteLine();
                    Console.Error.WriteLine(Help);
                    return 2;
            }
        }

        Console.OutputEncoding = new UTF8Encoding(false);
        if (mode == "rapl") return RaplSetup.Run();

        using var meter = new Meter();
        return mode switch
        {
            "waybar" => Headless.Run(meter, waybar: true),
            "kayit" => Headless.Run(meter, waybar: false),
            _ => new Tui(meter, history).Run(),
        };
    }
}
