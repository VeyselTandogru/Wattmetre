using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Wattmetre;

readonly record struct Sample(double Cpu, double Gpu, double Other, double Charge)
{
    public double Total => Cpu + Gpu + Other + Charge;
}

sealed class MainForm : Form
{
    const int HistoryLen = 180;              // grafikte gösterilen saniye
    const double AdapterEfficiency = 0.88;   // prizden çekiş tahmini için
    const int CalibrationDelaySec = 15;      // fişten çekildikten sonra beklenecek süre

    // Renkler
    static readonly Color Bg = Color.FromArgb(19, 21, 26);
    static readonly Color PanelBg = Color.FromArgb(27, 30, 37);
    static readonly Color GridColor = Color.FromArgb(43, 47, 56);
    static readonly Color Text1 = Color.FromArgb(236, 238, 241);
    static readonly Color Text2 = Color.FromArgb(152, 159, 170);
    static readonly Color Text3 = Color.FromArgb(104, 110, 121);
    static readonly Color CpuColor = Color.FromArgb(77, 154, 255);
    static readonly Color GpuColor = Color.FromArgb(118, 185, 0);
    static readonly Color OtherColor = Color.FromArgb(128, 134, 148);
    static readonly Color ChargeColor = Color.FromArgb(242, 184, 75);
    static readonly Color AcColor = Color.FromArgb(88, 204, 122);
    static readonly Color BatteryColor = Color.FromArgb(242, 184, 75);

    // Yazı tipleri (piksel cinsinden; DPI ölçeklemesi ScaleTransform ile yapılır)
    readonly Font _fBig = new("Segoe UI Semibold", 64, GraphicsUnit.Pixel);
    readonly Font _fUnit = new("Segoe UI", 28, GraphicsUnit.Pixel);
    readonly Font _fLabel = new("Segoe UI Semibold", 14, GraphicsUnit.Pixel);
    readonly Font _fValue = new("Segoe UI Semibold", 15, GraphicsUnit.Pixel);
    readonly Font _fBody = new("Segoe UI", 13, GraphicsUnit.Pixel);
    readonly Font _fSmall = new("Segoe UI", 11.5f, GraphicsUnit.Pixel);
    readonly Font _fPill = new("Segoe UI Semibold", 12, GraphicsUnit.Pixel);
    readonly Font _fMoney = new("Segoe UI Semibold", 26, GraphicsUnit.Pixel);
    readonly Font _fLink = new("Segoe UI Semibold", 12, GraphicsUnit.Pixel);
    readonly StringFormat _sf;

    readonly RaplSensor _rapl = new();
    readonly NvidiaSensor _nvidia = new();
    readonly BatterySensor _battery = new();
    readonly Settings _settings = Settings.Load();
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    readonly List<Sample> _history = new();
    readonly CultureInfo _ci = CultureInfo.CurrentCulture;
    readonly string _cpuName = ReadCpuName();

    RaplSensor.Reading? _cpu;
    BatterySensor.Reading? _batt;
    Sample? _last;
    double? _batteryDrawW;
    double _cpuGpuEma = double.NaN;
    int _secondsOnBattery;
    long _lastTickMs;
    int _ticks;

    double _sumW, _maxW;
    int _count;

    // Maliyet (uygulama açıldığından / oturum sıfırlandığından beri), dilim başına
    readonly double[] _sesKwh = new double[Tariff.Count];
    readonly double[] _sesTl = new double[Tariff.Count];
    DateTime _sessionStart = DateTime.Now;
    double _wallW;

    // Küçük ekran göstergesi
    CostOverlay? _overlay;
    RectangleF _overlaySwitchRect; // mantıksal koordinatlar
    ToolStripMenuItem? _overlayMenuItem;

    // Günlük kayıtlar ve geçmiş penceresi
    readonly HistoryStore _days = HistoryStore.Load();
    readonly bool _openHistoryOnStart;
    HistoryForm? _historyForm;
    RectangleF _historyLinkRect; // mantıksal koordinatlar

    public MainForm(bool openHistoryOnStart = false)
    {
        _openHistoryOnStart = openHistoryOnStart;
        _sf = (StringFormat)StringFormat.GenericTypographic.Clone();
        _sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;

        Text = "Wattmetre";
        BackColor = Bg;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Icon = CreateAppIcon();
        TopMost = _settings.TopMost;
        ApplyLogicalSize();

        ContextMenuStrip = BuildMenu();
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    void ApplyLogicalSize()
    {
        float s = DeviceDpi / 96f;
        MinimumSize = Size.Empty;
        ClientSize = new Size((int)(460 * s), (int)(760 * s));
        var frame = Size - ClientSize;
        MinimumSize = new Size((int)(410 * s) + frame.Width, (int)(600 * s) + frame.Height);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Koyu başlık çubuğu (Windows 10 20H1+/11) ve başlık rengini arka planla eşle (Windows 11)
        int on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
        int caption = Bg.R | (Bg.G << 8) | (Bg.B << 16);
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_settings.OverlayEnabled) SetOverlay(true);
        if (_openHistoryOnStart) ShowHistory();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _timer.Stop();
        _overlay?.Close();
        _historyForm?.Close();
        _days.Save();      // günlük tüketim kaydı
        _settings.Save();
        _rapl.Dispose();
        _nvidia.Dispose();
        base.OnFormClosing(e);
    }

    // ───────────────────────────── Ölçüm ─────────────────────────────

    void Tick()
    {
        long now = Environment.TickCount64;
        double dt = _lastTickMs == 0 ? 1.0 : Math.Clamp((now - _lastTickMs) / 1000.0, 0.1, 5.0);
        _lastTickMs = now;

        _cpu = _rapl.Read();
        double? gpuW = _nvidia.Read();
        _batt = _battery.Read();

        double cpu = _cpu is null ? 0 : _cpu.PackageW + _cpu.DramW;
        double gpu = gpuW ?? 0;
        bool onBattery = _batt is { Present: true, AcOnline: false };
        double charge = _batt is { AcOnline: true, RateW: > 0 } b ? b.RateW : 0;

        _secondsOnBattery = onBattery ? _secondsOnBattery + 1 : 0;
        _batteryDrawW = onBattery && _batt!.RateW < -0.05 ? -_batt.RateW : null;

        // Pildeyken: gerçek toplam çekiş biliniyor → "diğer bileşenler" payını öğren.
        // Pilin bildirdiği değer gecikmeli/ortalamalı geldiği için CPU+GPU'yu da yumuşatıyoruz.
        _cpuGpuEma = double.IsNaN(_cpuGpuEma) ? cpu + gpu : _cpuGpuEma + 0.1 * (cpu + gpu - _cpuGpuEma);
        if (_batteryDrawW is double draw && _secondsOnBattery >= CalibrationDelaySec && _rapl.Available)
        {
            double residual = Math.Clamp(draw - _cpuGpuEma, 1, 80);
            if (!_settings.Calibrated)
            {
                _settings.OtherW = residual;
                _settings.Calibrated = true;
            }
            else
            {
                _settings.OtherW += 0.02 * (residual - _settings.OtherW);
            }
        }

        var sample = new Sample(cpu, gpu, _settings.OtherW, charge);
        _last = sample;
        _history.Add(sample);
        if (_history.Count > HistoryLen) _history.RemoveAt(0);

        double total = sample.Total;
        _sumW += total;
        _count++;
        _maxW = Math.Max(_maxW, total);

        // Maliyet: prizden çekilen tahmini güç × o anki tarife diliminin fiyatı.
        // Pildeyken prizden çekiş yok; harcanan enerji daha sonra şarj sırasında (Charge) sayılır.
        _wallW = onBattery ? 0 : total / AdapterEfficiency;
        var localNow = DateTime.Now;
        int period = Tariff.PeriodAt(localNow);
        double kwh = _wallW * dt / 3_600_000.0;
        double tl = kwh * _settings.Prices[period];
        _sesKwh[period] += kwh;
        _sesTl[period] += tl;
        _settings.TotalKwh[period] += kwh;
        _settings.TotalTl[period] += tl;
        _days.Add(localNow, period, kwh, tl, dt); // gece yarısını geçen oturumlar doğru güne yazılır

        Text = $"{total.ToString("0", _ci)} W · Wattmetre";
        if (++_ticks % 60 == 0)
        {
            // Kapanışta da kaydedilir; dakikalık kayıt çökme/elektrik kesintisinde kaybı sınırlar
            _settings.Save();
            _days.Save();
        }
        PushOverlay();
        Invalidate();
    }

    // ───────────────────────────── Küçük gösterge ─────────────────────────────

    void SetOverlay(bool on)
    {
        _settings.OverlayEnabled = on;
        if (on)
        {
            if (_overlay is null || _overlay.IsDisposed)
            {
                _overlay = new CostOverlay(_settings.OverlayX, _settings.OverlayY);
                _overlay.ShowMainRequested += ShowMain;
                _overlay.HideRequested += () => SetOverlay(false);
                _overlay.ShowHistoryRequested += ShowHistory;
                _overlay.PositionChanged += p =>
                {
                    _settings.OverlayX = p.X;
                    _settings.OverlayY = p.Y;
                    _settings.Save();
                };
            }
            _overlay.Show();
            PushOverlay();
        }
        else
        {
            _overlay?.Hide();
        }
        _settings.Save();
        Invalidate();
    }

    void PushOverlay()
    {
        if (_overlay is not { IsDisposed: false, Visible: true }) return;
        int p = Tariff.PeriodAt(DateTime.Now);
        bool onAc = _batt is null || _batt.AcOnline || !_batt.Present;
        string watts = _last is { } l ? $"{l.Total.ToString("0", _ci)} W" : "— W";
        string sub = onAc
            ? $"{Tariff.Names[p]}  ·  {Money(_wallW / 1000.0 * _settings.Prices[p])}/sa  ·  {watts}"
            : $"Pilde, maliyet işlemiyor  ·  {watts}";
        _overlay.SetText(Money(_sesTl.Sum()), sub);
    }

    void ShowMain()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        Activate();
    }

    void ShowHistory()
    {
        if (_historyForm is null || _historyForm.IsDisposed)
            _historyForm = new HistoryForm(_days, Icon);
        if (_historyForm.WindowState == FormWindowState.Minimized) _historyForm.WindowState = FormWindowState.Normal;
        _historyForm.Show();
        _historyForm.Activate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        float s = DeviceDpi / 96f;
        var p = new PointF(e.X / s, e.Y / s);
        var cursor = _overlaySwitchRect.Contains(p) || _historyLinkRect.Contains(p) ? Cursors.Hand : Cursors.Default;
        if (Cursor != cursor) Cursor = cursor;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        float s = DeviceDpi / 96f;
        var p = new PointF(e.X / s, e.Y / s);
        if (_overlaySwitchRect.Contains(p)) SetOverlay(!_settings.OverlayEnabled);
        else if (_historyLinkRect.Contains(p)) ShowHistory();
    }

    void ResetSession()
    {
        _sumW = _maxW = 0;
        _count = 0;
        _history.Clear();
        Array.Clear(_sesKwh);
        Array.Clear(_sesTl);
        _sessionStart = DateTime.Now;
        Invalidate();
    }

    void EditTariff()
    {
        using var dialog = new TariffDialog(_settings.Prices);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _settings.Prices = dialog.Prices;
            _settings.Save();
            Invalidate();
        }
    }

    // ───────────────────────────── Çizim ─────────────────────────────

    sealed record Row(string Label, string Sub, double Watts, Color Color, bool Estimated);

    List<Row> BuildRows()
    {
        var rows = new List<Row>();
        var last = _last;

        if (_rapl.Available)
        {
            string sub = _cpuName;
            if (_cpu is { } c)
            {
                sub += $"  ·  çekirdekler {W(c.CoresW)}  ·  dahili GPU {W(c.IgpuW)}";
                if (c.DramW > 0.05) sub += $"  ·  RAM {W(c.DramW)}";
            }
            rows.Add(new Row("İşlemci", sub, last?.Cpu ?? 0, CpuColor, false));
        }
        else
        {
            rows.Add(new Row("İşlemci", "bu sistemde ölçülemiyor (Energy Meter yok)", 0, CpuColor, false));
        }

        if (_nvidia.Available)
            rows.Add(new Row("Ekran kartı", _nvidia.Name, last?.Gpu ?? 0, GpuColor, false));

        string otherSub = _settings.Calibrated
            ? "ekran, RAM, SSD, fanlar…  ·  pil ölçümüyle kalibre edildi"
            : "ekran, RAM, SSD, fanlar…  ·  tahmini (pilde kalibre olur)";
        rows.Add(new Row("Diğer bileşenler", otherSub, last?.Other ?? _settings.OtherW, OtherColor, true));

        if (last is { Charge: > 0.05 } l)
            rows.Add(new Row("Pil şarjı", "pile giden güç", l.Charge, ChargeColor, false));

        return rows;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.ScaleTransform(s, s);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Bg);

        float width = ClientSize.Width / s;
        float height = ClientSize.Height / s;
        const float P = 22;

        // ── Başlık: büyük toplam ──
        float y = 10;
        string big = _last is { } last ? last.Total.ToString("0.0", _ci) : "—";
        var bigSize = g.MeasureString(big, _fBig, PointF.Empty, _sf);
        DrawText(g, big, _fBig, Text1, P - 3, y);
        float baseline = y + Ascent(_fBig);
        DrawText(g, "W", _fUnit, Text2, P + bigSize.Width + 6, baseline - Ascent(_fUnit));

        // Sağ üst: güç kaynağı rozeti
        bool onAc = _batt is null || _batt.AcOnline || !_batt.Present;
        string pill = onAc ? "Prizde" : "Pilde";
        Color pillColor = onAc ? AcColor : BatteryColor;
        DrawPill(g, pill, pillColor, width - P, 26);
        if (_batt is { Present: true, Percent: >= 0 } bt)
        {
            string battText = bt.Charging ? $"Şarj oluyor · %{bt.Percent}" : $"Pil %{bt.Percent}";
            DrawText(g, battText, _fSmall, Text3, width - P, 56, alignRight: true);
        }

        // Alt satırlar: ne gösterildiğinin açıklaması
        y = baseline + 16;
        string caption = onAc
            ? "Bilgisayarın toplam güç tüketimi"
            : "Bilgisayarın toplam güç tüketimi  ·  pilden";
        DrawText(g, caption, _fBody, Text2, P, y);
        y += 20;
        string detail;
        if (_last is null)
            detail = "Ölçülüyor…";
        else if (!onAc && _batteryDrawW is double draw)
            detail = $"Pilin bildirdiği çekiş: {W(draw)}";
        else if (!onAc)
            detail = "Pil verisi bekleniyor…";
        else
            detail = $"Prizden tahmini ≈ {W(_last.Value.Total / AdapterEfficiency)}  (adaptör kaybı dahil)";
        DrawText(g, detail, _fSmall, Text3, P, y);

        y += 30;
        using (var pen = new Pen(GridColor, 1)) g.DrawLine(pen, P, y, width - P, y);
        y += 16;

        // ── Bileşen satırları ──
        var rows = BuildRows();
        double total = Math.Max(_last?.Total ?? 1, 1);
        foreach (var row in rows)
        {
            using (var dot = new SolidBrush(row.Color)) g.FillEllipse(dot, P, y + 4, 9, 9);
            DrawText(g, row.Label, _fLabel, Text1, P + 18, y);
            string value = (row.Estimated ? "≈ " : "") + W(row.Watts);
            DrawText(g, value, _fValue, row.Estimated ? Text2 : Text1, width - P, y - 1, alignRight: true);

            float subMaxWidth = width - P - (P + 18);
            DrawText(g, Ellipsize(g, row.Sub, _fSmall, subMaxWidth), _fSmall, Text3, P + 18, y + 20);

            float barX = P + 18, barW = width - P - barX, barY = y + 39;
            FillRound(g, GridColor, barX, barY, barW, 4, 2);
            float frac = (float)Math.Clamp(row.Watts / total, 0, 1);
            if (frac > 0.002f)
                FillRound(g, row.Estimated ? Color.FromArgb(150, row.Color) : row.Color, barX, barY, Math.Max(4, barW * frac), 4, 2);

            y += 56;
        }

        // ── Maliyet ──
        y = DrawCost(g, P, y + 2, width - 2 * P, onAc) + 16;

        // ── Grafik ──
        float footerY = height - 30;
        float graphTop = y;
        float graphBottom = footerY - 12;
        if (graphBottom - graphTop > 90)
            DrawGraph(g, P, graphTop, width - 2 * P, graphBottom - graphTop);

        // ── Alt bilgi: geçmiş bağlantısı (sağ) ve istatistikler (sol) ──
        const string link = "Geçmiş grafikleri  ›";
        float linkW = g.MeasureString(link, _fLink, PointF.Empty, _sf).Width;
        DrawText(g, link, _fLink, Text1, width - P, footerY - 1, alignRight: true);
        _historyLinkRect = new RectangleF(width - P - linkW - 6, footerY - 7, linkW + 12, 26);

        string stats = _count == 0
            ? "Sağ tık: seçenekler"
            : $"Ort {W(_sumW / _count)}   ·   Maks {W(_maxW)}";
        DrawText(g, Ellipsize(g, stats, _fSmall, width - 2 * P - linkW - 16), _fSmall, Text3, P, footerY);
    }

    float DrawCost(Graphics g, float x, float y, float w, bool onAc)
    {
        int current = Tariff.PeriodAt(DateTime.Now);

        using (var pen = new Pen(GridColor, 1)) g.DrawLine(pen, x, y, x + w, y);
        y += 14;
        DrawText(g, "Elektrik maliyeti", _fLabel, Text1, x, y);
        float titleW = g.MeasureString("Elektrik maliyeti", _fLabel, PointF.Empty, _sf).Width;
        DrawText(g, "·  Ankara, üç zamanlı", _fSmall, Text3, x + titleW + 8, y + 2);

        // "Ekranda göster" anahtarı: köşedeki küçük TL göstergesini açar/kapatır
        bool overlayOn = _settings.OverlayEnabled;
        const float sw = 30, sh = 16;
        float sx = x + w - sw, sy = y;
        FillRound(g, overlayOn ? ChargeColor : Color.FromArgb(62, 67, 78), sx, sy, sw, sh, sh / 2);
        using (var knob = new SolidBrush(overlayOn ? Bg : Text2))
            g.FillEllipse(knob, overlayOn ? sx + sw - sh + 2 : sx + 2, sy + 2, sh - 4, sh - 4);
        const string switchLabel = "Ekranda göster";
        float labelW = g.MeasureString(switchLabel, _fSmall, PointF.Empty, _sf).Width;
        DrawText(g, switchLabel, _fSmall, overlayOn ? Text1 : Text2, sx - 8 - labelW, y + 1);
        _overlaySwitchRect = new RectangleF(sx - 8 - labelW - 4, sy - 5, labelW + 12 + sw + 4, sh + 10);
        y += 27;

        // Oturum toplamı
        string money = Money(_sesTl.Sum());
        var size = g.MeasureString(money, _fMoney, PointF.Empty, _sf);
        DrawText(g, money, _fMoney, Text1, x - 1, y);
        float tx = x + size.Width + 10;
        DrawText(g, "uygulama açıldığından beri", _fSmall, Text2, tx, y + 3);
        DrawText(g, $"{Kwh(_sesKwh.Sum())}  ·  {Elapsed(DateTime.Now - _sessionStart)}", _fSmall, Text3, tx, y + 19);

        // Şu anki tüketimle saatlik maliyet
        string hourly = onAc ? Money(_wallW / 1000.0 * _settings.Prices[current]) : "0 TL · pilde";
        DrawText(g, "şu an saatte", _fSmall, Text3, x + w, y + 3, alignRight: true);
        DrawText(g, hourly, _fValue, Text1, x + w, y + 18, alignRight: true);
        y += 46;

        // Dilim kartları
        const float gap = 8, ch = 60;
        float cw = (w - 2 * gap) / 3;
        for (int i = 0; i < Tariff.Count; i++)
        {
            float cx = x + i * (cw + gap);
            bool active = i == current;
            FillRound(g, PanelBg, cx, y, cw, ch, 8);
            float lx = cx + 11;
            if (active)
            {
                StrokeRound(g, Color.FromArgb(170, ChargeColor), cx + 0.5f, y + 0.5f, cw - 1, ch - 1, 8);
                using var dot = new SolidBrush(ChargeColor);
                g.FillEllipse(dot, lx, y + 11, 6, 6);
                lx += 11;
            }
            DrawText(g, $"{Tariff.Names[i]}  {Tariff.Hours[i]}", _fSmall, active ? Text1 : Text2, lx, y + 7);
            DrawText(g, $"{_settings.Prices[i].ToString("0.00", _ci)} TL/kWh", _fSmall, Text3, cx + 11, y + 22);
            DrawText(g, Money(_sesTl[i]), _fValue, active ? Text1 : Text2, cx + 11, y + 38);
        }
        return y + ch;
    }

    void DrawGraph(Graphics g, float x, float y, float w, float h)
    {
        FillRound(g, PanelBg, x, y, w, h, 10);

        const float headerH = 30;
        DrawText(g, "Son 3 dakika", _fSmall, Text2, x + 12, y + 10);

        // Lejant
        var legend = new List<(string, Color)> { ("CPU", CpuColor) };
        if (_nvidia.Available) legend.Add(("GPU", GpuColor));
        legend.Add(("Diğer", OtherColor));
        if (_history.Any(p => p.Charge > 0.05)) legend.Add(("Şarj", ChargeColor));
        float lx = x + w - 12;
        for (int i = legend.Count - 1; i >= 0; i--)
        {
            var (name, color) = legend[i];
            float tw = g.MeasureString(name, _fSmall, PointF.Empty, _sf).Width;
            lx -= tw;
            DrawText(g, name, _fSmall, Text2, lx, y + 10);
            lx -= 13;
            FillRound(g, color, lx, y + 13, 8, 8, 2);
            lx -= 12;
        }

        float gx = x + 44, gy = y + headerH + 6, gw = w - 44 - 14, gh = h - headerH - 6 - 14;
        if (gw < 40 || gh < 30) return;

        double peak = _history.Count > 0 ? _history.Max(p => p.Total) : 0;
        double step = NiceStep(Math.Max(peak * 1.12, 10));
        double yMax = Math.Ceiling(Math.Max(peak * 1.12, 10) / step) * step;

        using (var gridPen = new Pen(GridColor, 1))
        {
            for (double v = 0; v <= yMax + 1e-6; v += step)
            {
                float py = gy + gh - (float)(v / yMax) * gh;
                g.DrawLine(gridPen, gx, py, gx + gw, py);
                string label = v.ToString("0", _ci);
                var size = g.MeasureString(label, _fSmall, PointF.Empty, _sf);
                DrawText(g, label, _fSmall, Text3, gx - 8 - size.Width, py - size.Height / 2);
            }
        }

        int n = _history.Count;
        if (n < 2)
        {
            DrawText(g, "Veri toplanıyor…", _fSmall, Text3, gx + 8, gy + gh / 2 - 8);
            return;
        }

        float X(int i) => gx + gw - (n - 1 - i) * gw / (HistoryLen - 1);
        float Y(double v) => gy + gh - (float)(Math.Min(v, yMax) / yMax) * gh;

        Func<Sample, double>[] layers = { p => p.Cpu, p => p.Gpu, p => p.Other, p => p.Charge };
        Color[] colors = { CpuColor, GpuColor, OtherColor, ChargeColor };
        var lower = new double[n];

        var oldClip = g.Clip;
        g.SetClip(new RectangleF(gx, gy - 2, gw, gh + 2));
        for (int k = 0; k < layers.Length; k++)
        {
            var upper = new double[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                double v = layers[k](_history[i]);
                upper[i] = lower[i] + v;
                if (v > 0.01) any = true;
            }
            if (any)
            {
                var pts = new PointF[2 * n];
                for (int i = 0; i < n; i++)
                {
                    pts[i] = new PointF(X(i), Y(upper[i]));
                    pts[2 * n - 1 - i] = new PointF(X(i), Y(lower[i]));
                }
                using var brush = new SolidBrush(Color.FromArgb(k == 2 ? 95 : 150, colors[k]));
                g.FillPolygon(brush, pts);
            }
            lower = upper;
        }

        var line = new PointF[n];
        for (int i = 0; i < n; i++) line[i] = new PointF(X(i), Y(lower[i]));
        using (var pen = new Pen(Color.FromArgb(220, Text1), 1.6f) { LineJoin = LineJoin.Round })
            g.DrawLines(pen, line);
        g.Clip = oldClip;

        // Son noktaya işaret
        var lastPt = line[^1];
        using (var b = new SolidBrush(Text1)) g.FillEllipse(b, lastPt.X - 3, lastPt.Y - 3, 6, 6);
    }

    static double NiceStep(double max)
    {
        foreach (double s in new double[] { 5, 10, 20, 25, 50, 100, 200, 250, 500 })
            if (max / s <= 4.5) return s;
        return 1000;
    }

    // ───────────────────────────── Yardımcılar ─────────────────────────────

    string W(double watts) => watts.ToString("0.0", _ci) + " W";

    string Money(double tl) => tl.ToString(tl < 10 ? "0.000" : "0.00", _ci) + " TL";

    string Kwh(double kwh) => kwh.ToString(kwh < 1 ? "0.000" : "0.00", _ci) + " kWh";

    static string Elapsed(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} sa {t.Minutes} dk" : $"{Math.Max(0, t.Minutes)} dk";

    static void StrokeRound(Graphics g, Color color, float x, float y, float w, float h, float r)
    {
        using var path = new GraphicsPath();
        float d = 2 * r;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        using var pen = new Pen(color, 1.2f);
        g.DrawPath(pen, path);
    }

    static float Ascent(Font f) =>
        f.Size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);

    void DrawText(Graphics g, string text, Font font, Color color, float x, float y, bool alignRight = false)
    {
        if (alignRight) x -= g.MeasureString(text, font, PointF.Empty, _sf).Width;
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x, y, _sf);
    }

    string Ellipsize(Graphics g, string text, Font font, float maxWidth)
    {
        if (g.MeasureString(text, font, PointF.Empty, _sf).Width <= maxWidth) return text;
        for (int len = text.Length - 1; len > 0; len--)
        {
            string t = text[..len].TrimEnd(' ', '·') + "…";
            if (g.MeasureString(t, font, PointF.Empty, _sf).Width <= maxWidth) return t;
        }
        return "…";
    }

    void DrawPill(Graphics g, string text, Color color, float right, float top)
    {
        var size = g.MeasureString(text, _fPill, PointF.Empty, _sf);
        float w = size.Width + 30, h = 24, x = right - w;
        FillRound(g, Color.FromArgb(38, color), x, top, w, h, h / 2);
        using (var b = new SolidBrush(color)) g.FillEllipse(b, x + 11, top + h / 2 - 3.5f, 7, 7);
        DrawText(g, text, _fPill, color, x + 22, top + (h - size.Height) / 2);
    }

    static void FillRound(Graphics g, Color color, float x, float y, float w, float h, float r)
    {
        using var path = new GraphicsPath();
        float d = Math.Min(2 * r, Math.Min(w, h));
        if (d <= 0.5f)
        {
            path.AddRectangle(new RectangleF(x, y, w, h));
        }
        else
        {
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
        }
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    static string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string s = key?.GetValue("ProcessorNameString") as string ?? "";
            s = Regex.Replace(s, @"\((R|TM)\)", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"@.*$", "");
            s = Regex.Replace(s, @"\b\d+(st|nd|rd|th) Gen\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\b(Intel|AMD|CPU|Processor|with Radeon Graphics|\d+-Core)\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > 0 ? s : "CPU";
        }
        catch
        {
            return "CPU";
        }
    }

    ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();

        var topMost = new ToolStripMenuItem("Her zaman üstte") { Checked = _settings.TopMost, CheckOnClick = true };
        topMost.CheckedChanged += (_, _) =>
        {
            TopMost = _settings.TopMost = topMost.Checked;
            _settings.Save();
        };

        var calibInfo = new ToolStripMenuItem { Enabled = false };
        var resetCalib = new ToolStripMenuItem("Diğer bileşen tahminini sıfırla", null, (_, _) =>
        {
            _settings.OtherW = Settings.DefaultOtherW;
            _settings.Calibrated = false;
            _settings.Save();
            Invalidate();
        });

        var totalInfo = new ToolStripMenuItem { Enabled = false };
        var resetTotal = new ToolStripMenuItem("Tüm oturumlar toplamını sıfırla", null, (_, _) =>
        {
            _settings.ResetTotals();
            _settings.Save();
            Invalidate();
        });

        menu.Opening += (_, _) =>
        {
            calibInfo.Text = _settings.Calibrated
                ? $"Diğer bileşenler: {W(_settings.OtherW)} (kalibre)"
                : $"Diğer bileşenler: {W(_settings.OtherW)} (varsayılan)";
            totalInfo.Text = $"Tüm oturumlar: {Money(_settings.TotalTl.Sum())} · {Kwh(_settings.TotalKwh.Sum())} " +
                             $"(başlangıç {_settings.TotalSince.ToString("d", _ci)})";
        };

        _overlayMenuItem = new ToolStripMenuItem("Ekranda küçük TL göstergesi", null, (_, _) => SetOverlay(!_settings.OverlayEnabled));
        menu.Opening += (_, _) => _overlayMenuItem.Checked = _settings.OverlayEnabled;

        menu.Items.Add(_overlayMenuItem);
        menu.Items.Add(topMost);
        menu.Items.Add(new ToolStripMenuItem("Oturumu sıfırla", null, (_, _) => ResetSession()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Geçmiş grafikleri (haftalık / aylık)…", null, (_, _) => ShowHistory()));
        menu.Items.Add(new ToolStripMenuItem("Tarifeyi düzenle…", null, (_, _) => EditTariff()));
        menu.Items.Add(totalInfo);
        menu.Items.Add(resetTotal);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(calibInfo);
        menu.Items.Add(resetCalib);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Nasıl ölçülüyor?", null, (_, _) => ShowHelp()));
        menu.Items.Add(new ToolStripMenuItem("Çıkış", null, (_, _) => Close()));
        return menu;
    }

    void ShowHelp()
    {
        MessageBox.Show(this,
            "• İşlemci: Windows'un \"Enerji Ölçer\" sayaçları üzerinden işlemcinin kendi güç ölçümü (RAPL). Gerçek ölçümdür.\n\n" +
            "• Ekran kartı: NVIDIA sürücüsünün (NVML) bildirdiği, kartın kendi güç sensörü. Gerçek ölçümdür.\n\n" +
            "• Diğer bileşenler (ekran paneli, RAM, SSD, fanlar, klavye ışığı, voltaj dönüşüm kayıpları): doğrudan ölçülemez. " +
            "Bilgisayar pildeyken pilin bildirdiği gerçek toplam çekişten CPU+GPU çıkarılarak öğrenilir ve kaydedilir. " +
            $"Hiç kalibre edilmediyse {W(Settings.DefaultOtherW)} varsayılır. Kalibrasyon için şarj aletini birkaç dakika çıkarman yeterli.\n\n" +
            $"• Prizden tahmini: adaptör verimi yaklaşık %{AdapterEfficiency * 100:0} kabul edilerek hesaplanır.\n\n" +
            "• Maliyet: prizden çekilen tahmini güç her saniye o anki tarife dilimiyle çarpılır " +
            "(gündüz 06–17, puant 17–22, gece 22–06). Varsayılan fiyatlar EPDK'nın 4 Nisan 2026 mesken üç zamanlı " +
            "tarifesidir; %5 Elektrik Tüketim Vergisi ve %10 KDV dahil, aylık sabit sayaç bedeli hariçtir. " +
            "Türkiye'de konut tarifesi ulusaldır, Ankara için de aynıdır. Pildeyken prizden çekiş olmadığı için " +
            "maliyet işlemez; o enerji sonradan şarj sırasında sayılır.\n\n" +
            "• Yıllık tüketimi 4.000 kWh'i (2027'den itibaren 3.000 kWh) aşan haneler Son Kaynak Tedarik Tarifesi'ne " +
            "geçer ve daha yüksek fiyat öder. Öyleyse fiyatları sağ tık → Tarifeyi düzenle'den faturana göre değiştir.\n\n" +
            "Prizden çekilen gücü kesin olarak görmek için priz tipi bir wattmetre gerekir.",
            "Nasıl ölçülüyor?", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using (var bg = new SolidBrush(Color.FromArgb(27, 30, 37)))
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(2, 2, 60, 60);
                g.FillPath(bg, path);
            }
            PointF[] bolt =
            {
                new(37, 6), new(15, 36), new(30, 36), new(25, 58), new(49, 26), new(34, 26), new(37, 6),
            };
            using var brush = new SolidBrush(ChargeColor);
            g.FillPolygon(brush, bolt);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
