using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal static class OasisDisplayRaster
{
    internal static Bitmap Create(OasisMapProduct product, OasisDisplayPixels size, CancellationToken token)
    {
        var legend = product.Legend ?? throw new InvalidDataException("缺少图例。");
        var transform = legend.Transform ?? throw new InvalidDataException("缺少颜色变换。");
        int[] colours = transform.Colours.Select(c => unchecked((int)0xff000000) |
            int.Parse(c.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        token.ThrowIfCancellationRequested();
        var output = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        try
        {
            var target = output.LockBits(new Rectangle(Point.Empty, output.Size), ImageLockMode.WriteOnly, output.PixelFormat);
            try
            {
                if (transform.OasisZone != null)
                    CopyNative(product, size, target, colours, token);
                else
                    PaintGrid(product.Grid, size, target, transform, colours, token);
            }
            finally { output.UnlockBits(target); }
            if (legend.ContourInterval is double interval)
                OasisContours.Draw(output, product.Grid, legend.Extent!, interval, token);
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    private static void CopyNative(OasisMapProduct product, OasisDisplayPixels size, BitmapData target,
        int[] colours, CancellationToken token)
    {
        string path = OasisDisplayResolution.NativePath(product.NativeImage ??
            throw new InvalidDataException("缺少原生栅格图。"), size.Multiplier);
        var grid = product.Grid;
        var frame = product.Legend!.Extent!;
        var source = OasisPlotExtent.Read(grid, path);
        using var image = new Bitmap(path);
        if (image.Width != size.Width || image.Height < 2)
            throw new InvalidDataException($"Oasis 未能按 {size.Multiplier}× 输出完整图幅，请降低对应显示倍率。");

        // XML stores the extreme pixel centres. Sample the same geographic frame at either density.
        static int Pixel(double v, double low, double high, int count) =>
            Math.Clamp((int)Math.Round((v - low) * (count - 1) / (high - low)), 0, count - 1);
        int[] columns = Enumerable.Range(0, size.Width).Select(x =>
            Pixel(frame.X((x + .5) / size.Width), source.Left, source.Right, image.Width)).ToArray();
        var lut = colours.Distinct().ToDictionary(x => x);
        bool white = lut.ContainsKey(-1);
        lut[-1] = -1;
        int Resolve(int value)
        {
            // Old EXPMAP encoders occasionally round an RGB channel by one at HD strip joins.
            // Restore only an unambiguous ITR entry. Never interpolate two class colours.
            int? match = null;
            foreach (int c in colours.Append(-1).Distinct())
            {
                if (Math.Abs((value & 255) - (c & 255)) > 1 ||
                    Math.Abs(((value >> 8) & 255) - ((c >> 8) & 255)) > 1 ||
                    Math.Abs(((value >> 16) & 255) - ((c >> 16) & 255)) > 1) continue;
                if (match.HasValue) throw new InvalidDataException("原生 PNG 的颜色无法唯一对应 ITR。");
                match = c;
            }
            return lut[value] = match ?? throw new InvalidDataException($"原生 PNG 颜色 {value:X8} 与 MAP 的 ITR 不一致。");
        }

        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int[] src = new int[image.Width], row = new int[size.Width];
            for (int y = 0; y < size.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                int sy = Pixel(frame.Y(1 - (y + .5) / size.Height), source.Top, source.Bottom, image.Height);
                Marshal.Copy(data.Scan0 + sy * data.Stride, src, 0, src.Length);
                int offset = (grid.Height - 1 - y / size.Multiplier) * grid.Width;
                for (int x = 0; x < row.Length; x++)
                {
                    int pixel = src[columns[x]];
                    if (!lut.TryGetValue(pixel, out int c)) c = Resolve(pixel);
                    row[x] = c == -1 && (!white || !float.IsFinite(grid.Values[offset + x / size.Multiplier])) ? 0 : c;
                }
                Marshal.Copy(row, 0, target.Scan0 + y * target.Stride, row.Length);
            }
        }
        finally { image.UnlockBits(data); }
    }

    // Managed colour modes interpolate only for display, before applying the original ZON.
    // Preserve the nearest cell's no-data mask and never blend across missing neighbours.
    private static void PaintGrid(OasisMapGrid grid, OasisDisplayPixels size, BitmapData target,
        OasisColourTransform transform, int[] colours, CancellationToken token)
    {
        int factor = size.Multiplier, w = grid.Width;
        float[] values = grid.Values;
        int[] row = new int[size.Width];
        for (int y = 0; y < size.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            double gy = Math.Clamp(grid.Height - (y + .5) / factor - .5, 0, grid.Height - 1);
            int a = (int)gy * w, b = Math.Min(a + w, values.Length - w);
            double dy = gy - (int)gy;
            int offset = (grid.Height - 1 - y / factor) * w;
            for (int x = 0; x < size.Width; x++)
            {
                double z = values[offset + x / factor];
                if (!double.IsFinite(z)) { row[x] = 0; continue; }
                if (factor > 1)
                {
                    double gx = Math.Clamp((x + .5) / factor - .5, 0, w - 1);
                    int left = (int)gx, right = Math.Min(left + 1, w - 1);
                    double dx = gx - left;
                    double low = values[a + left] * (1 - dx) + values[a + right] * dx;
                    double high = values[b + left] * (1 - dx) + values[b + right] * dx;
                    if (double.IsFinite(low) && double.IsFinite(high)) z = low * (1 - dy) + high * dy;
                }
                row[x] = colours[transform.Index(z)];
            }
            Marshal.Copy(row, 0, target.Scan0 + y * target.Stride, row.Length);
        }
    }
}
