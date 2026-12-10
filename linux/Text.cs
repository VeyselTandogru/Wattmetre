using System.Globalization;
using System.Text;

namespace Wattmetre;

/// <summary>Türkçe sayı ve tarih biçimleri (ICU'suz derlemede de doğru çalışsın diye elle).</summary>
static class Tr
{
    public static readonly NumberFormatInfo Num = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };

    static readonly string[] Months =
        { "Ocak", "Şubat", "Mart", "Nisan", "Mayıs", "Haziran", "Temmuz", "Ağustos", "Eylül", "Ekim", "Kasım", "Aralık" };
    static readonly string[] DayNames = { "Pazar", "Pazartesi", "Salı", "Çarşamba", "Perşembe", "Cuma", "Cumartesi" };
    static readonly string[] DayShort = { "Paz", "Pzt", "Sal", "Çar", "Per", "Cum", "Cmt" };

    public static string F(double v, string format) => v.ToString(format, Num);
    public static string W(double watts) => F(watts, "0.0") + " W";
    public static string W0(double watts) => F(watts, "0") + " W";
    public static string Money(double tl) => F(tl, tl < 10 ? "0.000" : "0.00") + " TL";
    public static string Money2(double tl) => F(tl, "0.00") + " TL";
    public static string Kwh(double kwh) => F(kwh, kwh < 1 ? "0.000" : "0.00") + " kWh";

    public static string Month(DateTime d) => Months[d.Month - 1];
    public static string Day(DateTime d) => DayNames[(int)d.DayOfWeek];
    public static string DayAbbr(DateTime d) => DayShort[(int)d.DayOfWeek];

    /// <summary>8 Aralık 2026</summary>
    public static string Date(DateTime d) => $"{d.Day} {Month(d)} {d.Year}";

    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} sa {t.Minutes} dk" : $"{t.Minutes} dk";
    }

    public static string WeekLabel(DateTime start, DateTime end)
    {
        if (start.Month == end.Month && start.Year == end.Year) return $"{start.Day} – {Date(end)}";
        if (start.Year == end.Year) return $"{start.Day} {Month(start)} – {Date(end)}";
        return $"{Date(start)} – {Date(end)}";
    }
}

/// <summary>ANSI renkleri (24 bit). Ana metin terminalin kendi rengindedir; açık temada da okunur.</summary>
static class Ansi
{
    public const string Reset = "\e[0m";
    public const string Bold = "\e[1m";
    public const string Reverse = "\e[7m";

    public static string Rgb(int r, int g, int b) => $"\e[38;2;{r};{g};{b}m";

    public static readonly string Text2 = Rgb(152, 159, 170);
    public static readonly string Text3 = Rgb(110, 116, 128);
    public static readonly string Track = Rgb(58, 63, 75);
    public static readonly string Cpu = Rgb(77, 154, 255);
    public static readonly string Gpu = Rgb(118, 185, 0);
    public static readonly string Other = Rgb(128, 134, 148);
    public static readonly string Charge = Rgb(242, 184, 75);
    public static readonly string Ac = Rgb(88, 204, 122);
    public static readonly string Amber = Rgb(242, 184, 75);

    /// <summary>Gündüz, puant, gece: Windows sürümündeki grafikle aynı renkler.</summary>
    public static readonly string[] Periods = { Rgb(0x33, 0x8c, 0xed), Rgb(0xe7, 0x66, 0x24), Rgb(0x00, 0xa8, 0x88) };
}

/// <summary>Renkli parçalardan oluşan bir ekran satırı; görünen genişliği bilir, taşanı keser.</summary>
sealed class Line
{
    readonly List<(string Text, string Style)> _parts = new();

    public int Width { get; private set; }

    public Line Add(string text, string style = "")
    {
        if (text.Length == 0) return this;
        _parts.Add((text, style));
        Width += text.Length;
        return this;
    }

    public Line At(int column) => column > Width ? Add(new string(' ', column - Width)) : this;

    /// <summary>Metni sağ kenarı <paramref name="right"/> sütununa denk gelecek şekilde ekler.</summary>
    public Line Right(int right, string text, string style = "")
    {
        int start = right - text.Length;
        if (Width > 0 && start <= Width) start = Width + 1;
        return At(start).Add(text, style);
    }

    public Line Append(Line other)
    {
        foreach (var (text, style) in other._parts) Add(text, style);
        return this;
    }

    public void Render(StringBuilder sb, int maxWidth)
    {
        int used = 0;
        foreach (var (text, style) in _parts)
        {
            if (used >= maxWidth) break;
            string t = used + text.Length > maxWidth ? text[..(maxWidth - used)] : text;
            if (style.Length > 0) sb.Append(style).Append(t).Append(Ansi.Reset);
            else sb.Append(t);
            used += t.Length;
        }
    }
}

/// <summary>Toplam watt için üç satırlık büyük rakamlar.</summary>
static class BigDigits
{
    static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['0'] = new[] { "█▀█", "█ █", "▀▀▀" },
        ['1'] = new[] { "▀█ ", " █ ", "▀▀▀" },
        ['2'] = new[] { "▀▀█", "█▀▀", "▀▀▀" },
        ['3'] = new[] { "▀▀█", " ▀█", "▀▀▀" },
        ['4'] = new[] { "█ █", "▀▀█", "  ▀" },
        ['5'] = new[] { "█▀▀", "▀▀█", "▀▀▀" },
        ['6'] = new[] { "█▀▀", "█▀█", "▀▀▀" },
        ['7'] = new[] { "▀▀█", "  █", "  ▀" },
        ['8'] = new[] { "█▀█", "█▀█", "▀▀▀" },
        ['9'] = new[] { "█▀█", "▀▀█", "▀▀▀" },
        [','] = new[] { " ", " ", "▀" },
        ['-'] = new[] { "   ", "▀▀▀", "   " },
    };

    public static string[] Render(string text)
    {
        var rows = new StringBuilder[3] { new(), new(), new() };
        foreach (char ch in text)
        {
            if (!Glyphs.TryGetValue(ch, out var g)) continue;
            for (int r = 0; r < 3; r++)
            {
                if (rows[r].Length > 0) rows[r].Append(' ');
                rows[r].Append(g[r]);
            }
        }
        return rows.Select(r => r.ToString()).ToArray();
    }
}
