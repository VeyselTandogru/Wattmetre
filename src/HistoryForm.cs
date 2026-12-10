using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Wattmetre;

/// <summary>
/// Günlük tüketim geçmişi: haftalık / aylık yığılmış çubuk grafik (gündüz, puant, gece),
/// özet kartları ve gün üzerine gelince ayrıntı.
/// </summary>
sealed class HistoryForm : Form
{
    enum ViewMode { Week, Month }

    static readonly Color Bg = Color.FromArgb(19, 21, 26);
    static readonly Color PanelBg = Color.FromArgb(27, 30, 37);
    static readonly Color TooltipBg = Color.FromArgb(36, 40, 49);
    static readonly Color GridColor = Color.FromArgb(43, 47, 56);
    static readonly Color AxisColor = Color.FromArgb(72, 77, 88);
    static readonly Color Text1 = Color.FromArgb(236, 238, 241);
    static readonly Color Text2 = Color.FromArgb(152, 159, 170);
    static readonly Color Text3 = Color.FromArgb(104, 110, 121);
    static readonly Color SegBg = Color.FromArgb(31, 34, 42);
    static readonly Color SegActive = Color.FromArgb(58, 63, 75);

    /// <summary>
    /// Dilim renkleri (gündüz, puant, gece): koyu tema kategorik sırası mavi, turuncu, turkuaz.
    /// Koyu yüzeyde renk körlüğü ayrımı ve kontrast kontrollerinden geçti.
    /// </summary>
    static readonly Color[] PeriodColors =
    {
        Color.FromArgb(0x33, 0x8c, 0xed),
        Color.FromArgb(0xe7, 0x66, 0x24),
        Color.FromArgb(0x00, 0xa8, 0x88),
    };

    const float BarMaxWidth = 24, SegmentGap = 2, BarRadius = 4;

    readonly Font _fTitle = new("Segoe UI Semibold", 20, GraphicsUnit.Pixel);
    readonly Font _fNav = new("Segoe UI Semibold", 15, GraphicsUnit.Pixel);
    readonly Font _fSeg = new("Segoe UI Semibold", 12.5f, GraphicsUnit.Pixel);
    readonly Font _fArrow = new("Segoe UI Semibold", 17, GraphicsUnit.Pixel);
    readonly Font _fTile = new("Segoe UI Semibold", 20, GraphicsUnit.Pixel);
    readonly Font _fLabel = new("Segoe UI Semibold", 13, GraphicsUnit.Pixel);
    readonly Font _fBody = new("Segoe UI", 12.5f, GraphicsUnit.Pixel);
    readonly Font _fSmall = new("Segoe UI", 11.5f, GraphicsUnit.Pixel);
    readonly Font _fSmallBold = new("Segoe UI Semibold", 11.5f, GraphicsUnit.Pixel);
    readonly StringFormat _sf;

    readonly HistoryStore _store;
    readonly CultureInfo _tr = CultureInfo.GetCultureInfo("tr-TR");
    readonly CultureInfo _ci = CultureInfo.CurrentCulture;
    readonly System.Windows.Forms.Timer _refresh = new() { Interval = 2000 };
    readonly List<(RectangleF Rect, Action Click)> _hits = new();

    ViewMode _mode = ViewMode.Week;
    bool _kwh;
    DateTime _anchor = DateTime.Today;
    int _hover = -1;
    RectangleF _plot;
    int _barCount;

    public HistoryForm(HistoryStore store, Icon? icon)
    {
        _store = store;
        _sf = (StringFormat)StringFormat.GenericTypographic.Clone();
        _sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;

        Text = "Wattmetre · Tüketim geçmişi";
        if (icon is not null) Icon = icon;
        BackColor = Bg;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        float s = DeviceDpi / 96f;
        ClientSize = new Size((int)(780 * s), (int)(540 * s));
        var frame = Size - ClientSize;
        MinimumSize = new Size((int)(620 * s) + frame.Width, (int)(440 * s) + frame.Height);

        // Bugünün çubuğu canlı güncellensin
        _refresh.Tick += (_, _) => { if (WindowState != FormWindowState.Minimized) Invalidate(); };
        _refresh.Start();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
        int caption = Bg.R | (Bg.G << 8) | (Bg.B << 16);
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refresh.Stop();
        _refresh.Dispose();
        base.OnFormClosed(e);
    }

    // ───────────────────────────── Dönem ─────────────────────────────

    (DateTime Start, int Count) Range()
    {
        if (_mode == ViewMode.Week)
        {
            var d = _anchor.Date;
            int offset = ((int)d.DayOfWeek + 6) % 7; // hafta pazartesi başlar
            return (d.AddDays(-offset), 7);
        }
        var first = new DateTime(_anchor.Year, _anchor.Month, 1);
        return (first, DateTime.DaysInMonth(first.Year, first.Month));
    }

    bool ContainsToday()
    {
        var (start, count) = Range();
        return DateTime.Today >= start && DateTime.Today < start.AddDays(count);
    }

    void Shift(int direction)
    {
        if (direction > 0 && ContainsToday()) return; // geleceğe gitme
        _anchor = _mode == ViewMode.Week ? _anchor.AddDays(7 * direction) : _anchor.AddMonths(direction);
        _hover = -1;
        Invalidate();
    }

    string PeriodLabel(DateTime start, int count)
    {
        if (_mode == ViewMode.Month) return start.ToString("MMMM yyyy", _tr);
        var end = start.AddDays(count - 1);
        if (start.Month == end.Month && start.Year == end.Year)
            return $"{start.Day} – {end.ToString("d MMMM yyyy", _tr)}";
        if (start.Year == end.Year)
            return $"{start.ToString("d MMMM", _tr)} – {end.ToString("d MMMM yyyy", _tr)}";
        return $"{start.ToString("d MMMM yyyy", _tr)} – {end.ToString("d MMMM yyyy", _tr)}";
    }

    // ───────────────────────────── Biçimlendirme ─────────────────────────────

    string Money(double tl) => tl.ToString("0.00", _ci) + " TL";
    string Kwh(double kwh) => kwh.ToString(kwh < 1 ? "0.000" : "0.00", _ci) + " kWh";
    string Primary(double tl, double kwh) => _kwh ? Kwh(kwh) : Money(tl);
    string Secondary(double tl, double kwh) => _kwh ? Money(tl) : Kwh(kwh);
    double Value(DayRecord r) => _kwh ? r.TotalKwh : r.TotalTl;
    double Value(DayRecord r, int period) => _kwh ? r.Kwh[period] : r.Tl[period];

    static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} sa {t.Minutes} dk" : $"{t.Minutes} dk";
    }

    // ───────────────────────────── Çizim ─────────────────────────────

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.ScaleTransform(s, s);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Bg);
        _hits.Clear();

        float width = ClientSize.Width / s, height = ClientSize.Height / s;
        const float P = 24;
        var (start, count) = Range();
        var today = DateTime.Today;
        bool current = ContainsToday();

        // ── Başlık ve seçiciler ──
        DrawText(g, "Tüketim geçmişi", _fTitle, Text1, P, 16);
        float right = Segmented(g, width - P, 17, new[] { "TL", "kWh" }, _kwh ? 1 : 0, i => { _kwh = i == 1; Invalidate(); });
        Segmented(g, right - 10, 17, new[] { "Haftalık", "Aylık" }, _mode == ViewMode.Week ? 0 : 1, i =>
        {
            _mode = i == 0 ? ViewMode.Week : ViewMode.Month;
            _hover = -1;
            Invalidate();
        });

        // ── Dönem gezinme ──
        float ny = 62, nx = P;
        nx = ArrowButton(g, nx, ny, "‹", true, () => Shift(-1)) + 12;
        string label = PeriodLabel(start, count);
        DrawText(g, label, _fNav, Text1, nx, ny + 5);
        nx += Measure(g, label, _fNav) + 12;
        nx = ArrowButton(g, nx, ny, "›", !current, () => Shift(1)) + 16;
        if (!current)
        {
            const string back = "Bugüne dön";
            DrawText(g, back, _fSmallBold, Text2, nx, ny + 8);
            float bw = Measure(g, back, _fSmallBold);
            using (var pen = new Pen(Text3, 1)) g.DrawLine(pen, nx, ny + 23, nx + bw, ny + 23);
            _hits.Add((new RectangleF(nx - 4, ny, bw + 8, 30), () => { _anchor = DateTime.Today; _hover = -1; Invalidate(); }));
        }

        // ── Özet kartları ──
        double totTl = 0, totKwh = 0, seconds = 0, maxValue = -1;
        int recordedDays = 0;
        DateTime? maxDay = null;
        for (int i = 0; i < count; i++)
        {
            var d = start.AddDays(i);
            if (d > today) break;
            var r = _store.Get(d);
            if (r is null) continue;
            totTl += r.TotalTl;
            totKwh += r.TotalKwh;
            seconds += r.Seconds;
            if (r.Seconds > 0 || r.TotalKwh > 0) recordedDays++;
            double v = Value(r);
            if (v > maxValue) { maxValue = v; maxDay = d; }
        }

        float ty = 106, gap = 10, th = 76;
        float tw = (width - 2 * P - 3 * gap) / 4;
        Tile(g, P, ty, tw, th, "Toplam", Primary(totTl, totKwh), Secondary(totTl, totKwh));
        Tile(g, P + (tw + gap), ty, tw, th, "Günlük ortalama",
            recordedDays > 0 ? Primary(totTl / recordedDays, totKwh / recordedDays) : "—",
            recordedDays > 0 ? $"kayıtlı {recordedDays} günün ortalaması" : "kayıt yok");
        Tile(g, P + 2 * (tw + gap), ty, tw, th, "En yüksek gün",
            maxDay is { } md && maxValue > 0 ? (_kwh ? Kwh(maxValue) : Money(maxValue)) : "—",
            maxDay is { } md2 && maxValue > 0 ? md2.ToString("d MMMM dddd", _tr) : "kayıt yok");
        Tile(g, P + 3 * (tw + gap), ty, tw, th, "Ölçülen süre", seconds > 0 ? Duration(seconds) : "—", "uygulama açıkken");

        // ── Grafik ──
        float footerY = height - 28;
        float cy = ty + th + 14;
        DrawChart(g, P, cy, width - 2 * P, footerY - 12 - cy, start, count, today);

        // ── Alt not ──
        const string note = "Kayıtlar uygulama açıkken tutulur; kapanırken ve dakikada bir diske yazılır. Fiyatlar vergiler dahil.";
        DrawText(g, Ellipsize(g, note, _fSmall, width - 2 * P), _fSmall, Text3, P, footerY);
    }

    void DrawChart(Graphics g, float x, float y, float w, float h, DateTime start, int count, DateTime today)
    {
        FillRound(g, PanelBg, x, y, w, h, 10);
        DrawText(g, _kwh ? "Günlük tüketim (kWh)" : "Günlük maliyet (TL)", _fLabel, Text1, x + 16, y + 14);

        // Lejant (sağ üst)
        float lx = x + w - 16;
        for (int i = Tariff.Count - 1; i >= 0; i--)
        {
            string name = $"{Tariff.Names[i]} {Tariff.Hours[i]}";
            lx -= Measure(g, name, _fSmall);
            DrawText(g, name, _fSmall, Text2, lx, y + 15);
            lx -= 15;
            FillRound(g, PeriodColors[i], lx, y + 17, 10, 10, 2);
            lx -= 16;
        }

        _plot = new RectangleF(x + 58, y + 50, w - 58 - 20, h - 50 - 34);
        _barCount = count;
        if (_plot.Height < 40 || _plot.Width < 100) return;

        // Ölçek
        double peak = 0;
        for (int i = 0; i < count; i++)
            if (_store.Get(start.AddDays(i)) is { } r) peak = Math.Max(peak, Value(r));
        bool empty = peak <= 0;
        double step = NiceStep(empty ? (_kwh ? 0.5 : 2) : peak);
        double yMax = Math.Max(step, Math.Ceiling((empty ? (_kwh ? 0.5 : 2) : peak) / step - 1e-9) * step);
        int decimals = Decimals(step);
        float Y(double v) => _plot.Bottom - (float)(v / yMax) * _plot.Height;

        using (var grid = new Pen(GridColor, 1))
        {
            for (double v = step; v <= yMax + 1e-9; v += step)
            {
                float py = Y(v);
                g.DrawLine(grid, _plot.Left, py, _plot.Right, py);
            }
        }
        for (double v = 0; v <= yMax + 1e-9; v += step)
        {
            string t = v.ToString("F" + decimals, _ci);
            float tw = Measure(g, t, _fSmall);
            DrawText(g, t, _fSmall, Text3, _plot.Left - 10 - tw, Y(v) - 7);
        }
        using (var axis = new Pen(AxisColor, 1)) g.DrawLine(axis, _plot.Left, _plot.Bottom, _plot.Right, _plot.Bottom);

        float band = _plot.Width / count;
        float barW = Math.Min(BarMaxWidth, band * 0.62f);

        // Üzerine gelinen gün
        if (_hover >= 0 && _hover < count)
            FillRound(g, Color.FromArgb(16, 255, 255, 255), _plot.Left + _hover * band + 1, _plot.Top - 6, band - 2, _plot.Height + 30, 6);

        // Çubuklar: alttan üste gündüz, puant, gece; aralarında 2 px boşluk, üst uç yuvarlak
        for (int i = 0; i < count; i++)
        {
            var d = start.AddDays(i);
            if (d > today || _store.Get(d) is not { } r) continue;
            float bx = _plot.Left + i * band + (band - barW) / 2;

            int topIndex = -1;
            for (int k = 0; k < Tariff.Count; k++) if (Value(r, k) > 0) topIndex = k;

            double cumulative = 0;
            bool first = true;
            for (int k = 0; k < Tariff.Count; k++)
            {
                double v = Value(r, k);
                if (v <= 0) continue;
                float bottom = Y(cumulative), top = Y(cumulative + v);
                cumulative += v;
                if (!first) bottom -= SegmentGap;
                first = false;
                float segH = bottom - top;
                if (segH < 0.6f) continue;
                if (k == topIndex) FillTopRounded(g, PeriodColors[k], bx, top, barW, segH, Math.Min(BarRadius, Math.Min(barW / 2, segH)));
                else using (var b = new SolidBrush(PeriodColors[k])) g.FillRectangle(b, bx, top, barW, segH);
            }
        }

        // X ekseni etiketleri
        bool sparse = band < 17;
        for (int i = 0; i < count; i++)
        {
            var d = start.AddDays(i);
            bool isToday = d == today;
            if (_mode == ViewMode.Month && sparse && i % 2 == 1 && !isToday && i != _hover) continue;
            string t = _mode == ViewMode.Week
                ? $"{_tr.DateTimeFormat.AbbreviatedDayNames[(int)d.DayOfWeek]} {d.Day}"
                : d.Day.ToString(_ci);
            var font = isToday ? _fSmallBold : _fSmall;
            var color = isToday ? Text1 : d > today ? Text3 : Text2;
            float tw = Measure(g, t, font);
            DrawText(g, t, font, color, _plot.Left + i * band + (band - tw) / 2, _plot.Bottom + 9);
        }

        if (empty)
        {
            const string msg = "Bu dönemde kayıt yok";
            float mw = Measure(g, msg, _fBody);
            DrawText(g, msg, _fBody, Text3, _plot.Left + (_plot.Width - mw) / 2, _plot.Top + _plot.Height / 2 - 18);
        }

        if (_hover >= 0 && _hover < count)
            DrawTooltip(g, start.AddDays(_hover), _plot.Left + _hover * band + band / 2, barW);
    }

    void DrawTooltip(Graphics g, DateTime day, float centerX, float barW)
    {
        var r = day <= DateTime.Today ? _store.Get(day) : null;
        string title = day.ToString("d MMMM yyyy, dddd", _tr);

        var rows = new List<(Color? Swatch, string Name, string Value, bool Bold)>();
        if (r is null)
        {
            rows.Add((null, day > DateTime.Today ? "Henüz gelmedi" : "Kayıt yok", "", false));
        }
        else
        {
            for (int k = 0; k < Tariff.Count; k++)
                rows.Add((PeriodColors[k], Tariff.Names[k], $"{Money(r.Tl[k])}  ·  {Kwh(r.Kwh[k])}", false));
            rows.Add((null, "Toplam", $"{Money(r.TotalTl)}  ·  {Kwh(r.TotalKwh)}", true));
            rows.Add((null, "Ölçülen süre", Duration(r.Seconds), false));
        }

        const float pad = 12, lineH = 19, nameCol = 92;
        float valueW = rows.Max(row => Measure(g, row.Value, row.Bold ? _fSmallBold : _fSmall));
        float w = Math.Max(Measure(g, title, _fSmallBold) + 2 * pad, pad + nameCol + valueW + pad);
        float h = pad + 18 + rows.Count * lineH + pad - 4;

        float x = centerX + barW / 2 + 12;
        if (x + w > _plot.Right + 14) x = centerX - barW / 2 - 12 - w;
        x = Math.Max(x, _plot.Left - 40);
        float y = _plot.Top;

        FillRound(g, TooltipBg, x, y, w, h, 8);
        using (var pen = new Pen(GridColor, 1)) DrawRound(g, pen, x, y, w, h, 8);
        DrawText(g, title, _fSmallBold, Text1, x + pad, y + pad - 2);

        float ry = y + pad + 20;
        foreach (var row in rows)
        {
            if (row.Bold)
            {
                using var sep = new Pen(GridColor, 1);
                g.DrawLine(sep, x + pad, ry - 3, x + w - pad, ry - 3);
            }
            float nx = x + pad;
            if (row.Swatch is { } c)
            {
                FillRound(g, c, nx, ry + 3, 9, 9, 2);
                nx += 15;
            }
            var font = row.Bold ? _fSmallBold : _fSmall;
            DrawText(g, row.Name, font, row.Bold ? Text1 : Text2, nx, ry);
            DrawText(g, row.Value, font, Text1, x + w - pad - Measure(g, row.Value, font), ry);
            ry += lineH;
        }
    }

    void Tile(Graphics g, float x, float y, float w, float h, string label, string value, string sub)
    {
        FillRound(g, PanelBg, x, y, w, h, 10);
        DrawText(g, label, _fSmall, Text2, x + 14, y + 11);
        DrawText(g, Ellipsize(g, value, _fTile, w - 28), _fTile, Text1, x + 14, y + 27);
        DrawText(g, Ellipsize(g, sub, _fSmall, w - 28), _fSmall, Text3, x + 14, y + 55);
    }

    float Segmented(Graphics g, float right, float y, string[] items, int active, Action<int> onClick)
    {
        const float h = 30, pad = 13;
        var widths = items.Select(t => Measure(g, t, _fSeg) + 2 * pad).ToArray();
        float total = widths.Sum() + 4;
        float x = right - total;
        FillRound(g, SegBg, x, y, total, h, 8);
        float cx = x + 2;
        for (int i = 0; i < items.Length; i++)
        {
            var rect = new RectangleF(cx, y + 2, widths[i], h - 4);
            if (i == active) FillRound(g, SegActive, rect.X, rect.Y, rect.Width, rect.Height, 6);
            DrawText(g, items[i], _fSeg, i == active ? Text1 : Text2, cx + pad, y + 7);
            int index = i;
            if (i != active) _hits.Add((rect, () => onClick(index)));
            cx += widths[i];
        }
        return x;
    }

    float ArrowButton(Graphics g, float x, float y, string glyph, bool enabled, Action onClick)
    {
        const float size = 30;
        FillRound(g, SegBg, x, y, size, size, 8);
        float gw = Measure(g, glyph, _fArrow);
        DrawText(g, glyph, _fArrow, enabled ? Text1 : Text3, x + (size - gw) / 2, y + 4);
        if (enabled) _hits.Add((new RectangleF(x, y, size, size), onClick));
        return x + size;
    }

    // ───────────────────────────── Fare ve klavye ─────────────────────────────

    PointF Logical(MouseEventArgs e)
    {
        float s = DeviceDpi / 96f;
        return new PointF(e.X / s, e.Y / s);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = Logical(e);
        var cursor = _hits.Any(h => h.Rect.Contains(p)) ? Cursors.Hand : Cursors.Default;
        if (Cursor != cursor) Cursor = cursor;

        int hover = -1;
        if (_barCount > 0 && p.X >= _plot.Left && p.X < _plot.Right && p.Y >= _plot.Top - 6 && p.Y <= _plot.Bottom + 26)
            hover = Math.Clamp((int)((p.X - _plot.Left) / (_plot.Width / _barCount)), 0, _barCount - 1);
        if (hover != _hover)
        {
            _hover = hover;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != -1)
        {
            _hover = -1;
            Invalidate();
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        var p = Logical(e);
        foreach (var hit in _hits.ToList())
        {
            if (hit.Rect.Contains(p))
            {
                hit.Click();
                break;
            }
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Left: Shift(-1); return true;
            case Keys.Right: Shift(1); return true;
            case Keys.Escape: Close(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ───────────────────────────── Yardımcılar ─────────────────────────────

    static double NiceStep(double max, int ticks = 4)
    {
        if (max <= 0) return 1;
        double raw = max / ticks;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (double m in new[] { 1, 2, 2.5, 5, 10 })
            if (raw <= m * mag * (1 + 1e-9)) return m * mag;
        return 10 * mag;
    }

    static int Decimals(double step)
    {
        for (int d = 0; d <= 4; d++)
        {
            double v = step * Math.Pow(10, d);
            if (Math.Abs(v - Math.Round(v)) < 1e-6) return d;
        }
        return 4;
    }

    float Measure(Graphics g, string text, Font font) => g.MeasureString(text, font, PointF.Empty, _sf).Width;

    void DrawText(Graphics g, string text, Font font, Color color, float x, float y)
    {
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x, y, _sf);
    }

    string Ellipsize(Graphics g, string text, Font font, float maxWidth)
    {
        if (Measure(g, text, font) <= maxWidth) return text;
        for (int len = text.Length - 1; len > 0; len--)
        {
            string t = text[..len].TrimEnd(' ', '·', ';', ',') + "…";
            if (Measure(g, t, font) <= maxWidth) return t;
        }
        return "…";
    }

    static GraphicsPath RoundPath(float x, float y, float w, float h, float r)
    {
        var path = new GraphicsPath();
        float d = Math.Min(2 * r, Math.Min(w, h));
        if (d <= 0.5f)
        {
            path.AddRectangle(new RectangleF(x, y, w, h));
            return path;
        }
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    static void FillRound(Graphics g, Color color, float x, float y, float w, float h, float r)
    {
        using var path = RoundPath(x, y, w, h, r);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    static void DrawRound(Graphics g, Pen pen, float x, float y, float w, float h, float r)
    {
        using var path = RoundPath(x, y, w, h, r);
        g.DrawPath(pen, path);
    }

    /// <summary>Üst köşeleri yuvarlak, tabanı düz dikdörtgen (çubuğun en üst parçası).</summary>
    static void FillTopRounded(Graphics g, Color color, float x, float y, float w, float h, float r)
    {
        using var path = new GraphicsPath();
        float d = 2 * r;
        if (d <= 0.5f)
        {
            path.AddRectangle(new RectangleF(x, y, w, h));
        }
        else
        {
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddLine(x + w, y + r, x + w, y + h);
            path.AddLine(x + w, y + h, x, y + h);
            path.CloseFigure();
        }
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var f in new[] { _fTitle, _fNav, _fSeg, _fArrow, _fTile, _fLabel, _fBody, _fSmall, _fSmallBold }) f.Dispose();
            _sf.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
