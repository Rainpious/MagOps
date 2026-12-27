using static MagOps.Desktop.PreviewMapStyle;
using System.ComponentModel;
using System.Drawing.Drawing2D;
using MagOps.Core.Routes;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class RoutePreviewPanel : Panel
{
    private float UiScale => Math.Max(1f, DeviceDpi / 96f);
    private float PlotLeft => 26f * UiScale;
    private float PlotRight => 20f * UiScale;
    private float PlotTop => 24f * UiScale;
    private float PlotBottom => 25f * UiScale;
    private readonly PreviewNavigation _navigation;
    private RoutePlanResult? _navigationPlan;
    private IReadOnlyList<IReadOnlyList<IReadOnlyList<AccessPoint>>> _boundary = [];
    private IReadOnlyList<IReadOnlyList<IReadOnlyList<(double X, double Y)>>> _physicalBoundary = [];
    private readonly HashSet<MapInk> _usedLayers = [];
    private readonly List<(int Sortie, PointF Start, PointF End)> _routeHits = [];
    private bool _consumeCutClick;
    private RoutePlanResult? _physicalPlan;
    private double _longitudeScale = 1;


    internal event Action<int>? SortieClicked;
    internal IEnumerable<MapInk> VisibleLayers => LegendOrder.Where(_usedLayers.Contains);
    private TerrainContours? _terrain;
    private ContourStyle TerrainStyle => ContourStyle.For(ContourView.Design, Math.Min(Width, Height) / UiScale, _navigation.Zoom);

    internal IEnumerable<PreviewLegendItem> MapLegend()
    {
        if (_terrain != null) yield return TerrainStyle.Legend(_terrain.Interval);
        foreach (var ink in VisibleLayers) yield return PreviewMapFrame.MapLayer(ink);
    }

    internal void SetTerrain(TerrainContours? layer)
    {
        _terrain = layer;
        Invalidate();
    }

    internal void SetBoundary(IReadOnlyList<IReadOnlyList<IReadOnlyList<AccessPoint>>> value)
    {
        _boundary = value;
        UpdatePhysicalBoundary();
        Invalidate();
    }

    private (double X, double Y)[] _expandedOutline = [];

    private void UpdatePhysicalBoundary()
    {
        _expandedOutline = [];
        if (Plan?.Margins is { } margins)
        {
            _physicalBoundary = [[margins.Original.Select(p => (p.X, p.Y)).ToArray()]];
            if (margins.BufferM > 0)
                _expandedOutline = margins.Design.Select(p => (p.X, p.Y)).ToArray();
            return;
        }
        _physicalBoundary = Plan is null ? [] : _boundary.Select(polygon =>
            (IReadOnlyList<IReadOnlyList<(double, double)>>)polygon.Select(ring =>
                (IReadOnlyList<(double, double)>)ring.Select(AccessPhysical).ToArray()).ToArray()).ToArray();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal IReadOnlyList<RouteSortieViewRow> SortieRows { get; set; } = [];

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public RoutePlanResult? Plan { get; set; }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedSortieIndex { get; set; } = -1;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedSortieState { get; set; } = "";

    // Runtime-only callback from MainForm. Keeping this internal avoids adding
    // another public WinForms-designer property while still letting the
    // preview distinguish edited/reversed sorties even when they are not
    // currently selected.
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<RouteSortie, string>? SortieStateResolver { get; set; }

    public event Action<RouteEndpoint>? EndpointClicked;
    public event Action<double, double>? MapPointClicked;

    public RoutePreviewPanel()
    {
        SetStyle(ControlStyles.Selectable, true);
        DoubleBuffered = true;
        BackColor = Background;
        _navigation = new PreviewNavigation(this);
        Resize += (_, _) => Invalidate();
    }
    public event Action<PointF, PointF>? CutLineDrawn;
    private bool _drawCutLine;
    private Point _cutLineStart;
    private Point _cutLineCurrent;

    internal void BeginCutLineDrawing()
    {
        _drawCutLine = true;
        AccessibleDescription = "拖出切分线，按 Esc 退出绘制。";
        Cursor = Cursors.Cross;
        Invalidate();
    }

    internal (double X, double Y)? WorldPoint(Point point) => WorldFromScreen(point);

    internal (double MinX, double MaxX, double MinY, double MaxY)? WorldBounds()
    {
        if (Plan is null || Plan.Inference.Endpoints.Count == 0) return null;
        return (Plan.Inference.Endpoints.Min(x => x.X), Plan.Inference.Endpoints.Max(x => x.X),
            Plan.Inference.Endpoints.Min(x => x.Y), Plan.Inference.Endpoints.Max(x => x.Y));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var focusCue = _navigation.BeginPaint(e.Graphics);
        _usedLayers.Clear();
        _routeHits.Clear();
        if (Plan is not null && !ReferenceEquals(_physicalPlan, Plan))
        {
            _physicalPlan = Plan;
            _longitudeScale = Plan.Inference.Endpoints.Count > 0
                ? Math.Cos(Plan.Inference.Endpoints.Average(point => point.Y) * Math.PI / 180d)
                : 1;
        }
        if (!ReferenceEquals(_navigationPlan, Plan))
        {
            _navigationPlan = Plan;
            UpdatePhysicalBoundary();
            _navigation.SetDataKey(Plan is null ? null : new { Plan.Mode, Plan.CentralMeridian, Points = Plan.Inference.Endpoints.Select(p => new { p.X, p.Y }).ToArray() });
        }
        if (Plan is null || Plan.Inference.Endpoints.Count == 0)
        {
            DrawEmptyState(e.Graphics);
            return;
        }

        if (!TryCreateTransform(out Func<(double X, double Y), PointF> screen, out double scale))
            return;

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var origin = screen((0, 0));
        double pixelsPerMetre = scale * _navigation.Zoom / MetresPerWorldUnit;
        using var areaBrush = new SolidBrush(AreaFill);
        using var boundaryPen = MapPen(MapInk.Boundary, UiScale);
        foreach (var polygon in _physicalBoundary)
        {
            using var geometry = new GraphicsPath(FillMode.Alternate);
            foreach (var ring in polygon.Where(r => r.Count >= 3))
                geometry.AddPolygon(ring.Select(screen).ToArray());
            if (geometry.PointCount == 0) continue;
            e.Graphics.FillPath(areaBrush, geometry);
            e.Graphics.DrawPath(boundaryPen, geometry);
            _usedLayers.Add(MapInk.Boundary);
        }
        DrawGrid(e.Graphics, ClientRectangle, pixelsPerMetre, UiScale, origin);
        if (_terrain != null)
            TerrainStyle.Draw(e.Graphics, ClientSize, UiScale, _terrain,
                (x, y) => screen(Plan.Mode == "projected" ? (x, y) : ToPhysical(x, y, false)), [], false);

        // The overview uses the flown geometry once. Reference lines are needed
        // before a plan exists and while choosing a cut across the mother lines.
        if (Plan.Sorties.Count == 0 || _drawCutLine)
        using (var basePen = MapPen(MapInk.RouteContext, UiScale))
        {
            foreach (string line in Plan.Inference.OrderedLines)
            {
                RouteEndpoint[] pair = Plan.Inference.Grouped[line];
                if (pair.Length < 2) continue;
                e.Graphics.DrawLine(basePen, screen(ToPhysical(pair[0])), screen(ToPhysical(pair[1])));
                _usedLayers.Add(MapInk.RouteContext);
            }
        }

        using (var cutPen = MapPen(MapInk.Preview, UiScale))
        {
            foreach (RouteExecutionSegment segment in Plan.ExecutionSegments
                         .Where(x => x.CutLineStartX != x.CutLineEndX || x.CutLineStartY != x.CutLineEndY)
                         .DistinctBy(x => x.CutOperationId))
            {
                e.Graphics.DrawLine(cutPen, screen(ToPhysical(segment.CutLineStartX, segment.CutLineStartY, null)),
                    screen(ToPhysical(segment.CutLineEndX, segment.CutLineEndY, null)));
                DrawMapSymbol(e.Graphics, MapInk.Cut, screen(ToPhysical(segment.CutX, segment.CutY, null)), UiScale);
                _usedLayers.Add(MapInk.Preview);
                _usedLayers.Add(MapInk.Cut);
            }
        }

        var accessRows = LaunchSitePlanning.Enabled ? (DraftRows ?? (ReferenceEquals(Plan, AssessedPlan) && ConfirmedRows?.Count == Plan.Sorties.Count ? ConfirmedRows : RouteAccessPlanner.Assess(Plan))) : Array.Empty<SortieAccessAssessment>();
        for (int i = 0; i < Plan.Sorties.Count; i++)
            if (i != SelectedSortieIndex) DrawSortie(e.Graphics, screen, i, accessRows);
        if (SelectedSortieIndex >= 0 && SelectedSortieIndex < Plan.Sorties.Count)
            DrawSortie(e.Graphics, screen, SelectedSortieIndex, accessRows);

        if (_expandedOutline.Length >= 3)
        {
            using var expanded = MapPen(MapInk.ExpandedBoundary, UiScale);
            e.Graphics.DrawPolygon(expanded, _expandedOutline.Select(screen).ToArray());
            _usedLayers.Add(MapInk.ExpandedBoundary);
        }
        if ((SiteDraft ?? Plan.AccessPlanning) is { } access)
        {
            using var roadPen = new Pen(Color.FromArgb(140, Color.SlateGray), 1.5f);
            foreach (var road in access.Roads) foreach (var segment in road.Segments)
                e.Graphics.DrawLines(roadPen, segment.Select(p => screen(AccessPhysical(p))).ToArray());
            foreach (var site in LaunchSitePlanning.Enabled ? access.Sites : [])
            {
                var p = screen(AccessPhysical(new(site.Longitude, site.Latitude)));
                using var brush = new SolidBrush(site.Enabled ? Color.OrangeRed : Color.Gray);
                if (DraftNewIds.Contains(site.Id)) e.Graphics.DrawEllipse(Pens.DarkCyan, p.X-6,p.Y-6,12,12);
                else e.Graphics.FillEllipse(brush, p.X - 4, p.Y - 4, 8, 8);
                if (SiteDraft != null && site.Id == SelectedSite) e.Graphics.DrawEllipse(Pens.Blue,p.X-9,p.Y-9,18,18);
                TextRenderer.DrawText(e.Graphics, site.Name, Font, new Point((int)p.X + 5, (int)p.Y), Color.DarkRed);
            }
        }
        if (LaunchSitePlanning.Enabled && SiteDraft is null)
            foreach (var site in Suggestions)
            {
                var p = screen(AccessPhysical(new(site.Longitude,site.Latitude)));
                e.Graphics.DrawEllipse(Pens.DarkCyan, p.X-6,p.Y-6,12,12);
                TextRenderer.DrawText(e.Graphics,site.Name,Font,new Point((int)p.X+7,(int)p.Y),Color.DarkCyan);
            }
        DrawDragTarget(e.Graphics,screen);
        foreach (var a in accessRows)
        {
            if (a.Site is null || a.First is null || a.Last is null) continue;
            using var ferry = MapPen(MapInk.Access, UiScale);
            _usedLayers.Add(MapInk.Access);
            var site = screen(AccessPhysical(a.Site));
            e.Graphics.DrawLine(ferry, site, screen(AccessPhysical(a.First)));
            e.Graphics.DrawLine(ferry, screen(AccessPhysical(a.Last)), site);
        }

        DrawMapSymbol(e.Graphics, MapInk.Start, screen(ToPhysical(Plan.StartPoint)), UiScale);
        _usedLayers.Add(MapInk.Start);
        if (LaunchSitePlanning.Enabled && Plan.Options.TakeoffX.HasValue && Plan.Options.TakeoffY.HasValue)
        {
            DrawMapSymbol(e.Graphics, MapInk.Home,
                screen(ToPhysical(Plan.Options.TakeoffX.Value, Plan.Options.TakeoffY.Value, null)), UiScale);
            _usedLayers.Add(MapInk.Home);
        }
        if (_drawCutLine && _cutLineStart != Point.Empty)
        {
            using var cutPen = MapPen(MapInk.Preview, UiScale);
            e.Graphics.DrawLine(cutPen, _cutLineStart, _cutLineCurrent);
        }

        DrawMapReferences(e.Graphics, ClientSize, Font, UiScale, pixelsPerMetre);
    }

    private double MetresPerWorldUnit => Plan?.Mode == "projected" ? 1d : Math.PI * 6378137d / 180d;

    private void DrawSortie(Graphics graphics, Func<(double X, double Y), PointF> screen,
        int sortieIndex, IReadOnlyList<SortieAccessAssessment> accessRows)
    {
        var plan = Plan!;
        var sortie = plan.Sorties[sortieIndex];
        if (sortie.Points.Count < 2) return;

        bool selected = sortieIndex == SelectedSortieIndex;
        bool overLimit = selected && (SortieRows.Count == plan.Sorties.Count
            ? SortieRows[sortieIndex].IsOverLimit
            : (sortieIndex < accessRows.Count ? accessRows[sortieIndex].TotalM : null).GetValueOrDefault(
                RouteCoordinateMath.RouteLength(sortie.Points, plan.Mode, plan.CentralMeridian)) > plan.Options.MaxSortieKm * 1000);
        MapInk execution = selected ? (overLimit ? MapInk.Warning : MapInk.Group) : MapInk.RouteContext;
        using var executionPen = MapPen(execution, UiScale);
        using var connectorPen = selected ? MapPen(MapInk.Connector, UiScale) : null;
        using var halo = selected ? new Pen(SystemInformation.HighContrast ? SystemColors.Window : Color.White,
            Math.Max(executionPen.Width, connectorPen!.Width) + 2.5f * UiScale) : null;
        bool paired = sortie.SourceLines.Count > 0 && sortie.Points.Count == sortie.SourceLines.Count * 2;
        List<(PointF Position, float Dx, float Dy, Color Ink)>? arrows = selected ? [] : null;
        var start = screen(ToPhysical(sortie.Points[0]));
        for (int i = 1; i < sortie.Points.Count; i++)
        {
            var end = screen(ToPhysical(sortie.Points[i]));
            bool connection = paired && i % 2 == 0;
            if (!connection || selected)
            {
                if (halo is not null) graphics.DrawLine(halo, start, end);
                graphics.DrawLine(connection ? connectorPen! : executionPen, start, end);
                _usedLayers.Add(connection ? MapInk.Connector : execution);
            }
            if (!connection)
                _routeHits.Add((sortieIndex, start, end));

            float dx = end.X - start.X, dy = end.Y - start.Y;
            float length = MathF.Sqrt(dx * dx + dy * dy);
            if (arrows is not null && length >= 42 * UiScale)
                PlaceRouteArrows(start, dx / length, dy / length, length,
                    (connection ? connectorPen! : executionPen).Color, arrows);
            start = end;
        }

        if (arrows is { Count: > 0 })
        {
            foreach (var (position, dx, dy, ink) in arrows)
                Chevron(graphics, position, dx, dy, ink, UiScale);
            _usedLayers.Add(MapInk.Direction);
        }
    }

    private void PlaceRouteArrows(PointF start, float dx, float dy, float length, Color ink,
        List<(PointF Position, float Dx, float Dy, Color Ink)> arrows)
    {
        float clearance = 16 * UiScale;
        ReadOnlySpan<float> offsets = [0, 20 * UiScale, -20 * UiScale];
        int count = Math.Clamp((int)Math.Round(length / (180 * UiScale)), 1, 3);
        for (int arrow = 0; arrow < count; arrow++)
        {
            float nominal = length * (arrow + .5f) / count;
            foreach (float offset in offsets)
            {
                float along = nominal + offset;
                if (along < clearance || along > length - clearance) continue;
                var position = new PointF(start.X + along * dx, start.Y + along * dy);
                if (!ClientRectangle.Contains(Point.Round(position)) || arrows.Exists(existing =>
                    Math.Abs(existing.Position.X - position.X) < clearance &&
                    Math.Abs(existing.Position.Y - position.Y) < clearance))
                    continue;

                arrows.Add((position, dx, dy, ink));
                break;
            }
        }
    }

    private void DrawEmptyState(Graphics graphics)
    {
        TextRenderer.DrawText(
            graphics,
            "生成航线后在此显示架次、起始点和首段飞行方向。",
            Font,
            new Rectangle(16, 16, Math.Max(0, Width - 32), 48),
            UiTheme.TextSecondary,
            TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (SiteDraft is not null || _drawCutLine || _consumeCutClick)
        {
            _consumeCutClick = false;
            return;
        }
        if (e.Button != MouseButtons.Left || Plan is null || Plan.Inference.Endpoints.Count == 0)
            return;

        if (!TryCreateTransform(out Func<(double X, double Y), PointF> screen, out _))
            return;

        RouteEndpoint? best = null;
        double bestPixels = double.PositiveInfinity;
        foreach (RouteEndpoint endpoint in Plan.Inference.Endpoints)
        {
            PointF s = screen(ToPhysical(endpoint));
            double dx = s.X - e.X;
            double dy = s.Y - e.Y;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d < bestPixels)
            {
                bestPixels = d;
                best = endpoint;
            }
        }

        if (best is not null && bestPixels <= 7 * UiScale)
            EndpointClicked?.Invoke(best);
        else
        {
            int? sortie = HitSortie(e.Location);
            if (sortie.HasValue)
            {
                SortieClicked?.Invoke(sortie.Value);
                return;
            }

            var world = WorldFromScreen(e.Location);
            if (LaunchSitePlanning.Enabled && world.HasValue) MapPointClicked?.Invoke(world.Value.X, world.Value.Y);
        }
    }

    private int? HitSortie(Point pointer)
    {
        double bestDistance = Math.Pow(7 * UiScale, 2);
        int? best = null;
        foreach (var (sortie, a, b) in _routeHits)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lengthSquared = dx * dx + dy * dy;
            if (lengthSquared <= 0) continue;
            double fraction = Math.Clamp(((pointer.X - a.X) * dx + (pointer.Y - a.Y) * dy) / lengthSquared, 0, 1);
            double offsetX = pointer.X - a.X - fraction * dx, offsetY = pointer.Y - a.Y - fraction * dy;
            double distance = offsetX * offsetX + offsetY * offsetY;
            if (distance > bestDistance) continue;
            bestDistance = distance;
            best = sortie;
        }
        return best;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode != Keys.Escape || !_drawCutLine) return;
        _drawCutLine = false;
        _cutLineStart = Point.Empty;
        Cursor = Cursors.Default;
        e.Handled = e.SuppressKeyPress = true;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _consumeCutClick = false;
        base.OnMouseDown(e);
        if (SiteDraft is not null && e.Button == MouseButtons.Left) { BeginSiteGesture(e.Location); return; }
        if (_drawCutLine && e.Button == MouseButtons.Left)
        {
            _cutLineStart = e.Location;
            _cutLineCurrent = e.Location;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_siteDown.HasValue && e.Button == MouseButtons.Left) { _sitePointer = e.Location; Invalidate(); return; }
        if (_drawCutLine && _cutLineStart != Point.Empty)
        {
            _cutLineCurrent = e.Location;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (SiteDraft is not null && e.Button == MouseButtons.Left) { EndSiteGesture(e.Location); return; }
        if (!_drawCutLine || e.Button != MouseButtons.Left || _cutLineStart == Point.Empty)
            return;
        _consumeCutClick = true;
        _cutLineCurrent = e.Location;
        PointF start = _cutLineStart;
        PointF end = _cutLineCurrent;
        _drawCutLine = false;
        _cutLineStart = Point.Empty;
        Cursor = Cursors.Default;
        Invalidate();
        CutLineDrawn?.Invoke(start, end);
    }

    private bool TryCreateTransform(
        out Func<(double X, double Y), PointF> screen,
        out double scale)
    {
        screen = static _ => PointF.Empty;
        scale = 0d;
        if (Plan is null || Plan.Inference.Endpoints.Count == 0)
            return false;

        var all = AllPhysicalPoints();
        double minX = all.Min(p => p.X);
        double maxX = all.Max(p => p.X);
        double minY = all.Min(p => p.Y);
        double maxY = all.Max(p => p.Y);
        double spanX = Math.Max(maxX - minX, 1e-9);
        double spanY = Math.Max(maxY - minY, 1e-9);
        double plotWidth = Math.Max(1d, Width - PlotLeft - PlotRight);
        double plotHeight = Math.Max(1d, Height - PlotTop - PlotBottom);
        double sx = plotWidth / spanX;
        double sy = plotHeight / spanY;
        scale = Math.Max(1e-12, Math.Min(sx, sy));
        double resolvedScale = scale;
        double left = PlotLeft + Math.Max(0, plotWidth - (maxX - minX) * scale) / 2;
        double bottom = Height - PlotBottom - Math.Max(0, plotHeight - (maxY - minY) * scale) / 2;

        screen = point => _navigation.Apply(new PointF(
            (float)(left + (point.X - minX) * resolvedScale),
            (float)(bottom - (point.Y - minY) * resolvedScale)));
        return true;
    }

    private (double X, double Y) ToPhysical(RouteEndpoint p)
        => ToPhysical(p.X, p.Y, null);

    private (double X, double Y) AccessPhysical(AccessPoint p)
    {
        if (Plan!.Mode == "projected")
        {
            var xy = MagOps.Core.Coordinates.CoordinateService.GaussKrugerForward(p.Longitude, p.Latitude, Plan.CentralMeridian, "WGS84");
            return (xy.Easting, xy.Northing);
        }
        return ToPhysical(p.Longitude, p.Latitude, false);
    }
    private List<(double X, double Y)> AllPhysicalPoints()
    {
        var all = Plan!.Inference.Endpoints.Select(ToPhysical).ToList();
        all.AddRange(_expandedOutline);
        all.AddRange(_physicalBoundary.SelectMany(polygon => polygon).SelectMany(ring => ring));
        if (LaunchSitePlanning.Enabled && Plan.Options.TakeoffX.HasValue && Plan.Options.TakeoffY.HasValue) all.Add(ToPhysical(Plan.Options.TakeoffX.Value, Plan.Options.TakeoffY.Value, null));
        if (Plan.AccessPlanning is { } a)
        {
            if (LaunchSitePlanning.Enabled) all.AddRange(a.Sites.Select(s => AccessPhysical(new(s.Longitude, s.Latitude))));
            all.AddRange(a.Roads.SelectMany(r => r.Segments).SelectMany(s => s).Select(AccessPhysical));
        }
        return all;
    }

    private (double X, double Y) ToPhysical(double x, double y, bool? projectedOverride)
    {
        var plan = Plan ?? throw new InvalidOperationException("路线预览尚未加载路线方案。");
        bool projected = projectedOverride ?? plan.Mode == "projected";
        if (projected)
        {
            var en = RouteCoordinateMath.ResolveProjectedEN(x, y);
            return (en.E, en.N);
        }

        if (!ReferenceEquals(_physicalPlan, plan))
        {
            _physicalPlan = plan;
            _longitudeScale = plan.Inference.Endpoints.Count == 0 ? 1
                : Math.Cos(plan.Inference.Endpoints.Average(point => point.Y) * Math.PI / 180d);
        }
        return (x * _longitudeScale, y);
    }

    private (double X, double Y)? WorldFromScreen(Point point)
    {
        if (!TryCreateTransform(out var screen, out double scale) || Plan is null) return null;
        var reference = ToPhysical(Plan.Inference.Endpoints[0]);
        var origin = screen(reference);
        var pixelsPerUnit = scale * _navigation.Zoom;
        double x = reference.X + (point.X - origin.X) / pixelsPerUnit;
        double y = reference.Y - (point.Y - origin.Y) / pixelsPerUnit;
        if (Plan.Mode.Equals("projected", StringComparison.OrdinalIgnoreCase)) return (x, y);
        return (x / _longitudeScale, y);
    }
}
