using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using MagOps.Reporting;

namespace MagOps.Desktop;

internal static class BasicRepeatDrawing
{
    public static byte[] Render(BasicRepeatSeries line) => Draw(line.Points, true, "起点距（m）");

    public static byte[]? RenderTrial(ReportStaticResult trial, double interval)
    {
        var first = trial.Curve.FirstOrDefault();
        if (first == null || trial.Kind == "GPS") return null;
        var points = new List<ReportMatchedPoint>();
        int segment = 0;
        DateTimeOffset? previous = null;
        foreach (var item in trial.Curve)
        {
            if (item.RawMagNt is not { } value) { segment++; continue; }
            if (previous.HasValue && (item.Time - previous.Value).TotalSeconds > interval * 1.2) segment++;
            var x = (item.Time - first.Time).TotalSeconds;
            points.Add(new(segment.ToString(CultureInfo.InvariantCulture), "", points.Count + 1, x, value, value, true, ""));
            previous = item.Time;
        }
        return points.Count == 0 ? null : Draw(points, false, "试验时间（s）");
    }

    public static byte[]? RenderSurvey(ReportRepeatResult pair)
    {
        if (pair.Excluded || pair.Matches.Count == 0) return null;
        int group = 0;
        ReportRepeatPoint? previous = null;
        var points = new List<ReportMatchedPoint>();
        foreach (var p in pair.Matches)
        {
            if (previous == null || previous.Fragment != p.Fragment || Math.Abs(previous.CheckCsvRow - p.CheckCsvRow) != 1)
                group++;
            points.Add(new(group.ToString(CultureInfo.InvariantCulture), "", p.CheckCsvRow, p.ChainageM, p.OriginalMagNt, p.CheckMagNt, true, ""));
            previous = p;
        }
        return Draw(points, true, "沿线位置（m）", raw: true);
    }

    private static byte[] Draw(IReadOnlyList<ReportMatchedPoint> data, bool paired, string label, bool raw = false)
    {
        const int width = 1950, height = 890;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        bitmap.SetResolution(300, 300);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Microsoft YaHei", 32, FontStyle.Regular, GraphicsUnit.Pixel);
        using var tickFont = new Font("Microsoft YaHei", 29, FontStyle.Regular, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(Color.FromArgb(27, 48, 62));
        using var axis = new Pen(ink.Color, 2.5f);
        using var grid = new Pen(Color.FromArgb(213, 222, 226), 2);
        using var original = new Pen(Color.FromArgb(35, 101, 151), 4);
        using var repeat = new Pen(Color.FromArgb(189, 78, 13), 4) { DashPattern = [4f, 2.5f] };
        using var removed = new Pen(Color.FromArgb(109, 111, 113), 3);
        using var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        var box = RectangleF.FromLTRB(237, 110, 1840, 735);
        double minX = data.Min(p => p.DistanceM), maxX = data.Max(p => p.DistanceM);
        double minY = data.Min(p => Math.Min(p.OriginalNt, p.RepeatNt)), maxY = data.Max(p => Math.Max(p.OriginalNt, p.RepeatNt));
        if (new[] { minX, maxX, minY, maxY }.Any(x => !double.IsFinite(x) || Math.Abs(x) > 1e10))
            throw new InvalidDataException("点对数值超出可绘制范围，请核对单位。");
        if (maxX == minX) { minX = minX < 0 ? minX - 0.5 : Math.Max(0, minX - 0.5); maxX += 0.5; }
        if (maxY == minY) { minY -= 0.5; maxY += 0.5; }
        static int Range(ref double min, ref double max, int target)
        {
            double raw = (max - min) / target;
            if (raw < 1e-9)
            {
                double mid = (min + max) / 2;
                min = mid - 0.01;
                max = mid + 0.01;
                raw = 0.02 / target;
            }
            double factor = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double step = ((raw / factor) switch { <= 1.25 => 1d, <= 2.2 => 2d, <= 3.4 => 2.5d, <= 7 => 5d, _ => 10d }) * factor;
            min = Math.Floor(min / step) * step;
            max = Math.Ceiling(max / step) * step;
            return Math.Max(1, (int)Math.Round((max - min) / step));
        }
        var padding = (maxY - minY) * 0.045;
        minY -= padding; maxY += padding;
        int xSteps = Range(ref minX, ref maxX, 8);
        int ySteps = Range(ref minY, ref maxY, 5);
        float X(double value) => box.Left + (float)((value - minX) / (maxX - minX)) * box.Width;
        float Y(double value) => box.Bottom - (float)((value - minY) / (maxY - minY)) * box.Height;
        string F(double value, double step)
        {
            var format = step switch { >= 10 => "0.#", >= 1 => "0.##", >= 0.01 => "0.###", >= 0.0001 => "0.#####", _ => "G9" };
            return value.ToString(format, CultureInfo.InvariantCulture);
        }
        void Mark(float x, float y)
        {
            g.DrawLine(removed, x - 6, y - 6, x + 6, y + 6);
            g.DrawLine(removed, x - 6, y + 6, x + 6, y - 6);
        }
        void Legend(Pen? pen, int x, string label)
        {
            if (pen != null) g.DrawLine(pen, x, 50, x + 85, 50);
            else Mark(x + 43, 50);
            g.DrawString(label, font, ink, x + 96, 29);
        }
        g.DrawString(!paired || raw ? "原始磁场（nT）" : "磁场值（nT）", font, ink, 35, 29);
        if (paired)
        {
            Legend(original, 825, "原测");
            Legend(repeat, 1100, "重复测量");
            if (data.Any(p => !p.Included)) Legend(null, 1470, "未参与计算");
        }
        for (int i = 0; i <= xSteps; i++)
        {
            double value = minX + (maxX - minX) * i / xSteps;
            float x = X(value);
            if (i > 0) g.DrawLine(grid, x, box.Top, x, box.Bottom);
            g.DrawString(F(value, (maxX - minX) / xSteps), tickFont, ink, x, box.Bottom + 34, centered);
        }
        for (int i = 0; i <= ySteps; i++)
        {
            double value = minY + (maxY - minY) * i / ySteps;
            float y = Y(value);
            if (i > 0) g.DrawLine(grid, box.Left, y, box.Right, y);
            g.DrawString(F(value, (maxY - minY) / ySteps), tickFont, ink, box.Left - 14, y, right);
        }
        g.DrawLine(axis, box.Left, box.Top, box.Left, box.Bottom);
        g.DrawLine(axis, box.Left, box.Bottom, box.Right, box.Bottom);
        g.DrawString(label, font, ink, box.Left + box.Width / 2, 840, centered);

        // Use the supplied abscissa. No connecting line may bridge a rejected point
        // or jump from one continuous measurement segment into another.
        foreach (var group in data.GroupBy(p => p.Segment))
        {
            var points = group.OrderBy(p => p.DistanceM).ToArray();
            void Series(Pen pen, Func<ReportMatchedPoint, double> get)
            {
                var segment = new List<PointF>();
                void Flush()
                {
                    if (segment.Count > 1) g.DrawLines(pen, segment.ToArray());
                    else if (segment.Count == 1) g.DrawEllipse(pen, segment[0].X - 3, segment[0].Y - 3, 6, 6);
                    segment.Clear();
                }
                for (int i = 0; i < points.Length; i++)
                {
                    var point = points[i];
                    float x = X(point.DistanceM), y = Y(get(point));
                    if (!point.Included)
                    {
                        Mark(x, y);
                        Flush();
                        continue;
                    }
                    segment.Add(new(x, y));
                }
                Flush();
            }
            Series(original, p => p.OriginalNt);
            if (paired) Series(repeat, p => p.RepeatNt);
        }

        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return output.ToArray();
    }
}
