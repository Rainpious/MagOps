using System.Drawing.Drawing2D;

namespace MagOps.Desktop;

internal enum MapInk { Boundary, Zero, One, Covered, FocusMain, Group, Other, RouteContext, Extension, Connector, Access, Home, Handle, Cut, Preview, Warning, Direction, Start, Point, SelectedPoint, Measurement, Centroid, ExpandedBoundary }

internal static class PreviewMapStyle
{
    internal static readonly MapInk[] LegendOrder =
    [
        MapInk.Boundary, MapInk.ExpandedBoundary, MapInk.Group, MapInk.Warning, MapInk.Other, MapInk.RouteContext, MapInk.Extension, MapInk.Connector, MapInk.Access,
        MapInk.Zero, MapInk.One, MapInk.Covered, MapInk.FocusMain, MapInk.Home,
        MapInk.Start, MapInk.Handle, MapInk.Cut, MapInk.Direction, MapInk.Preview
    ];

    internal static Color Background => SystemInformation.HighContrast
        ? SystemColors.Window : Color.FromArgb(243, 247, 242);

    internal static Color AreaFill => SystemInformation.HighContrast
        ? SystemColors.Window : Color.FromArgb(226, 238, 231);

    internal static (string Label, Color Color, float Width, DashStyle Dash) Style(MapInk key) => key switch
    {
        MapInk.ExpandedBoundary => ("外扩设计边界", Color.FromArgb(180,75,12), 2f, DashStyle.Dash),
        MapInk.Boundary => ("工区边界", Color.FromArgb(73,89,103), 1.4f, DashStyle.Solid),
        MapInk.Zero => ("零交会", Color.FromArgb(109,75,158), 1.45f, DashStyle.DashDot),
        MapInk.One => ("一次交会", Color.FromArgb(64,116,148), 1.4f, DashStyle.Dash),
        MapInk.Covered => ("至少两次交会", Color.FromArgb(164,178,187), 1.05f, DashStyle.Solid),
        MapInk.FocusMain => ("选中正式测线", Color.FromArgb(35,70,148), 2.5f, DashStyle.Solid),
        MapInk.Group => ("当前执行段", Color.FromArgb(0,107,111), 3.3f, DashStyle.Solid),
        MapInk.Other => ("其他切割线", Color.FromArgb(121,160,161), 1.6f, DashStyle.Solid),
        MapInk.RouteContext => ("其他正式测线", Color.FromArgb(126,161,160), 1.15f, DashStyle.Solid),
        MapInk.Extension => ("切割线外延", Color.FromArgb(0,107,111), 2.3f, DashStyle.Custom),
        MapInk.Connector => ("连接段", Color.FromArgb(174,32,103), 2.5f, DashStyle.Dash),
        MapInk.Access => ("接入 / 返航", Color.FromArgb(91,103,117), 2f, DashStyle.Dot),
        MapInk.Point => ("坐标点", Color.FromArgb(73,89,103), 1.4f, DashStyle.Solid),
        MapInk.SelectedPoint => ("选中坐标点", Color.FromArgb(0,107,111), 1.4f, DashStyle.Solid),
        MapInk.Measurement => ("A / B 测量", Color.FromArgb(35,70,148), 2f, DashStyle.Dash),
        MapInk.Centroid => ("面积重心", Color.FromArgb(0,107,111), 2.5f, DashStyle.Solid),
        MapInk.Start => ("航线总起点", Color.FromArgb(43,109,56), 1.7f, DashStyle.Solid),
        MapInk.Home => ("起降点", Color.FromArgb(43,109,56), 1.7f, DashStyle.Solid),
        MapInk.Handle => ("整组拖动手柄", Color.FromArgb(37,81,140), 1.7f, DashStyle.Solid),
        MapInk.Cut => ("母线切点", Color.FromArgb(110,55,152), 1.5f, DashStyle.Solid),
        MapInk.Warning => ("当前超限架次执行段", UiTheme.Danger, 3.3f, DashStyle.Solid),
        MapInk.Direction => ("飞行方向", Color.FromArgb(0,107,111), 2.1f, DashStyle.Solid),
        MapInk.Preview => ("编辑预览", Color.DarkOrange, 2f, DashStyle.Solid),
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    internal static Pen MapPen(MapInk key, float unit)
    {
        var style = Style(key);
        var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : style.Color, style.Width * unit);
        if (style.Dash == DashStyle.Custom) pen.DashPattern = [6f, 3f];
        else pen.DashStyle = style.Dash;
        return pen;
    }

    internal static void DrawMapSymbol(Graphics g, MapInk key, PointF p, float unit)
    {
        float r = unit * (key == MapInk.Cut ? 3.5f : 6.5f);
        using var pen = MapPen(key,unit);
        using var fill = new SolidBrush(key == MapInk.Home ? Color.Honeydew : key == MapInk.Cut ? pen.Color : Color.White);
        if (key is MapInk.Point or MapInk.SelectedPoint)
        {
            float radius = (key == MapInk.Point ? 3.5f : 5f) * unit;
            var dot = new RectangleF(p.X - radius, p.Y - radius, radius * 2, radius * 2);
            if (key == MapInk.Point) { g.FillEllipse(SystemBrushes.Window, dot); g.DrawEllipse(pen, dot); }
            else { using var brush = new SolidBrush(pen.Color); g.FillEllipse(brush, dot); }
            return;
        }
        if (key == MapInk.Centroid)
        {
            g.DrawEllipse(pen, p.X - r, p.Y - r, 2 * r, 2 * r);
            g.DrawLine(pen, p.X - 10 * unit, p.Y, p.X + 10 * unit, p.Y);
            g.DrawLine(pen, p.X, p.Y - 10 * unit, p.X, p.Y + 10 * unit);
            return;
        }
        if (key == MapInk.Start) { using var dot = new SolidBrush(pen.Color); g.FillEllipse(dot, p.X-r,p.Y-r,2*r,2*r); return; }
        if (key == MapInk.Cut) { g.FillRectangle(fill,p.X-r,p.Y-r,2*r,2*r); return; }
        PointF[] shape = key == MapInk.Home
            ? [new(p.X,p.Y-r),new(p.X+r,p.Y+r),new(p.X-r,p.Y+r)]
            : [new(p.X,p.Y-r),new(p.X+r,p.Y),new(p.X,p.Y+r),new(p.X-r,p.Y)];
        g.FillPolygon(fill,shape); g.DrawPolygon(pen,shape);
    }

    internal static void Chevron(Graphics g, PointF p, float dx, float dy, Color color, float unit)
    {
        float r = 9f * unit;
        PointF[] path = [new(p.X-r*dx/2-r*dy*.5f,p.Y-r*dy/2+r*dx*.5f),
                        new(p.X+r*dx/2,p.Y+r*dy/2),
                        new(p.X-r*dx/2+r*dy*.5f,p.Y-r*dy/2-r*dx*.5f)];
        using var halo = new Pen(Color.White, 4.5f*unit) { LineJoin = LineJoin.Round };
        using var ink = new Pen(color, 2.1f*unit) { LineJoin = LineJoin.Round };
        g.DrawLines(halo,path); g.DrawLines(ink,path);
    }


    internal static double GridStep(double pixelsPerMetre, float unit) =>
        new[] { 50d, 100, 250, 500, 1000, 2000, 5000, 10000, 25000, 50000, 100000, 250000 }
            .FirstOrDefault(distance => distance * pixelsPerMetre >= 53 * unit, 500000);

    internal static void DrawGrid(Graphics graphics, Rectangle viewport, double pixelsPerMetre, float unit, PointF origin)
    {
        double step = GridStep(pixelsPerMetre, unit) * pixelsPerMetre;
        if (!double.IsFinite(step) || step < 1 || SystemInformation.HighContrast) return;
        using var pen = new Pen(Color.FromArgb(45, 119, 143, 132), .65f * unit);
        double firstX = viewport.Left + ((origin.X - viewport.Left) % step + step) % step;
        double firstY = viewport.Top + ((origin.Y - viewport.Top) % step + step) % step;
        for (double x = firstX; x < viewport.Right; x += step)
            graphics.DrawLine(pen, (float)x, viewport.Top, (float)x, viewport.Bottom);
        for (double y = firstY; y < viewport.Bottom; y += step)
            graphics.DrawLine(pen, viewport.Left, (float)y, viewport.Right, (float)y);
    }

    internal static void DrawMapReferences(Graphics graphics, Size size, Font font, float unit, double pixelsPerMetre)
    {
        if (size.Width < 100 * unit || size.Height < 80 * unit) return;
        using var text = new Font(font.FontFamily, 8, FontStyle.Regular);
        var ink = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(52, 79, 72);
        using var brush = new SolidBrush(ink);
        using var tile = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(239, 250, 252, 249));
        using var pen = new Pen(ink, 1.1f * unit);
        graphics.FillRectangle(tile, 8 * unit, 8 * unit, 23 * unit, 40 * unit);
        graphics.DrawString("N", text, brush, 14 * unit, 9 * unit);
        graphics.FillPolygon(brush, [new PointF(19.5f * unit, 25 * unit), new PointF(14.5f * unit, 40 * unit),
            new PointF(19.5f * unit, 37 * unit), new PointF(24.5f * unit, 40 * unit)]);
        var step = GridStep(pixelsPerMetre, unit);
        var bar = (float)(step * pixelsPerMetre);
        if (bar <= 0 || bar > size.Width - 28 * unit) return;
        var label = step < 1000 ? $"{step:0} m" : $"{step / 1000:0.##} km";
        float x = 14 * unit, y = size.Height - 12 * unit;
        graphics.FillRectangle(tile, x - 6 * unit, y - 18 * unit, bar + 12 * unit, 24 * unit);
        graphics.DrawString(label, text, brush, x - 2 * unit, y - 17 * unit);
        graphics.DrawLine(pen, x, y, x + bar, y);
        graphics.DrawLine(pen, x, y - 3 * unit, x, y + 2 * unit);
        graphics.DrawLine(pen, x + bar, y - 3 * unit, x + bar, y + 2 * unit);
    }
}
