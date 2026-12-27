using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using MagOps.Reporting;

namespace MagOps.Desktop;

// Use the same adopted, ordered rows as the text summary. Empty values have a separate marker.
internal static class BasicReportCharts
{
    public static byte[] Render(BasicGraph graph)
    {
        double[] numbers = graph.Values.Select(x => x.Value).OfType<double>().Where(double.IsFinite).ToArray();
        if (numbers.Length == 0) throw new InvalidDataException("逐线统计没有可绘制的有效数据。");
        const int width = 1950, height = 850;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        bitmap.SetResolution(300, 300);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Microsoft YaHei", 32, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Microsoft YaHei", 29, FontStyle.Regular, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(Color.FromArgb(25, 45, 56));
        using var bars = new SolidBrush(Color.FromArgb(51, 111, 140));
        using var rule = new Pen(Color.FromArgb(206, 216, 222), 2);
        using var axis = new Pen(ink.Color, 2.5f);
        using var average = new Pen(Color.FromArgb(160, 76, 8), 4) { DashStyle = DashStyle.Dash };
        using var missing = new Pen(Color.FromArgb(143, 50, 30), 4);
        using var left = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        using var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        using var center = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };
        string Format(double n) => n != 0 && (Math.Abs(n) < 1e-4 || Math.Abs(n) >= 1e6)
            ? n.ToString("0.##E+0", CultureInfo.InvariantCulture) : n.ToString("0.#####", CultureInfo.InvariantCulture);
        double scale = numbers.Max(Math.Abs);
        if (scale < 1e-12) scale = 1;
        if (scale > 1e12) throw new InvalidDataException("逐线图数值超出可绘制范围，请核对单位。");
        double raw = scale / 5, factor = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double step = ((raw / factor) switch { <= 1 => 1d, <= 2 => 2d, <= 2.5 => 2.5, <= 5 => 5d, _ => 10d }) * factor;
        double min = Math.Min(0, Math.Floor(numbers.Min() / step) * step);
        double max = Math.Max(step, Math.Ceiling(numbers.Max() / step) * step);
        double mean = numbers.Average();
        var ticks = Enumerable.Range(0, 1 + (int)Math.Round((max - min) / step)).Select(i => min + step * i).ToArray();
        float margin = Math.Max(108, ticks.Max(v => g.MeasureString(Format(v), small).Width) + 35);
        var plot = RectangleF.FromLTRB(margin, 107, width - 48, 674);
        float Y(double n) => plot.Bottom - (float)((n - min) / (max - min)) * plot.Height;
        string metric = graph.Role switch { ReportPlate.Offset => "平均偏航距", ReportPlate.Height => "平均离地飞高", _ => "动态噪声" };
        g.DrawString(metric + "（" + graph.Unit + "）", font, ink, plot.Left, 44, left);
        string avg = $"逐线等权平均  {BasicReportChecks.DisplayMetric(graph.Role, mean)} {graph.Unit}";
        float avgStart = plot.Right - g.MeasureString(avg, small).Width;
        g.DrawLine(average, avgStart - 108, 46, avgStart - 18, 46);
        g.DrawString(avg, small, ink, plot.Right, 44, right);
        foreach (double tick in ticks)
        {
            float y = Y(tick);
            g.DrawLine(rule, plot.Left, y, plot.Right, y);
            g.DrawString(Format(tick), small, ink, plot.Left - 16, y, right);
        }
        int count = graph.Values.Count;
        float stride = plot.Width / count;
        float bar = Math.Clamp(stride * .72f, 1f, 128f);
        float X(int i) => plot.Left + stride * (i + .5f);
        for (int i = 0; i < count; i++)
        {
            float x = X(i);
            if (graph.Values[i].Value is { } v)
            {
                float y = Y(v), zero = Y(0);
                g.FillRectangle(bars, x - bar / 2, Math.Min(zero, y), bar, Math.Max(1, Math.Abs(y - zero)));
            }
            else
            {
                g.DrawLine(missing, x - 7, plot.Bottom - 9, x + 7, plot.Bottom - 23);
                g.DrawLine(missing, x + 7, plot.Bottom - 9, x - 7, plot.Bottom - 23);
            }
        }
        g.DrawLine(average, plot.Left, Y(mean), plot.Right, Y(mean));
        g.DrawLine(axis, plot.Left, plot.Top, plot.Left, plot.Bottom);
        g.DrawLine(axis, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
        float longest = Math.Min(385, graph.Values.Max(v => g.MeasureString(v.Name, small).Width) + 30);
        int spacing = Math.Max(1, (int)Math.Ceiling(longest / stride));
        float previous = -width;
        for (int i = 0; i < count; i += spacing)
        {
            float x = X(i);
            float middle = Math.Clamp(x, longest / 2 + 6, width - longest / 2 - 6);
            if (middle < previous + longest - 5) continue;
            previous = middle;
            g.DrawLine(axis, x, plot.Bottom, x, plot.Bottom + 10);
            g.DrawString(graph.Values[i].Name, small, ink, new RectangleF(middle - longest / 2, 690, longest, 49), center);
        }
        string legend = $"测线号　　有效 {numbers.Length} / {count} 条";
        if (numbers.Length < count) legend += "　　× 为缺测";
        g.DrawString(legend, font, ink, width / 2, 792, center);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
