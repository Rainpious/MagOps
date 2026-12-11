using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed class TerrainTileExtentPanel : Panel
{
    private readonly PreviewNavigation _navigation;
    private IReadOnlyList<TerrainAsset> _items = [];
    private HashSet<int> _selection = [];
    private readonly List<(int Index, RectangleF Bounds)> _footprints = [];
    internal event Action<int>? TilePicked;

    internal TerrainTileExtentPanel()
    {
        BackColor = PreviewMapStyle.Background;
        DoubleBuffered = true;
        SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        AccessibleName = "候选地形瓦片覆盖";
        _navigation = new PreviewNavigation(this);
    }

    internal void SetTiles(IReadOnlyList<TerrainAsset> items)
    {
        _items = items.ToArray();
        _navigation.SetDataKey(_items.Select(x => x.Sha256).Order(StringComparer.Ordinal).ToArray());
        Invalidate();
    }

    internal void SelectTiles(IEnumerable<int> indices)
    {
        _selection = indices.ToHashSet();
        Invalidate();
    }

    internal IEnumerable<PreviewLegendItem> Legend()
    {
        if (_items.Count == 0) yield break;
        yield return PreviewMapFrame.MapLayer(MapInk.Boundary, "候选瓦片范围");
        if (_selection.Count > 0) yield return PreviewMapFrame.MapLayer(MapInk.Group, "所选瓦片范围");
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var focus = _navigation.BeginPaint(e.Graphics);
        _footprints.Clear();
        if (_items.Count == 0)
        {
            TextRenderer.DrawText(e.Graphics, "暂无候选瓦片", Font, ClientRectangle, UiTheme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        double west = _items.Min(x => x.Info.MinLongitude), east = _items.Max(x => x.Info.MaxLongitude);
        double south = _items.Min(x => x.Info.MinLatitude), north = _items.Max(x => x.Info.MaxLatitude);
        double lon = (west + east) / 2, lat = (south + north) / 2;
        double xMetres = 111319.49 * Math.Max(.001, Math.Cos(lat * Math.PI / 180));
        const double yMetres = 111319.49;
        float dpi = DeviceDpi / 96f;
        double sx = Math.Max(1, Width - 48 * dpi) / Math.Max(1, (east - west) * xMetres);
        double sy = Math.Max(1, Height - 48 * dpi) / Math.Max(1, (north - south) * yMetres);
        double scale = Math.Min(sx, sy);
        PointF ToScreen(double x, double y) => _navigation.Apply(new(
            (float)(Width / 2d + (x - lon) * xMetres * scale),
            (float)(Height / 2d - (y - lat) * yMetres * scale)));

        using var area = new SolidBrush(PreviewMapStyle.AreaFill);
        using var selected = PreviewMapStyle.MapPen(MapInk.Group, dpi);
        using var boundary = PreviewMapStyle.MapPen(MapInk.Boundary, dpi);
        double pixelsPerMetre = scale * _navigation.Zoom;
        for (int index = 0; index < _items.Count; index++)
        {
            var extent = _items[index].Info;
            var a = ToScreen(extent.MinLongitude, extent.MaxLatitude);
            var b = ToScreen(extent.MaxLongitude, extent.MinLatitude);
            var bounds = RectangleF.FromLTRB(a.X, a.Y, b.X, b.Y);
            e.Graphics.FillRectangle(area, bounds);
            _footprints.Add((index, bounds));
        }
        PreviewMapStyle.DrawGrid(e.Graphics, ClientRectangle, pixelsPerMetre, dpi, ToScreen(0, 0));
        foreach (var (index, bounds) in _footprints.OrderBy(item => _selection.Contains(item.Index)))
        {
            var pen = _selection.Contains(index) ? selected : boundary;
            e.Graphics.DrawRectangle(pen, bounds.X, bounds.Y, bounds.Width, bounds.Height);
            TextRenderer.DrawText(e.Graphics, (index + 1).ToString(), Font,
                new Point((int)bounds.Left + 5, (int)bounds.Top + 5), pen.Color, BackColor);
        }
        PreviewMapStyle.DrawMapReferences(e.Graphics, ClientSize, Font, dpi, pixelsPerMetre);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        // Overlapping tiles share geometry. Preserve the precedence shown in the list.
        foreach (var (index, bounds) in _footprints)
        {
            if (!bounds.Contains(e.Location)) continue;
            TilePicked?.Invoke(index);
            return;
        }
    }
}
