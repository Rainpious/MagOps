using System.Drawing.Drawing2D;

namespace MagOps.Desktop;

internal readonly record struct PreviewLegendItem(string Label, Action<Graphics, float, PointF> Draw);

internal sealed class PreviewMapFrame : UserControl
{
    private readonly Button _legend;
    private readonly Control _header;
    internal int HeaderHeight => _header.Height;
    internal Control Canvas { get; }
    internal string Title { get; }
    internal Func<IEnumerable<PreviewLegendItem>>? LegendItems { get; }
    private ToolStripDropDown? _popup;
    private bool _ignoreAnchorClick;

    internal PreviewMapFrame(string title, Control canvas, Func<IEnumerable<PreviewLegendItem>>? getLegend = null,
        Control? headerAction = null)
    {
        Canvas = canvas;
        Title = title;
        LegendItems = getLegend;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = new Padding(1);
        BackColor = SystemInformation.HighContrast ? SystemColors.WindowText : UiTheme.Border;

        var content = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface };
        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2,
            RowCount = 1, Padding = new Padding(8, 2, 3, 2), BackColor = UiTheme.Surface };
        _header = header;
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var label = new Label { Text = title, Font = UiTheme.SectionFont, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = Padding.Empty, MinimumSize = new Size(0, UiTheme.ButtonHeight) };
        header.Controls.Add(label, 0, 0);
        _legend = new Button { Text = "图例 ▾", AutoSize = true, AccessibleName = "图例",
            AccessibleDescription = "收起", Visible = getLegend is not null };
        UiComponents.SetButtonRole(_legend, UiButtonRole.Subtle);
        if (headerAction != null)
        {
            header.ColumnCount = 3;
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(headerAction, 1, 0);
        }
        header.Controls.Add(_legend, header.ColumnCount - 1, 0);
        if (getLegend is not null)
            _legend.Click += (_, _) => ToggleLegend(getLegend);

        canvas.Dock = DockStyle.Fill;
        canvas.Margin = Padding.Empty;
        var viewport = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Border, Padding = new Padding(0, 1, 0, 0) };
        viewport.Controls.Add(canvas);
        content.Controls.Add(viewport);
        content.Controls.Add(header);
        Controls.Add(content);
        VisibleChanged += (_, _) => { if (!Visible) CloseLegend(); };
    }

    internal void CloseLegend()
    {
        _popup?.Close();
        _legend.Text = "图例 ▾";
        _legend.AccessibleDescription = "收起";
        _ignoreAnchorClick = false;
        UiTheme.ApplyButton(_legend, UiButtonRole.Subtle);
    }

    private void ToggleLegend(Func<IEnumerable<PreviewLegendItem>> getLegend)
    {
        if (_ignoreAnchorClick) { _ignoreAnchorClick = false; return; }
        if (_popup?.Visible == true) { CloseLegend(); return; }
        _popup?.Dispose();

        var items = getLegend().ToArray();
        int height = Math.Clamp(items.Length * LogicalToDeviceUnits(25) + LogicalToDeviceUnits(18),
            LogicalToDeviceUnits(43), Math.Max(LogicalToDeviceUnits(43),
                Math.Min(LogicalToDeviceUnits(320), Canvas.Height)));
        int width = LogicalToDeviceUnits(205);
        var rows = new TableLayoutPanel { Size = new Size(width, height), ColumnCount = 2,
            RowCount = Math.Max(1, items.Length), AutoScroll = true, BackColor = UiTheme.Surface,
            Padding = new Padding(LogicalToDeviceUnits(9)), Margin = Padding.Empty };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(40)));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (items.Length == 0)
        {
            var empty = new Label { Text = "暂无可显示图层", AutoSize = true, ForeColor = UiTheme.TextSecondary };
            rows.Controls.Add(empty, 0, 0);
            rows.SetColumnSpan(empty, 2);
        }
        for (int i = 0; i < items.Length; i++)
        {
            PreviewLegendItem item = items[i];
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, LogicalToDeviceUnits(25)));
            var swatch = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            swatch.Paint += (sender, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                item.Draw(e.Graphics, swatch.DeviceDpi / 96f, new PointF(swatch.Width / 2f, swatch.Height / 2f));
            };
            rows.Controls.Add(swatch, 0, i);
            rows.Controls.Add(new Label { Text = item.Label, Dock = DockStyle.Fill, Margin = Padding.Empty,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = UiTheme.CaptionFont }, 1, i);
        }

        _popup = new ToolStripDropDown { Padding = new Padding(1), Margin = Padding.Empty };
        var popup = _popup;
        _popup.Items.Add(new ToolStripControlHost(rows) { AutoSize = false, Size = rows.Size,
            Margin = Padding.Empty, Padding = Padding.Empty });
        if (!SystemInformation.HighContrast)
        {
            _popup.Opened += (_, _) =>
            {
                using var outline = UiGeometry.Outline(popup.ClientRectangle, LogicalToDeviceUnits(UiTheme.OverlayRadius));
                var previous = popup.Region;
                popup.Region = new Region(outline);
                previous?.Dispose();
            };
        }
        _popup.Closing += (_, e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.AppClicked
                && _legend.RectangleToScreen(_legend.ClientRectangle).Contains(Cursor.Position))
                _ignoreAnchorClick = true;
        };
        _popup.Closed += (_, _) =>
        {
            _legend.Text = "图例 ▾";
            _legend.AccessibleDescription = "收起";
            UiTheme.ApplyButton(_legend, UiButtonRole.Subtle);
        };
        _legend.Text = "图例 ▴";
        _legend.AccessibleDescription = "展开";
        if (!SystemInformation.HighContrast)
        {
            _legend.BackColor = UiTheme.AccentSoft;
            _legend.FlatAppearance.BorderColor = UiTheme.BorderStrong;
        }
        _popup.Show(_legend, new Point(Math.Max(-_legend.Left, _legend.Width - width - _popup.Padding.Horizontal), _legend.Height));
    }

    internal static PreviewLegendItem MapLayer(MapInk ink, string? label = null)
    {
        var style = PreviewMapStyle.Style(ink);
        return new(label ?? style.Label, (graphics, unit, p) =>
        {
            if (ink is MapInk.Start or MapInk.Home or MapInk.Handle or MapInk.Cut or MapInk.Point or MapInk.SelectedPoint or MapInk.Centroid)
            {
                PreviewMapStyle.DrawMapSymbol(graphics, ink, p, unit);
                return;
            }
            using var pen = PreviewMapStyle.MapPen(ink, unit);
            if (ink == MapInk.Direction)
                PreviewMapStyle.Chevron(graphics, p, 1, 0, pen.Color, unit);
            else
                graphics.DrawLine(pen, p.X - 17 * unit, p.Y, p.X + 17 * unit, p.Y);
        });
    }

    internal static PreviewLegendItem LineKey(string label, Color color, float width, DashStyle dash = DashStyle.Solid) =>
        new(label, (graphics, unit, p) =>
        {
            using var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : color, width * unit)
                { DashStyle = dash };
            graphics.DrawLine(pen, p.X - 17 * unit, p.Y, p.X + 17 * unit, p.Y);
        });

    internal static PreviewLegendItem DotKey(string label, Color color) =>
        new(label, (graphics, unit, p) =>
        {
            using var brush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.WindowText : color);
            graphics.FillEllipse(brush, p.X - 3 * unit, p.Y - 3 * unit, 6 * unit, 6 * unit);
        });

    protected override void Dispose(bool disposing)
    {
        if (disposing) _popup?.Dispose();
        base.Dispose(disposing);
    }
}
