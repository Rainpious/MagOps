using MagOps.Core.Routes;
using MagOps.Core.SurveyPlanning;
using Media = System.Windows.Media;
using P = System.Windows.Point;
using XY = MagOps.Core.SurveyPlanning.SurveyBoundaryPoint;

namespace MagOps.Desktop;

internal static class RouteMarginDesign
{
    internal static (SurveyLinePlanResult Plan, RouteMargins Snapshot) Create(
        IReadOnlyList<XY> source, SurveyLinePlanOptions options, double buffer, double extension)
    {
        if (!double.IsFinite(buffer + extension) || buffer < 0 || extension < 0 ||
            buffer > 10000 || extension > 10000)
            throw new InvalidDataException("请核对外扩和每端延长距离。");
        var original = SurveyRegionGeometry.FromSinglePolygon(source).Polygons[0].OuterRing.ToArray();
        var design = buffer > 0 ? Offset(original, buffer) : original;
        var plan = new SurveyLinePlanner().Plan(design, options);
        if (plan.Lines.Count == 0) throw new InvalidDataException("当前边界和参数没有生成有效测线。");
        var tails = new List<SurveyLineSegment>();
        XY Extend(XY point, XY other)
        {
            double dx = point.X - other.X, dy = point.Y - other.Y;
            double scale = extension / Math.Sqrt(dx * dx + dy * dy);
            var end = new XY(point.X + scale * dx, point.Y + scale * dy);
            tails.Add(new(point, end));
            return end;
        }
        if (extension > 0)
        {
            foreach (var line in plan.Lines)
            {
                // Ordered along the survey axis. Leave the inner ends at concave breaks intact.
                var parts = line.Segments;
                var first = parts[0];
                var last = parts[^1];
                parts[0] = first with { Start = Extend(first.Start, first.End) };
                parts[^1] = parts[^1] with { End = Extend(last.End, last.Start) };
            }
        }
        return (plan, new(buffer, extension, original, design, tails.ToArray()));
    }

    // Use the desktop's existing geometry library in local metre coordinates.
    // A round stroke union removes inner joins at re-entrant corners.
    private static XY[] Offset(XY[] ring, double distance)
    {
        var origin = ring[0];
        P Local(XY q) => new(q.X - origin.X, q.Y - origin.Y);
        var path = new Media.StreamGeometry();
        using (var c = path.Open())
        {
            c.BeginFigure(Local(origin), true, true);
            c.PolyLineTo(ring.Skip(1).Select(Local).ToArray(), true, false);
        }
        var pen = new Media.Pen(Media.Brushes.Black, 2 * distance) { LineJoin = Media.PenLineJoin.Round };
        const double tolerance = .01;
        const Media.ToleranceType absolute = Media.ToleranceType.Absolute;
        var stroke = path.GetWidenedPathGeometry(pen, tolerance, absolute);
        var union = Media.Geometry.Combine(path, stroke, Media.GeometryCombineMode.Union, null, tolerance, absolute)
            .GetFlattenedPathGeometry(tolerance, absolute);
        if (union.Figures.Count != 1)
            throw new InvalidDataException("外扩后产生内孔或多个轮廓，请调整外扩距离或分区处理。");
        var figure = union.Figures[0];
        var points = new List<P> { figure.StartPoint };
        foreach (var segment in figure.Segments)
        {
            if (segment is Media.PolyLineSegment poly) points.AddRange(poly.Points);
            else if (segment is Media.LineSegment line) points.Add(line.Point);
            else throw new InvalidDataException("外扩轮廓转换失败。");
        }
        // The native stroker uses floats. Snap local coordinates to millimetres
        // so sub-millimetre noise cannot drop a line exactly on the far edge.
        return SurveyRegionGeometry.FromSinglePolygon(points.Select(q =>
            new XY(Math.Round(q.X, 3) + origin.X, Math.Round(q.Y, 3) + origin.Y)).ToArray()).Polygons[0].OuterRing.ToArray();
    }

    internal static SurveyRegionGeometry Allowed(RouteMargins snapshot)
    {
        // Only the measured tails get a narrow corridor. A blanket tolerance would
        // also permit crossing unapproved gaps in concave boundaries.
        var polygons = new List<SurveyRegionPolygon> { new(snapshot.Design, []) };
        foreach (var tail in snapshot.Tails)
        {
            if (!double.IsFinite(tail.Length) || tail.Length <= 0 ||
                Math.Abs(tail.Length - snapshot.ExtensionM) > 1e-5)
                throw new InvalidDataException("端点延长记录异常，请重新生成航线。");
            double x = (tail.Start.Y - tail.End.Y) * .02 / tail.Length;
            double y = (tail.End.X - tail.Start.X) * .02 / tail.Length;
            XY Shift(XY p, int sign) => new(p.X + sign * x, p.Y + sign * y);
            polygons.Add(new([Shift(tail.Start, 1), Shift(tail.End, 1),
                Shift(tail.End, -1), Shift(tail.Start, -1)], []));
        }
        return new(polygons);
    }
}
