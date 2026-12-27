using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using MagOps.Reporting;
using static MagOps.Reporting.BasicMaterialMap;

namespace MagOps.Desktop;

internal static class BasicMaterialDrawing
{
    public static byte[] Render(BasicMaterialMap material)
    {
        var pts = material.Paths.SelectMany(p => p.Points).ToArray();
        double left = pts.Min(p => p.East), right = pts.Max(p => p.East);
        double bottom = pts.Min(p => p.North), top = pts.Max(p => p.North);
        double dx = right - left, dy = top - bottom;
        if (dx < .01 || dy < .01) throw new InvalidDataException("工作范围的投影宽度或高度无效，无法生成实际材料图。");
        const int w = 2180;
        int h = (int)Math.Clamp(1630 * dy / dx + 370, 1430, 2460);
        const int l = 236, t = 58, r = w - 60;
        int b = h - 330;
        // Reserve clear space inside the frame for the north symbol and scale bar.
        RectangleF map = RectangleF.FromLTRB(l + 68, t + 68, r - 480, b - 86);
        double factor = Math.Min(map.Width / dx, map.Height / dy);
        float X(double e) => (float)(map.Left + map.Width / 2 + (e - left - dx / 2) * factor);
        float Y(double n) => (float)(map.Top + map.Height / 2 - (n - bottom - dy / 2) * factor);
        PointF XY(ReportXY p) => new(X(p.East), Y(p.North));
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        bmp.SetResolution(330, 330);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var normal = new Font("Microsoft YaHei", 33, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Microsoft YaHei", 30, FontStyle.Regular, GraphicsUnit.Pixel);
        using var bold = new Font("Arial", 44, FontStyle.Bold, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(Color.FromArgb(26, 36, 39));
        using var frame = new Pen(ink.Color, 3);
        using var grid = new Pen(Color.FromArgb(218, 225, 228), 1.6f);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var end = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        double RoundDown(double raw)
        {
            double exp = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            return (raw / exp >= 5 ? 5 : raw / exp >= 2 ? 2 : 1) * exp;
        }
        double jump = RoundDown(660 / factor);
        double emin = left + (l - X(left)) / factor, emax = left + (r - X(left)) / factor;
        double nmin = bottom + (Y(bottom) - b) / factor, nmax = bottom + (Y(bottom) - t) / factor;
        string Label(double q) => q.ToString(jump >= 1 ? "0" : "0.###", CultureInfo.InvariantCulture);
        for (double e = Math.Ceiling(emin / jump) * jump; e <= emax; e += jump)
        {
            float x = X(e);
            if (x < l + 87 || x > r - 75) continue;
            g.DrawLine(grid, x, t, x, b);
            g.DrawLine(frame, x, b, x, b + 15);
            g.DrawString(Label(e), small, ink, x, b + 46, center);
        }
        for (double n = Math.Ceiling(nmin / jump) * jump; n <= nmax; n += jump)
        {
            float y = Y(n);
            if (y < t + 26 || y > b - 26) continue;
            g.DrawLine(grid, l, y, r, y);
            g.DrawLine(frame, l - 15, y, l, y);
            g.DrawString(Label(n), small, ink, l - 22, y, end);
        }
        using var edge = new Pen(Color.FromArgb(40, 48, 54), 4.7f);
        using var hole = new Pen(Color.FromArgb(40, 48, 54), 4.7f) { DashStyle = DashStyle.DashDot };
        using var plan = new Pen(Color.FromArgb(154, 160, 167), 4.4f) { DashStyle = DashStyle.Dash };
        using var survey = new Pen(Color.FromArgb(12, 97, 151), 4.8f);
        using var tieDesign = new Pen(Color.FromArgb(160, 95, 15), 3.8f) { DashStyle = DashStyle.Dash };
        using var repeat = new Pen(Color.FromArgb(179, 58, 27), 5.8f) { DashStyle = DashStyle.Dash };
        using var tie = new Pen(Color.FromArgb(112, 54, 143), 5.1f);
        (string Key, Pen Stroke)[] layers = [(Design, plan), (TieDesign, tieDesign), (Measured, survey), (Check, repeat), (Tie, tie), (Boundary, edge), (Hole, hole)];
        foreach (var (kind, stroke) in layers)
            foreach (var path in material.Paths.Where(p => p.Kind == kind))
            {
                var points = path.Points.Select(XY).ToArray();
                if (points.Length == 1) g.DrawEllipse(stroke, points[0].X - 2, points[0].Y - 2, 4, 4);
                else if (points.Length > 1) g.DrawLines(stroke, points);
            }
        g.DrawRectangle(frame, l, t, r - l, b - t);
        // Split black/white needle with a circular collar, pointing along increasing northing.
        const float northX = r - 157, northY = t + 210;
        g.FillRectangle(Brushes.White, northX - 78, northY - 175, 156, 350);
        g.DrawString("N", bold, ink, northX, northY - 140, center);
        g.DrawEllipse(frame, northX - 48, northY - 48, 96, 96);
        PointF tip = new(northX, northY - 105), heel = new(northX, northY + 44);
        PointF[] arrow = [tip, new(northX - 33, northY + 88), heel, new(northX + 33, northY + 88)];
        g.FillPolygon(Brushes.White, arrow);
        g.FillPolygon(ink, new[] { tip, arrow[1], heel });
        g.DrawPolygon(frame, arrow);
        g.DrawString("格网北", small, ink, northX, northY + 133, center);
        // One projection metre has exactly the same pixel length on both axes.
        double distance = RoundDown(360 / factor);
        float bar = (float)(distance * factor);
        float barX = r - 76 - bar, barY = b - 101;
        g.FillRectangle(Brushes.White, barX - 24, barY - 32, bar + 85, 115);
        for (int j = 0; j < 4; j++) if (j % 2 == 0) g.FillRectangle(ink, barX + j * bar / 4, barY, bar / 4, 17);
        g.DrawRectangle(frame, barX, barY, bar, 17);
        g.DrawString("0", small, ink, barX, barY + 46, center);
        g.DrawString(distance.ToString("0.####", CultureInfo.InvariantCulture) + " m", small, ink, barX + bar, barY + 46, center);
        var active = layers.Where(z => material.Paths.Any(p => p.Kind == z.Key)).ToList();
        int across = active.Count > 6 ? 4 : active.Count;
        float itemWidth = (r - l) / (float)across;
        for (int i = 0; i < active.Count; i++)
        {
            float x = l + itemWidth * (i % across) + 12;
            float y = b + 126 + (i / across) * 59;
            g.DrawLine(active[i].Stroke, x, y, x + 82, y);
            g.DrawString(active[i].Key, normal, ink, x + 98, y - 24);
        }
        g.DrawString($"WGS 84 高斯投影　中央经线 {material.Meridian:0.####}°　东、北坐标单位为 m", small, ink,
            (l + r) / 2, b + (active.Count > 6 ? 264 : 219), center);
        using var stream = new MemoryStream();
        bmp.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
