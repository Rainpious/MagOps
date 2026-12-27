using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

// Preview pixels never participate in a calculation. Readouts use the underlying grid or measured point.
internal sealed class ProcessingFrame : IDisposable
{
    internal sealed record Tile(string Caption, Bitmap Image, double Left, double Top, double Width, double Height,
        OasisMapGrid? Grid = null, CleaningPoint[]? Points = null, int[]? PointIndex = null)
    {
        public string Read(double u, double v, string unit)
        {
            if (u < 0 || u >= 1 || v < 0 || v >= 1) return "";
            int x = (int)(u * Image.Width), y = (int)(v * Image.Height);
            if (Grid is { } grid)
            {
                int row = grid.Height - 1 - y;
                float z = grid.Values[row * grid.Width + x];
                return $"X {grid.X + x * grid.Cell:0.##}   Y {grid.Y + row * grid.Cell:0.##}   " +
                    (float.IsFinite(z) ? $"{z:G6} {unit}" : "空白");
            }
            if (PointIndex is not null && Points is not null && PointIndex[y * Image.Width + x] > 0)
            {
                int index = PointIndex[y * Image.Width + x];
                var p = Points[index - 1];
                return $"第 {index} 行   {p.LineName}   {p.Field:G6} {unit}   X {p.X:0.##}   Y {p.Y:0.##}";
            }
            return $"X {Left + u * Width:0.##}   Y {Top - v * Height:0.##}";
        }
    }

    private static readonly Color[] Ramp = [
        Color.FromArgb(34, 61, 126), Color.FromArgb(27, 126, 169), Color.FromArgb(37, 174, 176),
        Color.FromArgb(153, 214, 183), Color.FromArgb(252, 239, 165), Color.FromArgb(255, 170, 99),
        Color.FromArgb(220, 84, 62), Color.FromArgb(153, 36, 62)
    ];
    internal static readonly int[] Colours = Enumerable.Range(0, 1024).Select(i =>
    {
        double f = i * (Ramp.Length - 1) / 1023d;
        int n = Math.Min((int)f, Ramp.Length - 2);
        int Mix(byte a, byte b) => (int)Math.Round(a + (b - a) * (f - n));
        return Color.FromArgb(Mix(Ramp[n].R, Ramp[n + 1].R), Mix(Ramp[n].G, Ramp[n + 1].G),
            Mix(Ramp[n].B, Ramp[n + 1].B)).ToArgb();
    }).ToArray();

    public List<Tile> Tiles { get; } = [];
    public string Unit { get; }
    public double Low { get; }
    public double High { get; }
    public string Note { get; }
    internal double? ContourInterval { get; private init; }

    private ProcessingFrame(double low, double high, string unit, string note)
    {
        if (!double.IsFinite(low) || !double.IsFinite(high) || high < low) throw new InvalidDataException("预览没有有效测值。");
        Low = low;
        High = high;
        Unit = unit;
        Note = note;
    }

    private int Colour(double value) => Colours[Low == High ? 512 : (int)Math.Clamp(
        Math.Round(1023 * (value - Low) / (High - Low)), 0, 1023)];

    private static Bitmap Pixels(int width, int height, Action<int, int[]> fill, CancellationToken token)
    {
        var image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        try
        {
            var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, image.PixelFormat);
            try
            {
                int[] line = new int[width];
                for (int y = 0; y < height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    fill(y, line);
                    Marshal.Copy(line, 0, IntPtr.Add(data.Scan0, y * data.Stride), width);
                }
            }
            finally { image.UnlockBits(data); }
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    internal static ProcessingFrame FromPoints(CleaningPoint[] points, string caption, string unit, CancellationToken token) =>
        FromPointSets([points], [caption], unit, "", token);

    private static bool Valid(CleaningPoint p) => !p.Masked && double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Field);

    internal static ProcessingFrame FromPointSets(CleaningPoint[][] sets, string[] captions, string unit, string shared, CancellationToken token)
    {
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        double low = double.MaxValue, high = double.MinValue;
        int[] counts = new int[sets.Length];
        for (int j = 0; j < sets.Length; j++)
        for (int i = 0; i < sets[j].Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            var p = sets[j][i];
            if (!Valid(p)) continue;
            counts[j]++;
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
            low = Math.Min(low, p.Field); high = Math.Max(high, p.Field);
        }
        if (counts.Contains(0)) throw new InvalidDataException("存在没有有效测点的结果，无法对比。");
        string note = counts.Distinct().Count() == 1 ? $"{counts[0]:N0} 点" : string.Join(" / ", counts) + " 点";
        var frame = new ProcessingFrame(low, high, unit, $"{shared}散点 · {note} · 未插值");
        // Square ground pixels, with a small margin for the end stations.
        double pixel = Math.Max(1, Math.Max(maxX - minX, maxY - minY)) / (sets.Length > 1 ? 1400 : 2000);
        double left = minX - 16 * pixel, top = maxY + 16 * pixel;
        int width = 33 + (int)Math.Ceiling((maxX - minX) / pixel);
        int height = 33 + (int)Math.Ceiling((maxY - minY) / pixel);
        try
        {
            for (int j = 0; j < sets.Length; j++)
                frame.AddPointSet(sets[j], captions[j], counts[j], width, height, pixel, left, top, token);
            return frame;
        }
        catch { frame.Dispose(); throw; }
    }

    private void AddPointSet(CleaningPoint[] points, string caption, int count, int width, int height,
        double pixel, double left, double top, CancellationToken token)
    {
        int[] stations = new int[width * height];
        int radius = count switch { < 1000 => 6, < 20000 => 4, < 250000 => 3, _ => 2 };
        for (int i = 0; i < points.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var p = points[i];
            if (!Valid(p)) continue;
            int cx = (int)((p.X - left) / pixel), cy = (int)((top - p.Y) / pixel);
            for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                if (dx * dx + dy * dy > radius * radius) continue;
                int at = (cy + dy) * width + cx + dx;
                if (stations[at] > 0)
                {
                    // Keep the nearest measured point when station symbols overlap.
                    var previous = points[stations[at] - 1];
                    double distX = (previous.X - left) / pixel - (cx + dx + .5);
                    double distY = (top - previous.Y) / pixel - (cy + dy + .5);
                    if (distX * distX + distY * distY < dx * dx + dy * dy) continue;
                }
                stations[at] = i + 1;
            }
        }
        var image = Pixels(width, height, (y, row) =>
        {
            for (int x = 0; x < width; x++)
            {
                int index = stations[y * width + x];
                row[x] = index == 0 ? 0 : Colour(points[index - 1].Field);
            }
        }, token);
        Tiles.Add(new Tile(caption, image, left, top, width * pixel, height * pixel, Points: points, PointIndex: stations));
    }

    internal static ProcessingFrame FromGrids(OasisMapGrid[] grids, string[] captions, string unit, string note,
        CancellationToken token, bool difference = false, double? minimum = null, double? maximum = null, bool contours = false)
    {
        double low = minimum ?? double.MaxValue, high = maximum ?? double.MinValue;
        if (minimum is null || maximum is null)
        {
            foreach (var g in grids)
            {
                int i = 0;
                foreach (float value in g.Values)
                {
                    if ((i++ & 65535) == 0) token.ThrowIfCancellationRequested();
                    if (!float.IsFinite(value)) continue;
                    low = Math.Min(low, value); high = Math.Max(high, value);
                }
            }
        }
        if (difference && low <= high) { high = Math.Max(Math.Abs(low), Math.Abs(high)); low = -high; }
        double? interval = contours ? OasisMapGrid.ContourStep(low, high) : null;
        if (interval is double step) note = $"等值距 {step:G6} {unit}  ·  " + note;
        var frame = new ProcessingFrame(low, high, unit, note) { ContourInterval = interval };
        try
        {
            for (int i = 0; i < grids.Length; i++)
            {
                var grid = grids[i];
                var image = Pixels(grid.Width, grid.Height, (y, row) =>
                {
                    int offset = (grid.Height - y - 1) * grid.Width;
                    for (int x = 0; x < grid.Width; x++)
                    {
                        float value = grid.Values[offset + x];
                        row[x] = float.IsFinite(value) ? frame.Colour(value) : 0;
                    }
                }, token);
                frame.Tiles.Add(new Tile(captions[i], image, grid.X - grid.Cell / 2,
                    grid.Y + (grid.Height - .5) * grid.Cell, grid.Width * grid.Cell, grid.Height * grid.Cell, grid));
                if (interval is double spacing)
                    OasisContours.Draw(image, grid, OasisPlotExtent.Read(grid, null), spacing, token);
            }
            return frame;
        }
        catch { frame.Dispose(); throw; }
    }

    public void Dispose()
    {
        foreach (var tile in Tiles) tile.Image.Dispose();
        Tiles.Clear();
    }
}

internal sealed class ProcessingCanvas : Control
{
    private ProcessingFrame? _frame;
    private string _empty = "打开航磁测点表以开始预览";
    private double _zoom = 1, _x = .5, _y = .5;
    private Point? _drag;
    private Point? _startBox;
    private Rectangle _box;
    private RectangleF _dragRect;
    internal bool HasImage => _frame is not null;
    internal bool CanSelectSamples => _frame?.Tiles is [{ Points: not null }];
    internal bool BoxMode;
    internal event Action<CleaningPoint[], int[], Point>? SamplesSelected;
    internal event Action<string>? Readout;
    internal event Action<string>? Magnification;
    internal double UiScale = 1;
    private int U(double value) => (int)Math.Round(value * UiScale);
    internal ProcessingCanvas()
    {
        DoubleBuffered = ResizeRedraw = true;
        TabStop = true;
        BackColor = UiTheme.Surface;
        AccessibleName = "航磁预览，滚轮缩放，拖动平移，双击复位";
        MouseWheel += (_, e) => Zoom(e.Delta > 0 ? 1.25 : .8, e.Location);
        MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (Hit(e.Location) is not { } hit) return;
            if ((BoxMode || ModifierKeys.HasFlag(Keys.Shift)) && CanSelectSamples)
            {
                _startBox = e.Location;
                _box = new Rectangle(e.Location, Size.Empty);
                Capture = true;
                Cursor = Cursors.Cross;
                return;
            }
            _drag = e.Location;
            _dragRect = hit.Image;
            Capture = true;
            Cursor = Cursors.SizeAll;
        };
        MouseUp += (_, e) =>
        {
            Point? start = _startBox;
            Capture = false;
            if (start is { } p && Hit(p) is { Tile.Points: { } points } hit)
                SamplesSelected?.Invoke(points, SelectSamples(hit, p, e.Location, points), e.Location);
        };
        MouseCaptureChanged += (_, _) =>
        {
            if (!Capture)
            {
                _drag = _startBox = null;
                Cursor = BoxMode ? Cursors.Cross : Cursors.Default;
                Invalidate();
            }
        };
        MouseMove += (_, e) =>
        {
            if (_startBox is Point corner && Capture)
            {
                _box = Rectangle.FromLTRB(Math.Min(corner.X, e.X), Math.Min(corner.Y, e.Y),
                    Math.Max(corner.X, e.X), Math.Max(corner.Y, e.Y));
                Invalidate();
                return;
            }
            if (_drag is Point drag && Capture)
            {
                _x -= (e.X - drag.X) / _dragRect.Width;
                _y -= (e.Y - drag.Y) / _dragRect.Height;
                _drag = e.Location;
                Limit();
            }
            if (Hit(e.Location) is { } hit && _frame is { } frame)
                Readout?.Invoke(hit.Tile.Read((e.X - hit.Image.X) / hit.Image.Width, (e.Y - hit.Image.Y) / hit.Image.Height, frame.Unit));
            else Readout?.Invoke("");
        };
        MouseLeave += (_, _) => Readout?.Invoke("");
        DoubleClick += (_, _) => Zoom(0);
        KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Add or Keys.Oemplus) Zoom(1.25);
            else if (e.KeyCode is Keys.Subtract or Keys.OemMinus) Zoom(.8);
            else if (e.KeyCode is Keys.Home or Keys.D0) Zoom(0);
            else return;
            e.Handled = true;
        };
    }

    private int[] SelectSamples(View hit, Point start, Point end, CleaningPoint[] points)
    {
        bool single = Math.Abs(start.X - end.X) < U(4) && Math.Abs(start.Y - end.Y) < U(4);
        double bestDistance = U(10) * U(10);
        int nearest = -1;
        List<int> rows = [];
        var t = hit.Tile;
        for (int i = 0; i < points.Length; i++)
        {
            ref readonly var p = ref points[i];
            if (p.Masked || !double.IsFinite(p.Field) || !double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
            double x = hit.Image.Left + hit.Image.Width * (p.X - t.Left) / t.Width;
            double y = hit.Image.Top + hit.Image.Height * (t.Top - p.Y) / t.Height;
            if (x < hit.Body.Left || y < hit.Body.Top || x >= hit.Body.Right || y >= hit.Body.Bottom) continue;
            if (single)
            {
                double distance = (x - start.X) * (x - start.X) + (y - start.Y) * (y - start.Y);
                if (distance <= bestDistance) { nearest = i; bestDistance = distance; }
            }
            else if (x >= Math.Min(start.X, end.X) && x <= Math.Max(start.X, end.X) &&
                     y >= Math.Min(start.Y, end.Y) && y <= Math.Max(start.Y, end.Y)) rows.Add(i);
        }
        if (nearest >= 0) rows.Add(nearest);
        return rows.ToArray();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _frame?.Dispose();
        base.Dispose(disposing);
    }

    internal void Present(ProcessingFrame? frame, string empty = "")
    {
        _frame?.Dispose();
        _frame = frame;
        _empty = empty;
        BoxMode = false;
        Cursor = Cursors.Default;
        Readout?.Invoke("");
        Zoom(0);
    }

    internal void Zoom(double factor, Point? anchor = null)
    {
        if (factor == 0) { _x = _y = .5; _zoom = 1; }
        else
        {
            double next = Math.Clamp(_zoom * factor, .5, 48);
            if (anchor is { } p && Hit(p) is { } hit)
            {
                _x += ((p.X - hit.Image.X) / hit.Image.Width - _x) * (1 - _zoom / next);
                _y += ((p.Y - hit.Image.Y) / hit.Image.Height - _y) * (1 - _zoom / next);
            }
            _zoom = next;
        }
        Limit();
    }

    private void Limit()
    {
        _x = Math.Clamp(_x, 0, 1);
        _y = Math.Clamp(_y, 0, 1);
        Magnification?.Invoke($"{_zoom:P0}".Replace(" ", ""));
        Invalidate();
    }

    private sealed record View(ProcessingFrame.Tile Tile, Rectangle Label, Rectangle Body, RectangleF Image, double PixelsPerM);
    private View? Hit(Point point) => _frame is null ? null : Views(_frame).FirstOrDefault(v => v.Body.Contains(point));
    private IEnumerable<View> Views(ProcessingFrame frame)
    {
        int count = frame.Tiles.Count;
        int lines = frame.Tiles.Max(t => Math.Min(3, 1 + t.Caption.Count(c => c == '\n')));
        int gap = U(8), label = U(25) + (lines - 1) * U(19);
        int columns = count == 1 || count == 2 && Width < Height * .85 ? 1 : 2;
        if (count == 4)
        {
            // A wide preview of a tall survey can display four larger maps side by side.
            var tile = frame.Tiles[0];
            int stripWidth = (Width + gap) / 4 - gap;
            double strip = Math.Min(stripWidth / tile.Width, (Height - U(55) - label) / tile.Height);
            double square = Math.Min(((Width + gap) / 2 - gap) / tile.Width,
                ((Height - U(55) + gap) / 2 - gap - label) / tile.Height);
            if (stripWidth >= U(208) && strip > square * 1.15) columns = 4;
        }
        int rows = Math.Max(1, (count + columns - 1) / columns);
        int w = (Width + gap) / columns - gap, h = (Height - U(55) + gap) / rows - gap;
        if (w <= 0 || h <= label) yield break;
        for (int i = 0; i < count; i++)
        {
            var tile = frame.Tiles[i];
            int x = i % columns * (w + gap), y = i / columns * (h + gap);
            var body = new Rectangle(x, y + label, w, h - label);
            double factor = Math.Min(body.Width / tile.Width, body.Height / tile.Height) * _zoom;
            double iw = tile.Width * factor, ih = tile.Height * factor;
            var area = new RectangleF((float)(x + w * .5 - _x * iw), (float)(body.Top + body.Height * .5 - _y * ih),
                (float)iw, (float)ih);
            yield return new(tile, new Rectangle(x, y, w, label), body, area, factor);
        }
    }

    private void DrawLabel(Graphics g, string text, Rectangle bounds, Color colour,
        TextFormatFlags alignment = TextFormatFlags.Left) =>
        TextRenderer.DrawText(g, text, Font, bounds, colour, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | alignment);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        if (_frame is not { } frame)
        {
            var pad = Rectangle.Inflate(ClientRectangle, -U(16), -U(12));
            g.Clear(UiTheme.SurfaceMuted);
            TextRenderer.DrawText(g, _empty, Font, pad, UiTheme.TextSecondary,
                TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            return;
        }
        using var background = new SolidBrush(PreviewMapStyle.Background);
        var reference = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(52, 79, 72);
        using var ink = new SolidBrush(reference);
        using var axis = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(239, 250, 252, 249));
        using var rule = new Pen(reference, Math.Max(1, U(1.5)));
        foreach (var v in Views(frame))
        {
            var caption = v.Tile.Caption.Split('\n', 3);
            for (int i = 0; i < caption.Length; i++)
            {
                var row = v.Label;
                row.Y += i * U(19);
                row.Height = U(24);
                DrawLabel(g, caption[i].Replace('\n', ' '), row, i == 0 ? UiTheme.TextPrimary : UiTheme.Accent);
            }
            var state = g.Save();
            g.SetClip(v.Body);
            g.FillRectangle(background, v.Body);
            // Use the same projected grid as the route preview, beneath the magnetic raster.
            PreviewMapStyle.DrawGrid(g, v.Body, v.PixelsPerM, (float)UiScale,
                new PointF((float)(v.Image.Left - v.Tile.Left * v.PixelsPerM),
                    (float)(v.Image.Top + v.Tile.Top * v.PixelsPerM)));
            g.InterpolationMode = frame.ContourInterval.HasValue && v.Image.Width < v.Tile.Image.Width
                ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var dst = RectangleF.Intersect(v.Body, v.Image);
            if (dst.Width > 0 && dst.Height > 0)
            {
                var src = new RectangleF((dst.X - v.Image.X) / v.Image.Width * v.Tile.Image.Width,
                    (dst.Y - v.Image.Y) / v.Image.Height * v.Tile.Image.Height,
                    dst.Width / v.Image.Width * v.Tile.Image.Width, dst.Height / v.Image.Height * v.Tile.Image.Height);
                g.DrawImage(v.Tile.Image, dst, src, GraphicsUnit.Pixel);
            }
            // Grid XY, not geographic north. The formal export applies the local convergence angle.
            if (v.Body.Width > U(136) && v.Body.Height > U(82))
            {
                int x = v.Body.Left + U(24), y = v.Body.Top + U(8);
                g.FillRectangle(axis, x - U(15), y, U(30), U(45));
                DrawLabel(g, "GN", new Rectangle(x - U(15), y, U(30), U(21)), reference, TextFormatFlags.HorizontalCenter);
                g.FillPolygon(ink, new Point[] { new(x, y + U(20)), new(x - U(7), y + U(39)),
                    new(x, y + U(34)), new(x + U(7), y + U(39)) });
                double length = Math.Min(U(92), v.Body.Width / 3) / v.PixelsPerM;
                double power = Math.Pow(10, Math.Floor(Math.Log10(length)));
                double metres = (length / power >= 5 ? 5 : length / power >= 2 ? 2 : 1) * power;
                int width = Math.Max(1, (int)Math.Round(metres * v.PixelsPerM));
                x = v.Body.Left + U(9); y = v.Body.Bottom - U(37);
                int box = Math.Max(width + U(16), U(86));
                g.FillRectangle(axis, x, y, box, U(29));
                DrawLabel(g, metres >= 1000 ? $"{metres / 1000:G4} km" : $"{metres:G4} m",
                    new Rectangle(x, y, box, U(20)), reference, TextFormatFlags.HorizontalCenter);
                x += (box - width) / 2; y += U(22);
                g.DrawLine(rule, x, y, x + width, y);
                g.DrawLine(rule, x, y - U(3), x, y + U(2));
                g.DrawLine(rule, x + width, y - U(3), x + width, y + U(2));
            }
            g.Restore(state);
        }
        if (_startBox is not null)
        {
            using var shade = new SolidBrush(Color.FromArgb(52, UiTheme.Accent));
            using var border = new Pen(UiTheme.Accent, Math.Max(1, U(2))) { DashStyle = DashStyle.Dash };
            g.FillRectangle(shade, _box);
            g.DrawRectangle(border, _box);
        }
        int top = Height - U(49);
        if (Width <= 1 || top < 0) return;
        using var gradient = new LinearGradientBrush(new Rectangle(0, top, Width, U(9)), Color.Blue, Color.Red, 0f);
        var blend = new ColorBlend(64);
        for (int i = 0; i < 64; i++)
        {
            blend.Positions[i] = i / 63f;
            blend.Colors[i] = Color.FromArgb(ProcessingFrame.Colours[frame.Low == frame.High ? 512 : i * 1023 / 63]);
        }
        gradient.InterpolationColors = blend;
        g.FillRectangle(gradient, 0, top, Width, U(8));
        var values = new Rectangle(0, top + U(9), Width, U(21));
        DrawLabel(g, $"{frame.Low:G5}", values, UiTheme.TextSecondary);
        DrawLabel(g, $"{(frame.High + frame.Low) / 2:G5}", values, UiTheme.TextSecondary, TextFormatFlags.HorizontalCenter);
        DrawLabel(g, $"{frame.High:G5} {frame.Unit}", values, UiTheme.TextSecondary, TextFormatFlags.Right);
        DrawLabel(g, "审阅色标  ·  " + frame.Note, new Rectangle(0, top + U(29), Width, U(20)), UiTheme.TextSecondary);
    }
}
