using System.Runtime.InteropServices;
using System.Text;

namespace Wattmetre;

/// <summary>Terminal arayüzü: canlı ölçüm ve haftalık / aylık tüketim geçmişi.</summary>
sealed class Tui
{
    const int M = 2;                        // kenar boşluğu
    const string Partial = " ▏▎▍▌▋▊▉";      // yatay çubuğun kesirli ucu (1/8 adım)
    const string Spark = " ▁▂▃▄▅▆▇█";       // dikey grafik (1/8 adım)

    readonly Meter _m;
    readonly string _distro = ReadDistro();
    bool _history, _monthly, _kwh;
    DateTime _anchor = DateTime.Today;
    int _sel = -1;                          // geçmişte seçili gün (-1: otomatik)
    volatile bool _quit;
    int _termW, _termH;

    public Tui(Meter meter, bool startInHistory)
    {
        _m = meter;
        _history = startInHistory;
    }

    public int Run()
    {
        if (Console.IsOutputRedirected || Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Terminal arayüzü bir terminalde çalışmalı.");
            Console.Error.WriteLine("Durum çubuğu için --waybar, arka planda kayıt için --kayit kullan.");
            return 2;
        }

        // Kapanırken (q, Ctrl+C, terminal kapatma, oturum kapatma) günlük kaydı diske yaz
        void Stop(PosixSignalContext c) { c.Cancel = true; _quit = true; }
        using var sigInt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var sigHup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Stop);

        Out("\e[?1049h\e[?25l\e[H\e[2J"); // ayrı ekran, imleç gizli
        try
        {
            long next = Environment.TickCount64 + 1000;
            while (!_quit)
            {
                bool redraw = false;
                long now = Environment.TickCount64;
                if (now >= next)
                {
                    _m.Tick();
                    next = now - next > 2000 ? now + 1000 : next + 1000;
                    redraw = true;
                }
                while (!_quit && Console.KeyAvailable)
                {
                    Handle(Console.ReadKey(intercept: true));
                    redraw = true;
                }
                int w = Console.WindowWidth, h = Console.WindowHeight;
                if (w != _termW || h != _termH)
                {
                    _termW = w;
                    _termH = h;
                    Out("\e[2J");
                    redraw = true;
                }
                if (redraw && !_quit) Render();
                Thread.Sleep(25);
            }
        }
        finally
        {
            _m.Save();
            try { Out("\e[0m\e[?25h\e[?1049l"); } catch { } // terminal kapanmış olabilir
        }
        return 0;
    }

    // ───────────────────────────── Tuşlar ─────────────────────────────

    void Handle(ConsoleKeyInfo key)
    {
        char ch = char.ToLowerInvariant(key.KeyChar);
        if (ch == 'q')
        {
            _quit = true;
            return;
        }

        if (!_history)
        {
            if (ch == 'g')
            {
                _history = true;
                _sel = -1;
                _m.ReloadDays();
            }
            else if (ch == 'r')
            {
                _m.ResetSession();
            }
            return;
        }

        switch (key.Key)
        {
            case ConsoleKey.LeftArrow: Shift(-1); return;
            case ConsoleKey.RightArrow: Shift(1); return;
            case ConsoleKey.UpArrow: Select(-1); return;
            case ConsoleKey.DownArrow: Select(1); return;
            case ConsoleKey.Escape: _history = false; return;
        }
        switch (ch)
        {
            case 'g': _history = false; break;
            case 'h': _monthly = false; _sel = -1; break;
            case 'a': _monthly = true; _sel = -1; break;
            case 't': _kwh = !_kwh; break;
            case 'b': _anchor = DateTime.Today; _sel = -1; break;
        }
    }

    void Shift(int direction)
    {
        if (direction > 0 && ContainsToday()) return; // geleceğe gitme
        _anchor = _monthly ? _anchor.AddMonths(direction) : _anchor.AddDays(7 * direction);
        _sel = -1;
    }

    void Select(int delta)
    {
        var (_, count) = Range();
        _sel = Math.Clamp(SelectedIndex() + delta, 0, count - 1);
    }

    int SelectedIndex()
    {
        var (start, count) = Range();
        if (_sel >= 0 && _sel < count) return _sel;
        int today = (DateTime.Today - start).Days;
        return today >= 0 && today < count ? today : count - 1;
    }

    (DateTime Start, int Count) Range()
    {
        if (!_monthly)
        {
            var d = _anchor.Date;
            return (d.AddDays(-(((int)d.DayOfWeek + 6) % 7)), 7); // hafta pazartesi başlar
        }
        var first = new DateTime(_anchor.Year, _anchor.Month, 1);
        return (first, DateTime.DaysInMonth(first.Year, first.Month));
    }

    bool ContainsToday()
    {
        var (start, count) = Range();
        return DateTime.Today >= start && DateTime.Today < start.AddDays(count);
    }

    // ───────────────────────────── Çizim ─────────────────────────────

    void Render()
    {
        int w = Math.Clamp(_termW, 20, 104);
        var lines = _history ? HistoryView(w) : LiveView(w);
        var sb = new StringBuilder(16384).Append("\e[H");
        int n = Math.Min(lines.Count, _termH);
        for (int i = 0; i < n; i++)
        {
            lines[i].Render(sb, _termW);
            sb.Append("\e[0m\e[K");
            if (i < n - 1) sb.Append("\r\n");
        }
        sb.Append("\e[0m\e[J");
        Out(sb.ToString());
    }

    List<Line> LiveView(int w)
    {
        var lines = new List<Line>();
        var m = _m;
        var bt = m.Battery;
        bool onAc = !m.OnBattery;

        // ── Başlık ve priz / pil durumu ──
        var title = new Line().At(M).Add("Wattmetre", Ansi.Bold);
        if (_distro.Length > 0) title.Add("  ·  " + _distro, Ansi.Text3);
        string status = onAc ? "Prizde" : "Pilde";
        if (bt.Present)
        {
            string pct = bt.Percent is int p ? $"%{p}" : "";
            status += bt.Charging ? $"  ·  Şarj oluyor {pct}" : $"  ·  Pil {pct}";
        }
        RightAppend(title, w - M, new Line().Add("● ", onAc ? Ansi.Ac : Ansi.Amber).Add(status, Ansi.Text2));
        lines.Add(title);
        lines.Add(new Line());

        // ── Büyük toplam ──
        var big = BigDigits.Render(m.HasSample ? Tr.F(m.TotalW, "0.0") : "-");
        int dx = M + big[0].Length + 6;
        string detail = !m.HasSample ? "ölçülüyor…"
            : m.OnBattery ? (bt.PowerW > 0.05 ? $"pilin bildirdiği çekiş {Tr.W(bt.PowerW)}" : "pil ölçümü bekleniyor")
            : $"prizden tahmini ≈ {Tr.W(m.TotalW / Meter.AdapterEfficiency)}  (adaptör kaybı dahil)";
        lines.Add(new Line().At(M).Add(big[0], Ansi.Bold).At(dx).Add("bilgisayarın toplam güç tüketimi", Ansi.Text2));
        lines.Add(new Line().At(M).Add(big[1], Ansi.Bold).At(dx).Add(detail, Ansi.Text3));
        lines.Add(new Line().At(M).Add(big[2], Ansi.Bold).Add(" W", Ansi.Text2));
        lines.Add(new Line());

        // ── Bileşenler ──
        double total = Math.Max(m.TotalW, 1);
        string? cpuProblem = m.Rapl.Status switch
        {
            RaplSensor.State.NoPermission => "enerji sayacını okuma izni yok, aşağıdaki komutu bir kez çalıştır",
            RaplSensor.State.Missing => "RAPL enerji sayacı bulunamadı (intel_rapl modülü yüklü mü?)",
            _ => null,
        };
        string cpuSub = m.CpuName;
        if (m.Cpu is { } c)
        {
            if (c.CoresW is double cores) cpuSub += $"  ·  çekirdekler {Tr.W(cores)}";
            if (c.IgpuW is double igpu) cpuSub += $"  ·  dahili GPU {Tr.W(igpu)}";
        }
        Component(lines, w, "İşlemci", Ansi.Cpu, m.Cpu is { } cc ? cc.PackageW + cc.DramW : null, cpuProblem ?? cpuSub, false, cpuProblem is not null, total);

        if (m.Gpu.Present)
        {
            string gpuSub = m.Gpu.State switch
            {
                "uykuda" => $"{m.Gpu.Name}  ·  uykuda, güç kesik",
                "sürücü yok" => $"{m.Gpu.Name}  ·  NVIDIA sürücüsü (NVML) bulunamadı",
                "okunamıyor" => $"{m.Gpu.Name}  ·  okunamıyor",
                _ => m.Gpu.Name,
            };
            Component(lines, w, "Ekran kartı", Ansi.Gpu, m.GpuW, gpuSub, false, m.Gpu.State is "sürücü yok" or "okunamıyor", total);
        }

        Component(lines, w, "Diğer bileşenler", Ansi.Other, m.Settings.OtherW,
            m.Settings.Calibrated ? "ekran, RAM, SSD, fanlar…  ·  pil ölçümüyle kalibre edildi"
                                  : "ekran, RAM, SSD, fanlar…  ·  tahmini (pilde kalibre olur)",
            true, false, total);

        if (bt.Present)
            Component(lines, w, "Pil şarjı", Ansi.Charge, m.ChargeW, "pil dolarken prizden çekilen ek güç", false, false, total);

        // ── Maliyet ──
        lines.Add(new Line());
        int period = Tariff.PeriodAt(DateTime.Now);
        var head = new Line().At(M).Add("Elektrik maliyeti", Ansi.Bold).Add("  ·  Ankara, üç zamanlı", Ansi.Text3);
        head.Right(w - M, "şu an saatte", Ansi.Text3);
        lines.Add(head);

        string session = Tr.Money(m.SesTl.Sum());
        int sx = M + Math.Max(12, session.Length + 3);
        var money = new Line().At(M).Add(session, Ansi.Bold).At(sx).Add("uygulama açıldığından beri", Ansi.Text2);
        money.Right(w - M, onAc ? Tr.Money(m.WallW / 1000.0 * m.Settings.Prices[period]) : "pilde, işlemiyor", Ansi.Bold);
        lines.Add(money);
        lines.Add(new Line().At(sx).Add($"{Tr.Kwh(m.SesKwh.Sum())}  ·  {Tr.Duration((DateTime.Now - m.SessionStart).TotalSeconds)}", Ansi.Text3));
        lines.Add(new Line());

        int colW = (w - 2 * M) / Tariff.Count;
        var r1 = new Line();
        var r2 = new Line();
        var r3 = new Line();
        for (int k = 0; k < Tariff.Count; k++)
        {
            int x = M + k * colW;
            bool active = k == period;
            r1.At(x).Add("■ ", Ansi.Periods[k]).Add($"{Tariff.Names[k]} {Tariff.Hours[k]}", active ? Ansi.Amber + Ansi.Bold : Ansi.Text2);
            if (active) r1.Add("  ◂ şimdi", Ansi.Amber);
            r2.At(x + 2).Add($"{Tr.F(m.Settings.Prices[k], "0.00")} TL/kWh", Ansi.Text3);
            r3.At(x + 2).Add(Tr.Money(m.SesTl[k]), active ? Ansi.Bold : "");
        }
        lines.Add(r1);
        lines.Add(r2);
        lines.Add(r3);

        // ── Son saniyelerin grafiği ──
        lines.Add(new Line());
        const int rows = 4;
        int gw = Math.Max(10, w - 2 * M - 8);
        int shown = Math.Min(gw, m.Recent.Count);
        var gh = new Line().At(M).Add("Toplam güç", Ansi.Bold).Add($"  ·  son {shown} saniye", Ansi.Text3);
        if (m.Count > 0) gh.Right(w - M, $"ort {Tr.W(m.SumW / m.Count)}  ·  maks {Tr.W(m.MaxW)}", Ansi.Text3);
        lines.Add(gh);
        double peak = 10;
        for (int i = m.Recent.Count - shown; i < m.Recent.Count; i++) peak = Math.Max(peak, m.Recent[i]);
        double top = NiceCeil(peak);
        for (int r = 0; r < rows; r++)
        {
            var sb = new StringBuilder(gw);
            for (int x = 0; x < gw; x++)
            {
                int i = m.Recent.Count - gw + x;
                if (i < 0) { sb.Append(' '); continue; }
                int eighths = (int)Math.Round(m.Recent[i] / top * rows * 8);
                sb.Append(Spark[Math.Clamp(eighths - (rows - 1 - r) * 8, 0, 8)]);
            }
            var line = new Line().At(M).Add(sb.ToString(), Ansi.Cpu);
            if (r == 0) line.Add($" {Tr.F(top, "0")} W", Ansi.Text3);
            if (r == rows - 1) line.Add(" 0", Ansi.Text3);
            lines.Add(line);
        }

        // ── Alt satır ──
        lines.Add(new Line());
        if (m.Rapl.Status == RaplSensor.State.NoPermission)
        {
            lines.Add(new Line().At(M).Add("İşlemci ölçümü için bir kez:  ", Ansi.Amber).Add($"sudo {Environment.ProcessPath} --rapl-izni", Ansi.Bold));
            lines.Add(new Line());
        }
        var foot = Keys(("g", "geçmiş grafikleri"), ("r", "oturumu sıfırla"), ("q", "çıkış"));
        if (!m.Recording) foot.Right(w - M, "kaydı başka bir wattmetre tutuyor", Ansi.Text3);
        lines.Add(foot);
        return lines;
    }

    static void Component(List<Line> lines, int w, string name, string color, double? watts, string sub, bool approx, bool warn, double total)
    {
        const int barX = 24, valueW = 11;
        string value = watts is double v ? (approx ? "≈ " : "") + Tr.W(v) : "—";
        var line = new Line().At(M).Add("● ", color).Add(name, Ansi.Bold);
        int barLen = w - M - valueW - 2 - barX;
        if (barLen >= 6)
        {
            int filled = watts is double x ? (int)Math.Round(Math.Clamp(x / total, 0, 1) * barLen) : 0;
            line.At(barX).Add(new string('━', filled), color).Add(new string('━', barLen - filled), Ansi.Track);
        }
        line.Right(w - M, value, watts is null ? Ansi.Text3 : Ansi.Bold);
        lines.Add(line);
        lines.Add(new Line().At(M + 2).Add(Fit(sub, w - 2 * M - 2), warn ? Ansi.Amber : Ansi.Text3));
    }

    List<Line> HistoryView(int w)
    {
        var lines = new List<Line>();
        var (start, count) = Range();
        var today = DateTime.Today;
        bool current = ContainsToday();
        var days = _m.Days;

        // ── Başlık ve seçiciler ──
        var title = new Line().At(M).Add("Tüketim geçmişi", Ansi.Bold);
        var toggles = new Line()
            .Add(" Haftalık ", !_monthly ? Ansi.Reverse + Ansi.Bold : Ansi.Text2)
            .Add(" Aylık ", _monthly ? Ansi.Reverse + Ansi.Bold : Ansi.Text2)
            .Add("   ")
            .Add(" TL ", !_kwh ? Ansi.Reverse + Ansi.Bold : Ansi.Text2)
            .Add(" kWh ", _kwh ? Ansi.Reverse + Ansi.Bold : Ansi.Text2);
        RightAppend(title, w - M, toggles);
        lines.Add(title);

        string label = _monthly
            ? $"{Tr.Month(start)} {start.Year}"
            : Tr.WeekLabel(start, start.AddDays(count - 1));
        var nav = new Line().At(M).Add("‹ ", Ansi.Text2).Add(label, Ansi.Bold).Add(" ›", current ? Ansi.Track : Ansi.Text2);
        if (!current) nav.Add("   b bugüne dön", Ansi.Text3);
        RightAppend(nav, w - M, new Line().Add("←→ dönem  ↑↓ gün  h/a hafta/ay  t birim  g geri", Ansi.Text3));
        lines.Add(nav);
        lines.Add(new Line());

        // ── Özet ──
        double totTl = 0, totKwh = 0, seconds = 0, maxValue = 0;
        int recorded = 0;
        DateTime? maxDay = null;
        for (int i = 0; i < count; i++)
        {
            var d = start.AddDays(i);
            if (d > today) break;
            if (days.Get(d) is not { } r) continue;
            totTl += r.TotalTl;
            totKwh += r.TotalKwh;
            seconds += r.Seconds;
            if (r.Seconds > 0 || r.TotalKwh > 0) recorded++;
            if (Value(r) > maxValue) { maxValue = Value(r); maxDay = d; }
        }
        string[] labels = { "Toplam", "Günlük ortalama", "En yüksek gün", "Ölçülen süre" };
        string[] values =
        {
            Primary(totTl, totKwh),
            recorded > 0 ? Primary(totTl / recorded, totKwh / recorded) : "—",
            maxDay is not null ? (_kwh ? Tr.Kwh(maxValue) : Tr.Money2(maxValue)) : "—",
            seconds > 0 ? Tr.Duration(seconds) : "—",
        };
        string[] subs =
        {
            Secondary(totTl, totKwh),
            recorded > 0 ? $"kayıtlı {recorded} gün" : "kayıt yok",
            maxDay is { } md ? $"{md.Day} {Tr.Month(md)} {Tr.Day(md)}" : "kayıt yok",
            "uygulama açıkken",
        };
        int tw = (w - 2 * M) / 4;
        var t1 = new Line();
        var t2 = new Line();
        var t3 = new Line();
        for (int i = 0; i < 4; i++)
        {
            int x = M + i * tw;
            t1.At(x).Add(Fit(labels[i], tw - 2), Ansi.Text2);
            t2.At(x).Add(Fit(values[i], tw - 2), Ansi.Bold);
            t3.At(x).Add(Fit(subs[i], tw - 2), Ansi.Text3);
        }
        lines.Add(t1);
        lines.Add(t2);
        lines.Add(t3);
        lines.Add(new Line());

        // ── Grafik: her gün bir satır, gündüz / puant / gece yığılmış ──
        int sel = SelectedIndex();
        int avail = Math.Max(3, _termH - lines.Count - 1 - 5);
        int first = count > avail ? Math.Clamp(sel - avail / 2, 0, count - avail) : 0;
        int last = Math.Min(count, first + avail);

        var chartTitle = new Line().At(M).Add(_kwh ? "Günlük tüketim (kWh)" : "Günlük maliyet (TL)", Ansi.Bold);
        if (count > avail) chartTitle.Add($"  ·  {first + 1}–{last}. günler", Ansi.Text3);
        var legend = new Line();
        for (int k = 0; k < Tariff.Count; k++)
        {
            if (k > 0) legend.Add("   ");
            legend.Add("■ ", Ansi.Periods[k]).Add($"{Tariff.Names[k]} {Tariff.Hours[k]}", Ansi.Text2);
        }
        RightAppend(chartTitle, w - M, legend);
        lines.Add(chartTitle);

        double peak = 0;
        for (int i = 0; i < count; i++)
            if (days.Get(start.AddDays(i)) is { } r) peak = Math.Max(peak, Value(r));

        const int labelW = 7, valueW = 11;
        int barX = M + labelW + 1;
        int barMax = Math.Max(5, w - M - valueW - 1 - barX);
        for (int i = first; i < last; i++)
        {
            var d = start.AddDays(i);
            bool future = d > today, isToday = d == today, selected = i == sel;
            var r = future ? null : days.Get(d);

            string dayLabel = $"{Tr.DayAbbr(d)} {d.Day,2}";
            string style = selected ? Ansi.Reverse + Ansi.Bold : isToday ? Ansi.Bold : future ? Ansi.Track : Ansi.Text2;
            var line = new Line().Add(selected ? "▸" : " ", Ansi.Amber).At(M).Add(dayLabel, style).At(barX);

            if (r is not null && peak > 0 && Value(r) > 0)
            {
                StackedBar(line, r, peak, barMax);
                line.Right(w - M, _kwh ? Tr.Kwh(r.TotalKwh) : Tr.Money2(r.TotalTl), selected || isToday ? Ansi.Bold : "");
            }
            else if (!future)
            {
                line.Add("kayıt yok", Ansi.Track);
            }
            lines.Add(line);
        }

        // ── Seçili günün ayrıntısı ──
        lines.Add(new Line());
        var sd = start.AddDays(sel);
        var sr = sd > today ? null : days.Get(sd);
        var d1 = new Line().At(M).Add($"{Tr.Date(sd)}, {Tr.Day(sd)}", Ansi.Bold);
        if (sr is null)
            d1.Add(sd > today ? "  ·  henüz gelmedi" : "  ·  kayıt yok", Ansi.Text3);
        else
            d1.Add($"  ·  toplam {Tr.Money2(sr.TotalTl)}  ·  {Tr.Kwh(sr.TotalKwh)}  ·  {Tr.Duration(sr.Seconds)} ölçüldü", Ansi.Text2);
        lines.Add(d1);
        var d2 = new Line().At(M);
        if (sr is not null)
        {
            for (int k = 0; k < Tariff.Count; k++)
            {
                if (k > 0) d2.Add("    ");
                d2.Add("■ ", Ansi.Periods[k]).Add($"{Tariff.Names[k]} {Tr.Money2(sr.Tl[k])}", Ansi.Text2)
                  .Add($" ({Tr.Kwh(sr.Kwh[k])})", Ansi.Text3);
            }
        }
        lines.Add(d2);
        lines.Add(new Line());

        string note = _m.Recording
            ? "Kayıtlar uygulama açıkken tutulur; kapanırken ve dakikada bir diske yazılır."
            : "Kaydı başka bir wattmetre (ör. --kayit servisi) tutuyor; 30 sn'de bir yenilenir.";
        lines.Add(new Line().At(M).Add(Fit(note, w - 2 * M), Ansi.Text3));
        return lines;
    }

    /// <summary>Yığılmış çubuk: iç sınırlar tam hücrede, uç 1/8 hücre hassasiyetinde.</summary>
    void StackedBar(Line line, DayRecord r, double peak, int barMax)
    {
        double total = Value(r);
        int endEighths = Math.Max(1, (int)Math.Round(total / peak * barMax * 8));
        int lastK = -1;
        for (int k = 0; k < Tariff.Count; k++) if (Value(r, k) > 0) lastK = k;

        int used = 0;
        double cumulative = 0;
        for (int k = 0; k <= lastK; k++)
        {
            double v = Value(r, k);
            if (v <= 0) continue;
            cumulative += v;
            if (k == lastK)
            {
                int full = endEighths / 8 - used, rest = endEighths % 8;
                var sb = new StringBuilder();
                if (full > 0) sb.Append('█', full);
                if (rest > 0) sb.Append(Partial[rest]);
                if (sb.Length == 0) sb.Append('▏');
                line.Add(sb.ToString(), Ansi.Periods[k]);
            }
            else
            {
                int boundary = Math.Min((int)Math.Round(cumulative / peak * barMax), endEighths / 8);
                if (boundary > used)
                {
                    line.Add(new string('█', boundary - used), Ansi.Periods[k]);
                    used = boundary;
                }
            }
        }
    }

    double Value(DayRecord r) => _kwh ? r.TotalKwh : r.TotalTl;
    double Value(DayRecord r, int period) => _kwh ? r.Kwh[period] : r.Tl[period];
    string Primary(double tl, double kwh) => _kwh ? Tr.Kwh(kwh) : Tr.Money2(tl);
    string Secondary(double tl, double kwh) => _kwh ? Tr.Money2(tl) : Tr.Kwh(kwh);

    // ───────────────────────────── Yardımcılar ─────────────────────────────

    static Line Keys(params (string Key, string Label)[] keys)
    {
        var line = new Line().At(M);
        foreach (var (key, label) in keys)
        {
            if (line.Width > M) line.Add("   ");
            line.Add(key, Ansi.Amber + Ansi.Bold).Add(" " + label, Ansi.Text2);
        }
        return line;
    }

    /// <summary>Sığmayan metni "…" ile kısaltır.</summary>
    static string Fit(string text, int max) =>
        max <= 0 ? "" : text.Length <= max ? text : text[..Math.Max(0, max - 1)].TrimEnd(' ', '·', ',', ';') + "…";

    static void RightAppend(Line line, int right, Line part) =>
        line.At(Math.Max(line.Width + 2, right - part.Width)).Append(part);

    static double NiceCeil(double v)
    {
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (double s in new[] { 1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10 })
            if (v <= s * mag + 1e-9) return s * mag;
        return 10 * mag;
    }

    static string ReadDistro()
    {
        try
        {
            foreach (string line in File.ReadLines(SysFs.P("/etc/os-release")))
                if (line.StartsWith("NAME=", StringComparison.Ordinal))
                    return line[5..].Trim('"');
        }
        catch { }
        return "";
    }

    static void Out(string s)
    {
        Console.Out.Write(s);
        Console.Out.Flush();
    }
}
