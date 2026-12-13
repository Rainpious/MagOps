using System.Drawing.Drawing2D;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal enum ContourView { Area, Design, Terrain }

internal readonly record struct ContourStyle(int Stride, int FineAlpha, int IndexAlpha)
{
    internal static ContourStyle For(ContourView view, double shortSideDip, double zoom)
    {
        // Filter whole levels only. A multiple of five is always retained, even between two even levels.
        int stride = shortSideDip * zoom < 240 || zoom < .75 ? 5 : zoom >= 1.6 ? 1 : 2;
        return view switch
        {
            ContourView.Design => new(stride, 46, 102),
            ContourView.Terrain => new(stride, 128, 217),
            _ => new(stride, 71, 140)
        };
    }

    internal bool Includes(int level) => level % 5 == 0 || level % Stride == 0;
    internal string Description(int interval) => Stride == 5
        ? $"仅计曲线 {5 * interval} m"
        : $"普通 {Stride * interval} m · 计曲线 {5 * interval} m";

    private static Color Ink => Color.FromArgb(147, 134, 116);
    private static Color Stroke(int alpha) => SystemInformation.HighContrast
        ? SystemColors.WindowText : Color.FromArgb(alpha, Ink);

    internal PreviewLegendItem Legend(int interval)
    {
        var index = Stroke(IndexAlpha);
        return new PreviewLegendItem(Description(interval), (g, u, p) =>
        {
            using var pen = new Pen(index, .85f * u);
            g.DrawLine(pen, p.X - 11 * u, p.Y, p.X + 11 * u, p.Y);
        });
    }

    internal void Draw(Graphics graphics, Size viewport, float unit, TerrainContours layer,
        Func<double, double, PointF> project, PointF[] vertices, bool showLabels)
    {
        using var fine = new GraphicsPath();
        using var index = new GraphicsPath();
        var labels = new List<(PointF At, int Height)>();
        var bounds = new Rectangle(Point.Empty, viewport);
        bounds.Inflate(-(int)(44 * unit), -(int)(38 * unit));
        foreach (var s in layer.Segments)
        {
            if (!Includes(s.Level)) continue;
            var a = project(s.X1, s.Y1);
            var b = project(s.X2, s.Y2);
            if (Math.Max(a.X, b.X) < 0 || Math.Min(a.X, b.X) > viewport.Width ||
                Math.Max(a.Y, b.Y) < 0 || Math.Min(a.Y, b.Y) > viewport.Height) continue;
            bool major = s.Level % 5 == 0;
            var path = major ? index : fine;
            path.StartFigure();
            path.AddLine(a, b);
            if (!major || !showLabels || viewport.Height < 170 * unit || labels.Count >= 5 ||
                !bounds.Contains(Point.Round(a))) continue;
            int elevation = s.Level * layer.Interval;
            if (labels.Any(l => l.Height == elevation ||
                (Math.Abs(l.At.X - a.X) < 148 * unit && Math.Abs(l.At.Y - a.Y) < 90 * unit)) || NearEdge(a)) continue;
            labels.Add((a, elevation));
        }
        using var thin = new Pen(Stroke(FineAlpha), .55f * unit);
        using var bold = new Pen(Stroke(IndexAlpha), .85f * unit);
        if (fine.PointCount > 0) graphics.DrawPath(thin, fine);
        if (index.PointCount > 0) graphics.DrawPath(bold, index);

        foreach (var (at, height) in labels)
        {
            string text = height.ToString();
            var size = TextRenderer.MeasureText(graphics, text, UiTheme.CaptionFont, Size.Empty, TextFormatFlags.NoPadding);
            var origin = new Point((int)at.X - size.Width / 2, (int)at.Y - size.Height / 2);
            TextRenderer.DrawText(graphics, text, UiTheme.CaptionFont, origin,
                SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(118, 106, 87),
                PreviewMapStyle.Background, TextFormatFlags.NoPadding);
        }

        bool NearEdge(PointF point)
        {
            if (vertices.Length == 0) return false;
            PointF start = vertices[^1];
            foreach (var end in vertices)
            {
                float dx = end.X - start.X, dy = end.Y - start.Y;
                float x = point.X - start.X, y = point.Y - start.Y;
                float t = Math.Clamp((x * dx + y * dy) / Math.Max(.001f, dx * dx + dy * dy), 0, 1);
                if (Math.Abs(x - t * dx) < 31 * unit && Math.Abs(y - t * dy) < 17 * unit) return true;
                start = end;
            }
            return false;
        }
    }
}
