using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

// Marching squares on physical grid nodes. Work in pixel-centre coordinates, before KMZ tiling.
internal static class OasisContours
{
    internal static void Draw(Bitmap image, OasisMapGrid grid, OasisPlotExtent extent, double step, CancellationToken token)
    {
        if (!double.IsFinite(step) || step <= 0) throw new InvalidDataException("等值距必须是正数。");
        int w = image.Width, h = image.Height, nx = grid.Width, ny = grid.Height;
        double sx = w * grid.Cell / (extent.Right - extent.Left);
        double sy = h * grid.Cell / (extent.Top - extent.Bottom);
        double x0 = (grid.X - extent.Left) * sx / grid.Cell - .5;
        double y0 = (extent.Top - grid.Y - (ny - 1) * grid.Cell) * sy / grid.Cell - .5;
        double radius = Math.Max(.58 * Math.Min(sx, sy), Math.Max(w, h) / 1650d);
        double reach = radius + .5;
        int band = Math.Clamp(4_194_304 / w, 1, Math.Min(256, h));
        var ink = new byte[band * w];
        var row = new int[w];
        float[] z = grid.Values;
        var bits = image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, image.PixelFormat);
        try
        {
            for (int top = 0; top < h; top += band)
            {
                token.ThrowIfCancellationRequested();
                int end = Math.Min(top + band, h);
                Array.Clear(ink);
                int startY = Math.Max(0, (int)Math.Floor((top - reach - y0) / sy));
                int endY = Math.Min(ny - 1, (int)Math.Ceiling((end + reach - y0) / sy));
                for (int y = startY; y < endY; y++)
                {
                    token.ThrowIfCancellationRequested();
                    int n = (ny - 1 - y) * nx;
                    double py = y0 + y * sy;
                    for (int x = 0; x < nx - 1; x++, n++)
                    {
                        if ((x & 8191) == 0) token.ThrowIfCancellationRequested();
                        double a = z[n], b = z[n + 1], c = z[n - nx + 1], d = z[n - nx];
                        if (!double.IsFinite(a + b + c + d)) continue;
                        double lo = Math.Min(Math.Min(a, b), Math.Min(c, d));
                        double hi = Math.Max(Math.Max(a, b), Math.Max(c, d));
                        if (lo == hi) continue;
                        double px = x0 + x * sx;
                        long last = (long)Math.Floor(hi / step);
                        for (long k = (long)Math.Floor(lo / step) + 1; k <= last; k++)
                        {
                            double value = k * step;
                            int mask = (a >= value ? 1 : 0) | (b >= value ? 2 : 0) |
                                       (c >= value ? 4 : 0) | (d >= value ? 8 : 0);
                            // Interpolate only edges that actually cross this level.
                            PointF Top() => new((float)(px + sx * (value - a) / (b - a)), (float)py);
                            PointF Right() => new((float)(px + sx), (float)(py + sy * (value - b) / (c - b)));
                            PointF Bottom() => new((float)(px + sx * (value - d) / (c - d)), (float)(py + sy));
                            PointF Left() => new((float)px, (float)(py + sy * (value - a) / (d - a)));
                            switch (mask)
                            {
                                case 1: case 14: Line(Top(), Left()); break;
                                case 2: case 13: Line(Top(), Right()); break;
                                case 3: case 12: Line(Left(), Right()); break;
                                case 4: case 11: Line(Right(), Bottom()); break;
                                case 6: case 9: Line(Top(), Bottom()); break;
                                case 7: case 8: Line(Left(), Bottom()); break;
                                case 5: case 10:
                                    // The bilinear saddle determines which diagonal is connected.
                                    double det = (a - value) * (c - value) - (b - value) * (d - value);
                                    if (det > 0) { Line(Top(), Right()); Line(Bottom(), Left()); }
                                    else if (det < 0) { Line(Top(), Left()); Line(Bottom(), Right()); }
                                    else { Line(Top(), Bottom()); Line(Left(), Right()); }
                                    break;
                            }
                        }
                    }
                }

                for (int y = top; y < end; y++)
                {
                    var ptr = bits.Scan0 + y * bits.Stride;
                    Marshal.Copy(ptr, row, 0, w);
                    for (int x = 0, j = (y - top) * w; x < w; x++, j++)
                    {
                        int alpha = ink[j], pixel = row[x];
                        if (alpha == 0 || (uint)pixel >> 24 != 255) continue;
                        int Mix(int shift) => (((pixel >> shift) & 255) * (255 - alpha) + 24 * alpha + 127) / 255;
                        row[x] = unchecked((int)0xff000000) | Mix(16) << 16 | Mix(8) << 8 | Mix(0);
                    }
                    Marshal.Copy(row, 0, ptr, w);
                }

                // Max coverage prevents dark knots at segment joins. Never paint transparent holes.
                void Line(PointF p, PointF q)
                {
                    double dx = q.X - p.X, dy = q.Y - p.Y, length2 = dx * dx + dy * dy;
                    if (length2 == 0) return;
                    int left = Math.Max(0, (int)Math.Ceiling(Math.Min(p.X, q.X) - reach));
                    int right = Math.Min(w - 1, (int)Math.Floor(Math.Max(p.X, q.X) + reach));
                    int first = Math.Max(top, (int)Math.Ceiling(Math.Min(p.Y, q.Y) - reach));
                    int final = Math.Min(end - 1, (int)Math.Floor(Math.Max(p.Y, q.Y) + reach));
                    for (int iy = first; iy <= final; iy++)
                    for (int ix = left; ix <= right; ix++)
                    {
                        double ox = ix - p.X, oy = iy - p.Y;
                        double t = Math.Clamp((ox * dx + oy * dy) / length2, 0, 1);
                        ox -= dx * t;
                        oy -= dy * t;
                        double amount = Math.Clamp(reach - Math.Sqrt(ox * ox + oy * oy), 0, 1);
                        int at = (iy - top) * w + ix;
                        ink[at] = Math.Max(ink[at], (byte)(amount * 180));
                    }
                }
            }
        }
        finally { image.UnlockBits(bits); }
    }
}
