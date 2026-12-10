using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Wattmetre;

/// <summary>
/// Ekranın köşesinde duran, her zaman üstte, odağı çalmayan küçük maliyet göstergesi.
/// Sürükleyerek taşınır, çift tıklayınca ana pencereyi açar, sağ tıkla gizlenir.
/// </summary>
sealed class CostOverlay : Form
{
    const float LogicalW = 200, LogicalH = 54;

    static readonly Color Bg = Color.FromArgb(19, 21, 26);
    static readonly Color Text1 = Color.FromArgb(236, 238, 241);
    static readonly Color Text2 = Color.FromArgb(152, 159, 170);
    static readonly Color Accent = Color.FromArgb(242, 184, 75);

    readonly Font _fMain = new("Segoe UI Semibold", 20, GraphicsUnit.Pixel);
    readonly Font _fSub = new("Segoe UI", 11, GraphicsUnit.Pixel);
    readonly StringFormat _sf;
    readonly ToolTip _tip = new();

    string _primary = "—";
    string _secondary = "Ölçülüyor…";

    public event Action? ShowMainRequested;
    public event Action? ShowHistoryRequested;
    public event Action? HideRequested;
    public event Action<Point>? PositionChanged;

    public CostOverlay(int? x, int? y)
    {
        _sf = (StringFormat)StringFormat.GenericTypographic.Clone();
        _sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;

        Text = "Wattmetre maliyet göstergesi";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Bg;
        Opacity = 0.94;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        float s = DeviceDpi / 96f;
        Size = new Size((int)(LogicalW * s), (int)(LogicalH * s));
        Location = ValidPosition(x, y);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Ana pencereyi göster", null, (_, _) => ShowMainRequested?.Invoke());
        menu.Items.Add("Geçmiş grafikleri", null, (_, _) => ShowHistoryRequested?.Invoke());
        menu.Items.Add("Göstergeyi gizle", null, (_, _) => HideRequested?.Invoke());
        ContextMenuStrip = menu;

        _tip.SetToolTip(this,
            "Uygulama açıldığından beri harcanan elektrik (vergiler dahil).\n" +
            "Sürükleyerek taşı · çift tıkla ana pencereyi aç · sağ tıkla gizle");
    }

    public void SetText(string primary, string secondary)
    {
        if (primary == _primary && secondary == _secondary) return;
        _primary = primary;
        _secondary = secondary;
        Invalidate();
    }

    Point ValidPosition(int? x, int? y)
    {
        if (x is int px && y is int py)
        {
            var center = new Point(px + Width / 2, py + Height / 2);
            if (Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(center)))
                return new Point(px, py);
        }
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        int margin = (int)(16 * DeviceDpi / 96f);
        return new Point(wa.Right - Width - margin, wa.Bottom - Height - margin);
    }

    // Odağı çalmasın, görev çubuğunda ve Alt+Tab'da görünmesin
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; // DWMWCP_ROUND (Windows 11)
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        int border = 55 | (60 << 8) | (70 << 16);
        DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        float s = e.DeviceDpiNew / 96f;
        Size = new Size((int)(LogicalW * s), (int)(LogicalH * s));
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (e.Clicks >= 2)
        {
            ShowMainRequested?.Invoke();
            return;
        }
        // Başlık çubuğundan tutulmuş gibi sürükle
        ReleaseCapture();
        SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        PositionChanged?.Invoke(Location);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.ScaleTransform(s, s);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Bg);

        // Şimşek simgesi
        PointF[] bolt =
        {
            new(23.8f, 7.4f), new(15f, 19.4f), new(21f, 19.4f), new(19f, 28.2f), new(28.6f, 15.4f), new(22.6f, 15.4f),
        };
        using (var accent = new SolidBrush(Accent)) g.FillPolygon(accent, bolt);

        using (var main = new SolidBrush(Text1)) g.DrawString(_primary, _fMain, main, 36, 5, _sf);

        string sub = Ellipsize(g, _secondary, _fSub, LogicalW - 26);
        using (var dim = new SolidBrush(Text2)) g.DrawString(sub, _fSub, dim, 13, 34, _sf);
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tip.Dispose();
            _fMain.Dispose();
            _fSub.Dispose();
            _sf.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
