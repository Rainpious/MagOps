using System.Globalization;

namespace MagOps.Infrastructure.Services;

public sealed record OasisGapLocation(string LeftLine, string RightLine, double StartX, double StartY, double EndX, double EndY);
public sealed record OasisCoverageCheck(double X, double Y, string Reason);
public sealed record OasisGapReport(double LongestGapM, int ComparedSections, OasisGapLocation? LongestStrip,
    double CentralGapM, int ProtectedSamples, OasisCoverageCheck? FilledSample);

public sealed record OasisMapGrid(int Width, int Height, double X, double Y, double Cell, float[] Values)
{
    // Use physical values, never palette classes or the clipped display limits.
    public double? AutomaticContourInterval(CancellationToken token)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int n = 0; n < Values.Length; n++)
        {
            if ((n & 65535) == 0) token.ThrowIfCancellationRequested();
            if (!float.IsFinite(Values[n])) continue;
            min = Math.Min(min, Values[n]);
            max = Math.Max(max, Values[n]);
        }
        return ContourStep(min, max);
    }

    public static double? ContourStep(double min, double max)
    {
        if (!(max > min) || !double.IsFinite(max - min)) return null;
        double target = (max - min) / 12;
        double power = Math.Pow(10, Math.Floor(Math.Log10(target)));
        return power * ((target / power) switch { < 1.5 => 1, < 3.5 => 2, < 7.5 => 5, _ => 10 });
    }

    public static OasisMapGrid Read(string grd, string xyz) => Read(grd, xyz, CancellationToken.None);

    public static OasisMapGrid Read(string grd, string xyz, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var header = new BinaryReader(File.OpenRead(grd));
        header.ReadInt32(); header.ReadInt32();
        int width = header.ReadInt32(), height = header.ReadInt32(), order = header.ReadInt32();
        double dx = header.ReadDouble(), dy = header.ReadDouble(), x = header.ReadDouble(), y = header.ReadDouble(), rotation = header.ReadDouble();
        if (order != 1 || rotation != 0 || dx != dy || !double.IsFinite(dx) || dx <= 0 ||
            width <= 1 || height <= 1 || (long)width * height > 12000000)
            throw new InvalidDataException("成图需要未旋转的等距网格，单幅最多 1200 万格点。");
        var values = new float[width * height];
        Array.Fill(values, float.NaN);
        int valid = 0;
        foreach (string line in File.ReadLines(xyz))
        {
            token.ThrowIfCancellationRequested();
            var remaining = line.AsSpan().Trim();
            if (remaining.IsEmpty) continue;
            var colField = ReadField(ref remaining);
            var rowField = ReadField(ref remaining);
            var valueField = ReadField(ref remaining);
            if (rowField.IsEmpty || valueField.IsEmpty || !remaining.IsEmpty)
                throw new InvalidDataException("Oasis 节点导出列数不符。");
            int col = (int)Math.Round((double.Parse(colField, CultureInfo.InvariantCulture) - x) / dx);
            int row = (int)Math.Round((double.Parse(rowField, CultureInfo.InvariantCulture) - y) / dy);
            if ((uint)col >= width || (uint)row >= height) throw new InvalidDataException("XYZ 节点超出 GRD 范围。");
            var value = (float)double.Parse(valueField, CultureInfo.InvariantCulture);
            if (!float.IsFinite(value) || value < -1e30) continue;
            int index = row * width + col;
            if (float.IsFinite(values[index])) throw new InvalidDataException("Oasis 节点坐标精度不足，存在重复格点。");
            values[index] = value;
            valid++;
        }
        if (valid < 2) throw new InvalidDataException("Oasis 网格缺少有效节点。");
        return new(width, height, x, y, dx, values);
    }

    private static ReadOnlySpan<char> ReadField(ref ReadOnlySpan<char> remaining)
    {
        int end = 0;
        while (end < remaining.Length && !char.IsWhiteSpace(remaining[end])) end++;
        var field = remaining[..end];
        remaining = remaining[end..].TrimStart();
        return field;
    }

    internal bool HasData(double x, double y)
    {
        int col = (int)Math.Round((x - X) / Cell), row = (int)Math.Round((y - Y) / Cell);
        return (uint)col < Width && (uint)row < Height && float.IsFinite(Values[row * Width + col]);
    }

    // Compare only stretches where both adjacent tracks were actually sampled.
    public (double LongestGapM, int ComparedSections) InspectGaps(OasisSurveyInput input, double spacing, double azimuth,
        double minimumOverlap) => InspectGaps(input, spacing, azimuth, minimumOverlap, CancellationToken.None);

    public (double LongestGapM, int ComparedSections) InspectGaps(OasisSurveyInput input, double spacing, double azimuth,
        double minimumOverlap, CancellationToken token)
    {
        var report = InspectCoverage(input, spacing, azimuth, minimumOverlap, [], token);
        return (report.LongestGapM, report.ComparedSections);
    }

    private readonly record struct Run(int Count, double X, double Y, int CentralCount);

    // Keep the same projected test points for every radius and cell size.
    // Only protect centres that were blank in the original fine grid.
    public OasisGapReport InspectCoverage(OasisSurveyInput input, double spacing, double azimuth,
        double minimumOverlap, List<OasisCoverageCheck> protectedPoints, CancellationToken token, bool collect = false)
    {
        void Protect(double x, double y, string reason)
        {
            if (collect && !HasData(x, y)) protectedPoints.Add(new(x, y, reason));
        }
        double sin = Math.Sin(azimuth * Math.PI / 180), cos = Math.Cos(azimuth * Math.PI / 180);
        var sections = new SortedDictionary<int, Dictionary<int, double>>();
        for (int id = 0; id < input.Lines.Count; id++)
        {
            var points = input.Lines[id].Points;
            for (int i = 1; i < points.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var a = points[i - 1]; var b = points[i];
                double da = (a.X - X) * sin + (a.Y - Y) * cos, db = (b.X - X) * sin + (b.Y - Y) * cos;
                if (double.Hypot(b.X - a.X, b.Y - a.Y) > spacing)
                {
                    Protect((a.X + b.X) / 2, (a.Y + b.Y) / 2, $"测线 {input.Lines[id].Name} 采样中断");
                    continue;
                }
                if (da == db) continue;
                for (int bin = (int)Math.Ceiling(Math.Min(da, db) / Cell); bin <= Math.Floor(Math.Max(da, db) / Cell); bin++)
                {
                    double t = (bin * Cell - da) / (db - da);
                    double cross = (a.X - X + t * (b.X - a.X)) * cos - (a.Y - Y + t * (b.Y - a.Y)) * sin;
                    if (!sections.TryGetValue(bin, out var observations)) sections[bin] = observations = [];
                    observations[id] = cross;
                }
            }
        }
        int probes = Math.Max(3, (int)Math.Ceiling(1.5 * spacing / Cell));
        var previous = new Dictionary<(int Left, int Right, int Probe), Run>();
        var overlap = new Dictionary<(int Left, int Right), (int Bin, int Count)>();
        int longestOverlap = 0;
        int previousBin = int.MinValue;
        int compared = 0, longest = 0, central = 0;
        OasisGapLocation? strip = null;
        foreach (var (bin, observations) in sections)
        {
            token.ThrowIfCancellationRequested();
            var current = new Dictionary<(int Left, int Right, int Probe), Run>();
            if (previousBin != bin - 1) previous.Clear();
            var tracks = observations.OrderBy(o => o.Value).ToArray();
            for (int j = 1; j < tracks.Length; j++)
            {
                var left = tracks[j - 1]; var right = tracks[j];
                double gap = right.Value - left.Value;
                if (gap > spacing * 1.5)
                {
                    double mid = (left.Value + right.Value) / 2;
                    Protect(X + bin * Cell * sin + mid * cos, Y + bin * Cell * cos - mid * sin, "超宽线间空白");
                    continue;
                }
                if (gap < spacing * 0.5 || input.Lines[left.Key].Name == input.Lines[right.Key].Name) continue;
                compared++;
                var pair = (left.Key, right.Key);
                int overlapCount = overlap.TryGetValue(pair, out var last) && last.Bin == bin - 1 ? last.Count + 1 : 1;
                overlap[pair] = (bin, overlapCount);
                longestOverlap = Math.Max(longestOverlap, overlapCount);
                for (int k = 1; k < probes; k++)
                {
                    double cross = left.Value + gap * k / probes, along = bin * Cell;
                    double x = X + along * sin + cross * cos, y = Y + along * cos - cross * sin;
                    if (HasData(x, y)) continue;
                    var key = (left.Key, right.Key, k);
                    var best = previous.GetValueOrDefault(key);
                    var lower = previous.GetValueOrDefault((left.Key, right.Key, k - 1));
                    var upper = previous.GetValueOrDefault((left.Key, right.Key, k + 1));
                    // Require a sustained strip within the middle third. An edge void
                    // that only touches the centre once must not trigger a wider search.
                    int centre = 3 * k >= probes && 3 * k <= 2 * probes
                        ? 1 + Math.Max(best.CentralCount, Math.Max(lower.CentralCount, upper.CentralCount)) : 0;
                    if (lower.Count > best.Count) best = lower;
                    if (upper.Count > best.Count) best = upper;
                    var run = best.Count == 0 ? new Run(1, x, y, centre) : best with { Count = best.Count + 1, CentralCount = centre };
                    current[key] = run;
                    if (run.Count > longest)
                    {
                        longest = run.Count;
                        strip = new(input.Lines[left.Key].Name, input.Lines[right.Key].Name, run.X, run.Y, x, y);
                    }
                    central = Math.Max(central, centre);
                }
            }
            previous = current;
            previousBin = bin;
        }
        if (compared < 3 || longestOverlap * Cell < minimumOverlap)
            throw new InvalidDataException("相邻实测线的连续共同覆盖不足以判断条状空隙，请核对线距、方位和所选测线。");
        return new(longest * Cell, compared, strip, central * Cell, protectedPoints.Count,
            protectedPoints.FirstOrDefault(p => HasData(p.X, p.Y)));
    }
}
