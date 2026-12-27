using System.Globalization;

namespace MagOps.Infrastructure.Services;

/// <summary>
/// Compare one-cell second differences on a common grid footprint. The residual is
/// centre minus the mean of the opposing samples. These are diagnostics, not corrections.
/// </summary>
public static class ProcessingDirectionalQuality
{
    private struct Energy
    {
        private double sum, rounding;
        public void Add(double residual)
        {
            double term = residual * residual - rounding;
            double next = sum + term;
            rounding = (next - sum) - term;
            sum = next;
        }
        public readonly double Mean(int count) => sum / count;
    }

    private static string Format(double value) => value.ToString("G12", CultureInfo.InvariantCulture);

    public static void Evaluate(OasisMapGrid grid, double azimuth, string unit,
        Dictionary<string,string> stats, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        if (!double.IsFinite(azimuth)) throw new ArgumentOutOfRangeException(nameof(azimuth), "测线方位必须是有限角度。");
        if (grid.Width < 2 || grid.Height < 2 || (long)grid.Width * grid.Height != grid.Values.Length ||
            !double.IsFinite(grid.X) || !double.IsFinite(grid.Y) || !double.IsFinite(grid.Cell) || grid.Cell <= 0)
            throw new InvalidDataException("方向高频检查需要有效的等距投影网格。");

        double bearing = azimuth % 360;
        if (bearing < 0) bearing += 360;
        if (bearing == 0 || bearing >= 360) bearing = 0;
        // Work in cell coordinates to avoid round-off from large map origins. This shallow
        // record copy shares the original read-only values. Exact cardinals preserve zero weights
        // at otherwise valid sample locations next to a blank node.
        var cells = grid with { X = 0, Y = 0, Cell = 1 };
        double angle = bearing % 90;
        var (sine, cosine) = Math.SinCos(angle * (Math.PI / 180));
        if (angle == 45) cosine = sine = Math.Sqrt(0.5);
        var (east, north) = (int)(bearing / 90) switch
        {
            0 => (sine, cosine), 1 => (cosine, -sine),
            2 => (-sine, -cosine), _ => (-cosine, sine)
        };
        int count = 0, unsupported = 0;
        int diagonal = grid.Width + (east * north > 0 ? 1 : -1);
        int otherDiagonal = 2 * grid.Width - diagonal;
        Energy along = new(), across = new();
        for (int row = 1; row < grid.Height - 1; row++)
        {
            token.ThrowIfCancellationRequested();
            for (int col = 1; col < grid.Width - 1; col++)
            {
                if ((col & 4095) == 0) token.ThrowIfCancellationRequested();
                int k = row * grid.Width + col;
                double centre = grid.Values[k];
                if (!double.IsFinite(centre)) continue;
                double ahead = ProcessingGridTools.Sample(cells, col + east, row + north);
                double back = ProcessingGridTools.Sample(cells, col - east, row - north);
                double right = ProcessingGridTools.Sample(cells, col + north, row - east);
                double left = ProcessingGridTools.Sample(cells, col - north, row + east);
                if (!double.IsFinite(ahead) || !double.IsFinite(back) ||
                    !double.IsFinite(right) || !double.IsFinite(left))
                {
                    unsupported++;
                    continue;
                }
                double aResidual = centre - (ahead + back) / 2;
                double cResidual = centre - (left + right) / 2;
                // On an exactly linear ramp the two interpolants can round in the same
                // direction. If every antipodal pair contributing to a residual has the
                // centre as its exact mean, its mathematical residual is zero. This avoids
                // reporting a ratio of rounding errors without imposing any signal threshold.
                if (angle != 0 && (aResidual != 0 || cResidual != 0) &&
                    (double)grid.Values[k - 1] + grid.Values[k + 1] == 2 * centre &&
                    (double)grid.Values[k - grid.Width] + grid.Values[k + grid.Width] == 2 * centre)
                {
                    if ((double)grid.Values[k - diagonal] + grid.Values[k + diagonal] == 2 * centre) aResidual = 0;
                    if ((double)grid.Values[k - otherDiagonal] + grid.Values[k + otherDiagonal] == 2 * centre) cResidual = 0;
                }
                along.Add(aResidual);
                across.Add(cResidual);
                count++;
            }
        }

        token.ThrowIfCancellationRequested();
        stats["沿线高频方位 °"] = Format(bearing);
        stats["跨线高频方位 °"] = Format((bearing + 90) % 360);
        stats["方向高频单侧步长 m"] = Format(grid.Cell);
        stats["方向高频共同格点"] = count.ToString(CultureInfo.InvariantCulture);
        stats["方向高频内部支撑不足格点"] = unsupported.ToString(CultureInfo.InvariantCulture);
        string alongRms = "沿线高频 RMS " + unit, acrossRms = "跨线高频 RMS " + unit;
        string alongEnergy = $"沿线高频均方能量 ({unit})²", acrossEnergy = $"跨线高频均方能量 ({unit})²";
        const string ratio = "高频能量比（跨线/沿线）";
        if (count == 0)
        {
            stats.Remove(alongRms);
            stats.Remove(acrossRms);
            stats.Remove(alongEnergy);
            stats.Remove(acrossEnergy);
            stats.Remove(ratio);
            stats["方向高频说明"] = "无四向共同支撑的有效中心格点，未计算 RMS、能量及比值。";
            return;
        }

        stats.Remove("方向高频说明");
        double a = along.Mean(count), c = across.Mean(count);
        stats[alongRms] = Format(Math.Sqrt(a));
        stats[acrossRms] = Format(Math.Sqrt(c));
        stats[alongEnergy] = Format(a);
        stats[acrossEnergy] = Format(c);
        stats[ratio] = a > 0 ? Format(c / a) :
            c == 0 ? "未定义（双向能量均为零）" : "未定义（沿线能量为零）";
    }
}
