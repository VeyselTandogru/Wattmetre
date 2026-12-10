namespace Wattmetre;

static class Program
{
    /// <summary>
    /// Komut satırı:
    ///   --data-dir &lt;klasör&gt;  ayarları ve geçmişi başka bir klasörde tut (taşınabilir kullanım)
    ///   --history             geçmiş grafikleri penceresini açılışta göster
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        bool openHistory = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data-dir" && i + 1 < args.Length) AppPaths.DataDir = Path.GetFullPath(args[++i]);
            else if (args[i] == "--history") openHistory = true;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(openHistory));
    }
}
