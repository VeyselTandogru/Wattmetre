namespace Wattmetre;

/// <summary>Üç zamanlı tarife fiyatlarını düzenleme penceresi.</summary>
sealed class TariffDialog : Form
{
    readonly NumericUpDown[] _inputs = new NumericUpDown[Tariff.Count];

    public double[] Prices => _inputs.Select(i => (double)i.Value).ToArray();

    public TariffDialog(double[] prices)
    {
        Text = "Tarifeyi düzenle";
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var table = new TableLayoutPanel
        {
            ColumnCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(16, 16),
        };

        var info = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(330, 0),
            Margin = new Padding(0, 0, 0, 12),
            Text = "Vergiler dahil birim fiyatlar (TL/kWh). Varsayılanlar EPDK'nın " +
                   "4 Nisan 2026 mesken üç zamanlı tarifesidir. Faturanda farklı bir " +
                   "fiyat görüyorsan buraya yaz.",
        };
        table.Controls.Add(info, 0, 0);
        table.SetColumnSpan(info, 3);

        for (int i = 0; i < Tariff.Count; i++)
        {
            table.Controls.Add(new Label
            {
                Text = $"{Tariff.Names[i]} ({Tariff.Hours[i]})",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 12, 6),
            }, 0, i + 1);

            _inputs[i] = new NumericUpDown
            {
                DecimalPlaces = 4,
                Increment = 0.01m,
                Minimum = 0,
                Maximum = 1000,
                Value = (decimal)Math.Clamp(prices[i], 0, 1000),
                Width = 100,
                TextAlign = HorizontalAlignment.Right,
                Margin = new Padding(0, 3, 6, 3),
            };
            table.Controls.Add(_inputs[i], 1, i + 1);

            table.Controls.Add(new Label
            {
                Text = "TL/kWh",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
            }, 2, i + 1);
        }

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 14, 0, 0),
        };
        var ok = new Button { Text = "Kaydet", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "İptal", DialogResult = DialogResult.Cancel, AutoSize = true };
        var reset = new Button { Text = "Varsayılana dön", AutoSize = true };
        reset.Click += (_, _) =>
        {
            for (int i = 0; i < Tariff.Count; i++) _inputs[i].Value = (decimal)Tariff.DefaultPrices[i];
        };
        buttons.Controls.AddRange(new Control[] { ok, cancel, reset });
        table.Controls.Add(buttons, 0, Tariff.Count + 1);
        table.SetColumnSpan(buttons, 3);

        Controls.Add(table);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
