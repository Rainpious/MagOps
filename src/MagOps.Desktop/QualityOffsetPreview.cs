using System.Drawing.Drawing2D;

namespace MagOps.Desktop;

/// <summary>Read-only map: input samples are points so separate acquisitions are never joined.</summary>
internal sealed class QualityOffsetPreview : Control
{
    internal sealed record Point(double Longitude, double Latitude, string Reason);
    private Point[] _points = [], _design = [];
    internal int VisiblePointCount { get; private set; }
    internal int DrawnPointCount { get; private set; }
    private double _originX, _originY, _cos = 1, _scale = 1;
    private double _widthM, _heightM;
    private readonly PreviewNavigation _navigation;
    public QualityOffsetPreview()
    {
        DoubleBuffered = true;
        BackColor = PreviewMapStyle.Background;
        SetStyle(ControlStyles.Selectable, true);
        AccessibleName = "母测线与设计线空间预览";
        _navigation = new PreviewNavigation(this, allowPrimaryDrag: true);
    }

    public void SetData(Point[] points, Point[] design)
    {
        _points = points;
        _design = design;
        VisiblePointCount = DrawnPointCount = 0;
        var all = points.Concat(design).ToArray();
        if (all.Length > 0)
        {
            double minLon = all.Min(p => p.Longitude), maxLon = all.Max(p => p.Longitude);
            double minLat = all.Min(p => p.Latitude), maxLat = all.Max(p => p.Latitude);
            _originX = (minLon + maxLon) / 2;
            _originY = (minLat + maxLat) / 2;
            _cos = Math.Max(.001, Math.Cos(_originY * Math.PI / 180));
            _widthM = (maxLon - minLon) * _cos * 111195;
            _heightM = (maxLat - minLat) * 111195;
        }
        else _widthM = _heightM = 0;
        _navigation.SetDataKey(all.Length == 0 ? null : new { points.Length, First = all[0], Last = all[^1], _widthM, _heightM });
        Invalidate();
    }

    public void Fit() => _navigation.Reset();

    internal IEnumerable<PreviewLegendItem> Legend()
    {
        if (_points.Any(p => p.Reason is "" or "VALID")) yield return PreviewMapFrame.DotKey("实测点", Color.SteelBlue);
        if (_design.Length > 1) yield return PreviewMapFrame.LineKey("参考线", Color.SeaGreen, 2);
        if (_points.Any(p => p.Reason == "END_OUTSIDE")) yield return PreviewMapFrame.DotKey("端外点", Color.DarkOrange);
        if (_points.Any(p => p.Reason is not ("" or "VALID" or "END_OUTSIDE")))
            yield return PreviewMapFrame.DotKey("未计算", Color.IndianRed);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using var focus = _navigation.BeginPaint(g);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_points.Length + _design.Length == 0) { g.DrawString("选择母线或候选查看空间对应", Font, Brushes.DimGray, 12, 12); return; }
        float unit = DeviceDpi / 96f;
        _scale = Math.Min(Math.Max(20, ClientSize.Width - 50 * unit) / Math.Max(1, _widthM),
            Math.Max(20, ClientSize.Height - 50 * unit) / Math.Max(1, _heightM));
        PointF Screen(Point p) => _navigation.Apply(new PointF(
            (float)(ClientSize.Width / 2d + (p.Longitude - _originX) * _cos * 111195 * _scale),
            (float)(ClientSize.Height / 2d - (p.Latitude - _originY) * 111195 * _scale)));
        double pixelsPerMetre = _scale * _navigation.Zoom;
        PreviewMapStyle.DrawGrid(g, ClientRectangle, pixelsPerMetre, unit, Screen(new Point(0, 0, "")));
        using var pen = new Pen(Color.SeaGreen, 2);
        if (_design.Length > 1) g.DrawLines(pen, _design.Select(Screen).ToArray());
        var visible = new List<(PointF Screen, string Reason)>();
        foreach (var point in _points)
        {
            var p = Screen(point);
            if (p.X < -5 || p.Y < -5 || p.X > Width + 5 || p.Y > Height + 5) continue;
            visible.Add((p, point.Reason));
        }
        VisiblePointCount = visible.Count;
        DrawnPointCount = Math.Min(15000, visible.Count);
        for (int i = 0; i < DrawnPointCount; i++)
        {
            int index = DrawnPointCount <= 1 ? 0 : (int)((long)i * (visible.Count - 1) / (DrawnPointCount - 1));
            var (p, reason) = visible[index];
            var brush = reason == "END_OUTSIDE" ? Brushes.DarkOrange : reason is "" or "VALID" ? Brushes.SteelBlue : Brushes.IndianRed;
            g.FillEllipse(brush, p.X - 2, p.Y - 2, 4, 4);
        }
        string note = $"有效坐标{_points.Length}点 / 当前范围{VisiblePointCount}点 / 显示{DrawnPointCount}点（均匀抽样，缩放更新）";
        var size = g.MeasureString(note, Font);
        g.FillRectangle(Brushes.White, 39 * unit, 5, Math.Max(0, Math.Min(Width - 39 * unit, size.Width + 4)), size.Height + 4);
        g.DrawString(note, Font, Brushes.DimGray, 41 * unit, 7);
        PreviewMapStyle.DrawMapReferences(g, ClientSize, Font, unit, pixelsPerMetre);
    }
}
