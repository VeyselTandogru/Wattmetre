using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Wattmetre;

/// <summary>
/// Arayüzsüz çalışma: --waybar (her saniye Waybar için bir JSON satırı) ve
/// --kayit (yalnızca günlük kayıt; systemd kullanıcı servisi için).
/// </summary>
static class Headless
{
    static readonly JsonWriterOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static readonly string[] PeriodClasses = { "gunduz", "puant", "gece" };

    public static int Run(Meter m, bool waybar)
    {
        if (!waybar && !m.Recording)
        {
            Console.Error.WriteLine("Başka bir wattmetre zaten günlük kayıt tutuyor; ikinci bir kayıt açılmadı.");
            return 1;
        }

        using var quit = new ManualResetEventSlim();
        void Stop(PosixSignalContext c) { c.Cancel = true; quit.Set(); }
        using var sigInt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var sigHup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Stop);

        using var stdout = waybar ? Console.OpenStandardOutput() : Stream.Null;
        try
        {
            do
            {
                m.Tick();
                if (waybar && !WriteWaybar(m, stdout)) break; // çubuk kapandı
            }
            while (!quit.Wait(1000));
        }
        finally
        {
            m.Save();
        }
        return 0;
    }

    static bool WriteWaybar(Meter m, Stream stdout)
    {
        int p = Tariff.PeriodAt(DateTime.Now);
        double session = m.SesTl.Sum();

        var tooltip = new List<string>
        {
            m.OnBattery
                ? $"Pilde, maliyet işlemiyor  ·  {Tr.W0(m.TotalW)}"
                : $"{Tariff.Names[p]}  ·  {Tr.Money(m.WallW / 1000.0 * m.Settings.Prices[p])}/sa  ·  {Tr.W0(m.TotalW)}",
            $"Bu oturum: {Tr.Money(session)}  ·  {Tr.Kwh(m.SesKwh.Sum())}  ·  {Tr.Duration((DateTime.Now - m.SessionStart).TotalSeconds)}",
        };
        if (m.Days.Get(DateTime.Today) is { } today)
            tooltip.Add($"Bugün: {Tr.Money2(today.TotalTl)}  ·  {Tr.Kwh(today.TotalKwh)}");
        string parts = $"İşlemci {(m.Cpu is { } c ? Tr.W(c.PackageW + c.DramW) : "—")}";
        if (m.Gpu.Present) parts += $"  ·  Ekran kartı {(m.GpuW is double g ? Tr.W(g) : "—")}";
        parts += $"  ·  Diğer ≈ {Tr.W(m.Settings.OtherW)}";
        tooltip.Add(parts);
        string cls = m.OnBattery ? "pilde" : PeriodClasses[p];

        try
        {
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer, JsonOptions))
            {
                json.WriteStartObject();
                json.WriteString("text", $"⚡ {Tr.Money(session)}");
                json.WriteString("tooltip", string.Join("\n", tooltip));
                json.WriteString("class", cls);
                json.WriteString("alt", cls);
                json.WriteEndObject();
            }
            buffer.WriteByte((byte)'\n');
            buffer.Position = 0;
            buffer.CopyTo(stdout);
            stdout.Flush();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
