namespace MagOps.Infrastructure.Services;

public readonly record struct ContourSegment(double X1, double Y1, double X2, double Y2, int Level);
public sealed record TerrainContours(int Interval, double Minimum, double Maximum, int MissingSamples,
    IReadOnlyList<ContourSegment> Segments)
{
    // Only the preview is resampled. Do not extend downloads or interpolate across a gap.
    public static TerrainContours Read(TerrainSetSampler dem, TerrainCoverageRequest box, CancellationToken token)
    {
        var info = dem.Info;
        double padX = Math.Max((box.East - box.West) * .15, 2 * info.PixelSizeLongitude);
        double padY = Math.Max((box.North - box.South) * .15, 2 * info.PixelSizeLatitude);
        double width = box.East - box.West + 2 * padX, height = box.North - box.South + 2 * padY;
        int nx = (int)Math.Clamp(Math.Ceiling(width / info.PixelSizeLongitude), 4, 360);
        int ny = (int)Math.Clamp(Math.Ceiling(height / info.PixelSizeLatitude), 4, 360);
        double dx = width / nx, dy = height / ny, west = box.West - padX, south = box.South - padY;
        double[,] values = new double[ny + 1, nx + 1];
        for (int row = 0; row <= ny; row++)
        {
            token.ThrowIfCancellationRequested();
            for (int col = 0; col <= nx; col++)
            {
                double lon = west + col * dx, lat = south + row * dy;
                values[row, col] = double.NaN;
                if (!dem.CanSampleBilinear(lon, lat)) continue;
                try { values[row, col] = dem.SampleBilinear(lon, lat); }
                catch (DemNoDataException) { }
            }
        }
        return Trace(values, west, south, dx, dy, token);
    }

    // South-to-north rows. Marching squares, linear edge crossings and bilinear saddle test.
    public static TerrainContours Trace(double[,] values, double west, double south, double dx, double dy,
        CancellationToken token = default)
    {
        int missing = 0;
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (double h in values)
        {
            if (!double.IsFinite(h)) { missing++; continue; }
            min = Math.Min(min, h);
            max = Math.Max(max, h);
        }
        if (!double.IsFinite(min)) throw new InvalidDataException("预览范围内没有可用高程。");
        double target = Math.Max(1, (max - min) / 18);
        double unit = Math.Pow(10, Math.Floor(Math.Log10(target)));
        int interval = checked((int)(unit * ((target / unit) switch { < 1.5 => 1, < 3.5 => 2, < 7.5 => 5, _ => 10 })));
        var segments = new List<ContourSegment>();
        Span<(double X, double Y)> hits = stackalloc (double, double)[4];
        for (int row = 0; row < values.GetLength(0) - 1; row++)
        {
            token.ThrowIfCancellationRequested();
            for (int col = 0; col < values.GetLength(1) - 1; col++)
            {
                double a = values[row, col], b = values[row, col + 1];
                double c = values[row + 1, col + 1], d = values[row + 1, col];
                if (!double.IsFinite(a + b + c + d)) continue;
                double low = Math.Min(Math.Min(a, b), Math.Min(c, d));
                double high = Math.Max(Math.Max(a, b), Math.Max(c, d));
                double x = west + col * dx, y = south + row * dy;
                for (int level = checked((int)Math.Ceiling(low / interval)); level * (double)interval < high; level++)
                {
                    double h = level * (double)interval;
                    int n = 0;
                    if ((a > h) != (b > h)) hits[n++] = (x + dx * (h - a) / (b - a), y);
                    if ((b > h) != (c > h)) hits[n++] = (x + dx, y + dy * (h - b) / (c - b));
                    if ((d > h) != (c > h)) hits[n++] = (x + dx * (h - d) / (c - d), y + dy);
                    if ((a > h) != (d > h)) hits[n++] = (x, y + dy * (h - a) / (d - a));
                    if (n == 4 && (a - h) * (c - h) < (b - h) * (d - h))
                        (hits[1], hits[3]) = (hits[3], hits[1]);
                    for (int i = 0; i < n; i += 2)
                    {
                        var p = hits[i];
                        var q = hits[i + 1];
                        if (p != q) segments.Add(new(p.X, p.Y, q.X, q.Y, level));
                    }
                }
            }
        }
        return new(interval, min, max, missing, segments);
    }
}
