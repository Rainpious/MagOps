using static MagOps.Desktop.PreviewMapStyle;
using System.ComponentModel;
using System.Drawing.Drawing2D;
using MagOps.Core.Coordinates;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed class CoordinatePreviewPanel : Panel
{
    private IReadOnlyList<CoordinateConversionResult> _points =
        Array.Empty<CoordinateConversionResult>();
    private int _selectedIndex = -1;
    private int _measurementA = -1;
    private int _measurementB = -1;
    private readonly PreviewNavigation _navigation;

    public event Action<int>? PointSelected;
    internal event Action? SelectionChanged;

    internal CoordinateConversionResult? SelectedPoint =>
        _selectedIndex >= 0 && _selectedIndex < _points.Count ? _points[_selectedIndex] : null;

    public CoordinatePreviewPanel()
    {
        _navigation = new PreviewNavigation(this);
        Dock = DockStyle.Fill;
        BackColor = Background;
        DoubleBuffered = true;
        TabStop = true;
        SetStyle(
            ControlStyles.Selectable |
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int next = value >= 0 && value < _points.Count
                ? value
                : -1;
            if (_selectedIndex == next)
                return;

            _selectedIndex = next;
            Invalidate();
            SelectionChanged?.Invoke();
        }
    }

    private bool _isRange = true;
    private bool _connectPoints = true;
    private double _pixelsPerMetre;
    private PointF _gridOrigin;
    private TerrainContours? _contours;
    private Func<double, double, PointF>? _project;

    internal void SetContours(TerrainContours? contours)
    {
        _contours = contours;
        Invalidate();
    }

    internal IEnumerable<PreviewLegendItem> Legend()
    {
        if (_points.Count == 0) yield break;
        if (_contours is { } layer)
            yield return CurrentStyle.Legend(layer.Interval);
        if (_connectPoints && _points.Count > 1)
            yield return PreviewMapFrame.MapLayer(_isRange && _points.Count >= 3 ? MapInk.Boundary : MapInk.Other,
                _isRange && _points.Count >= 3 ? "工区边界" : "导入轨迹");
        yield return PreviewMapFrame.MapLayer(MapInk.Point);
        if (_selectedIndex >= 0) yield return PreviewMapFrame.MapLayer(MapInk.SelectedPoint);
        if (_measurementA >= 0 || _measurementB >= 0) yield return PreviewMapFrame.MapLayer(MapInk.Measurement);
    }

    public void SetPoints(IReadOnlyList<CoordinateConversionResult>? points, bool isRange = true, bool connectPoints = true)
    {
        _isRange = isRange;
        _connectPoints = connectPoints;
        _points = points ?? Array.Empty<CoordinateConversionResult>();
        SelectedIndex = -1;
        _measurementA = _measurementB = -1;
        _navigation.SetDataKey(_points.Count == 0 ? null : _points.Select(p => new { p.Longitude, p.Latitude, p.CentralMeridian, p.Datum }).ToArray());
        Invalidate();
    }

    internal void SetMeasurementEndpoints(int a, int b)
    {
        _measurementA = a >= 0 && a < _points.Count ? a : -1;
        _measurementB = b >= 0 && b < _points.Count ? b : -1;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left || _points.Count == 0)
            return;

        PointF[] screenPoints = BuildScreenPoints();
        if (screenPoints.Length == 0)
            return;

        int nearest = -1;
        double nearestSquared = double.PositiveInfinity;
        for (int i = 0; i < screenPoints.Length; i++)
        {
            double dx = screenPoints[i].X - e.X;
            double dy = screenPoints[i].Y - e.Y;
            double distanceSquared = dx * dx + dy * dy;
            if (distanceSquared < nearestSquared)
            {
                nearestSquared = distanceSquared;
                nearest = i;
            }
        }

        double hitRadius = 12 * DeviceDpi / 96d;
        if (nearest < 0 || nearestSquared > hitRadius * hitRadius)
        {
            SelectedIndex = -1;
            return;
        }

        Focus();
        SelectedIndex = nearest;
        PointSelected?.Invoke(nearest);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Escape && _selectedIndex >= 0)
        {
            SelectedIndex = -1;
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var focusCue = _navigation.BeginPaint(e.Graphics);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        if (_points.Count == 0)
        {
            DrawCenteredMessage(
                e.Graphics,
                "完成坐标转换后可在此预览区域轮廓和点序。");
            return;
        }

        PointF[] screenPoints = BuildScreenPoints();
        if (screenPoints.Length == 0)
        {
            DrawCenteredMessage(
                e.Graphics,
                "当前坐标无法生成预览。");
            return;
        }

        float unit = DeviceDpi / 96f;
        if (_isRange && screenPoints.Length >= 3)
        {
            using var rangeBrush = new SolidBrush(AreaFill);
            e.Graphics.FillPolygon(rangeBrush, screenPoints);
        }
        DrawGrid(e.Graphics, ClientRectangle, _pixelsPerMetre, unit, _gridOrigin);
        if (_contours != null && _project != null)
            CurrentStyle.Draw(e.Graphics, ClientSize, unit, _contours, _project, screenPoints, !_navigation.IsInteracting);

        using var routePen = MapPen(_isRange ? MapInk.Boundary : MapInk.Other, unit);
        if (_isRange && screenPoints.Length >= 3)
            e.Graphics.DrawPolygon(routePen, screenPoints);
        else if (_connectPoints && screenPoints.Length >= 2)
            e.Graphics.DrawLines(routePen, screenPoints);

        for (int i = 0; i < screenPoints.Length; i++)
        {
            PointF point = screenPoints[i];
            bool selected = i == _selectedIndex;
            DrawMapSymbol(e.Graphics, selected ? MapInk.SelectedPoint : MapInk.Point,
                point, selected || !_isRange ? unit : unit * .72f);
        }

        if (_measurementA >= 0 && _measurementB >= 0)
        {
            using var measurementPen = MapPen(MapInk.Measurement, unit);
            e.Graphics.DrawLine(measurementPen, screenPoints[_measurementA], screenPoints[_measurementB]);
        }
        foreach (var (index, label) in new[] { (_measurementA, "A"), (_measurementB, "B") })
        {
            if (index < 0) continue;
            var point = screenPoints[index];
            using var ring = new Pen(SystemColors.Highlight, 2f);
            e.Graphics.DrawEllipse(ring, point.X - 9, point.Y - 9, 18, 18);
            TextRenderer.DrawText(e.Graphics, label, Font, new Point((int)point.X - 18,
                (int)point.Y - (label == "A" ? 28 : -12)), SystemColors.Highlight,
                SystemColors.Window, TextFormatFlags.NoPadding);
        }

        if (_pixelsPerMetre > 0)
            DrawMapReferences(e.Graphics, ClientSize, Font, unit, _pixelsPerMetre);
        DrawExtentSummary(e.Graphics, unit);
    }

    private PointF[] BuildScreenPoints()
    {
        if (_points.Count == 0)
            return Array.Empty<PointF>();

        int horizontalMargin = Math.Min(LogicalToDeviceUnits(38), ClientSize.Width / 7);
        int verticalMargin = Math.Min(LogicalToDeviceUnits(28), ClientSize.Height / 7);
        int bottomMargin = Math.Max(verticalMargin, Math.Min(LogicalToDeviceUnits(32), ClientSize.Height / 3));
        Rectangle plot = Rectangle.FromLTRB(horizontalMargin, verticalMargin,
            ClientSize.Width - horizontalMargin, ClientSize.Height - bottomMargin);
        if (plot.Width < 30 || plot.Height < 30)
            return Array.Empty<PointF>();

        double meanLatitude = _points.Average(x => x.Latitude);
        double lonScale = Math.Max(
            0.15,
            Math.Cos(meanLatitude * Math.PI / 180d));

        double[] xs = _points
            .Select(x => x.Longitude * lonScale)
            .ToArray();
        double[] ys = _points
            .Select(x => x.Latitude)
            .ToArray();

        double minX = xs.Min();
        double maxX = xs.Max();
        double minY = ys.Min();
        double maxY = ys.Max();

        double spanX = Math.Max(maxX - minX, 1e-12);
        double spanY = Math.Max(maxY - minY, 1e-12);

        double scale = (_contours == null ? 1 : .86) * Math.Min(
            plot.Width / spanX,
            plot.Height / spanY);

        double usedWidth = spanX * scale;
        double usedHeight = spanY * scale;
        double originX = plot.Left + (plot.Width - usedWidth) / 2d;
        double originY = plot.Top + (plot.Height - usedHeight) / 2d;

        _pixelsPerMetre = _points.Count >= 2 && (maxX > minX || maxY > minY)
            ? scale * _navigation.Zoom / (Math.PI * 6378137d / 180d) : 0;
        double stepDegrees = _pixelsPerMetre > 0
            ? GridStep(_pixelsPerMetre, DeviceDpi / 96f) / (Math.PI * 6378137d / 180d) : 1;
        _gridOrigin = _navigation.Apply(new PointF(
            (float)(originX - (minX % stepDegrees) * scale),
            (float)(originY + usedHeight + (minY % stepDegrees) * scale)));

        _project = (lon, lat) => _navigation.Apply(new PointF(
            (float)(originX + (lon * lonScale - minX) * scale),
            (float)(originY + usedHeight - (lat - minY) * scale)));
        return _points.Select(p => _project(p.Longitude, p.Latitude)).ToArray();
    }

    private ContourView _contourView = ContourView.Area;
    internal void SetTerrainEmphasis(bool enabled)
    {
        _contourView = enabled ? ContourView.Terrain : ContourView.Area;
        Invalidate();
    }

    private ContourStyle CurrentStyle => ContourStyle.For(_contourView,
        Math.Min(ClientSize.Width, ClientSize.Height) * 96d / DeviceDpi, _navigation.Zoom);


    private void DrawExtentSummary(Graphics graphics, float unit)
    {
        if (ClientSize.Width < 370 * unit) return;
        string summary = _isRange ? $"{_points.Count} 个边界点" : $"{_points.Count} 个点";
        if (_isRange && _points.Count >= 3)
        {
            double area = CoordinateGeometryMath.PolygonAreaSquareMeters(_points);
            summary += area >= 1_000_000
                ? $"  ·  {area / 1_000_000:0.###} km²"
                : $"  ·  {area:0.##} m²";
        }
        int margin = (int)Math.Round(8 * unit);
        int lineHeight = (int)Math.Round(18 * unit);
        var areaBounds = new Rectangle(ClientSize.Width / 2, Math.Max(0, ClientSize.Height - lineHeight - margin),
            Math.Max(0, ClientSize.Width / 2 - margin), lineHeight);
        TextRenderer.DrawText(graphics, summary, UiTheme.CaptionFont, areaBounds,
            SystemInformation.HighContrast ? SystemColors.WindowText : UiTheme.TextSecondary,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void DrawCenteredMessage(
        Graphics graphics,
        string text)
    {
        TextRenderer.DrawText(
            graphics,
            text,
            Font,
            ClientRectangle,
            SystemColors.GrayText,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.WordBreak |
            TextFormatFlags.NoPrefix);
    }
}
