namespace MagOps.Reporting;

public sealed record CheckLinePoint(double X, double Y, double Field);
public sealed record CheckLineObservation(double X, double Y, double OriginalNt, double CheckNt)
{
    public double DifferenceNt => CheckNt - OriginalNt;
}
public sealed record CheckLineAccuracy(double? RmsDifferenceNt, double? PrecisionNt, double? MatchedLengthM,
    IReadOnlyList<CheckLineObservation> Observations);

/// <summary>Check-line comparisons within observed intervals and intersections on a common metre grid.</summary>
public static class CheckLineAccuracyService
{
    public static CheckLineAccuracy Repeat(IReadOnlyList<CheckLinePoint[]> original,
        IReadOnlyList<CheckLinePoint[]> check, double toleranceM)
    {
        var axis = original.Where(run => run.Length >= 2).MaxBy(run => Distance(run[0], run[^1]));
        if (axis is null || Distance(axis[0], axis[^1]) < .01) return Summary([], 0);
        var start = axis[0];
        var end = axis[^1];
        double length = Distance(start, end);
        double Along(CheckLinePoint p) => ((p.X - start.X) * (end.X - start.X) +
            (p.Y - start.Y) * (end.Y - start.Y)) / length;
        var covered = original.SelectMany(run => Monotone(run, Along))
            .Select(run => run.Select(point => (Station: Along(point), Point: point)).ToArray()).ToArray();
        var values = new List<CheckLineObservation>();
        double matchedLength = 0;
        foreach (var run in check)
        {
            CheckLinePoint? last = null;
            int priorFragment = -1;
            foreach (var point in run)
            {
                double station = Along(point);
                CheckLinePoint? match = null;
                int candidateFragment = -1;
                for (int index = 0; index < covered.Length; index++)
                {
                    var fragment = covered[index];
                    if (station < fragment[0].Station || station > fragment[^1].Station) continue;
                    int first = 0, lastIndex = fragment.Length - 1;
                    while (first + 1 < lastIndex)
                    {
                        int mid = (first + lastIndex) / 2;
                        if (fragment[mid].Station <= station) first = mid; else lastIndex = mid;
                    }
                    var a = fragment[first];
                    var b = fragment[lastIndex];
                    var interpolated = Interpolate(a.Point, b.Point, (station - a.Station) / (b.Station - a.Station));
                    if (Distance(interpolated, point) > toleranceM) continue;
                    if (match is not null) { match = null; break; }
                    match = interpolated;
                    candidateFragment = index;
                }
                if (match is null) { last = null; continue; }
                if (last is not null && priorFragment == candidateFragment) matchedLength += Distance(last, point);
                values.Add(new(point.X, point.Y, match.Field, point.Field));
                last = point;
                priorFragment = candidateFragment;
            }
        }
        return Summary(values, matchedLength);
    }

    public static CheckLineAccuracy Tie(IReadOnlyList<CheckLinePoint[]> original, IReadOnlyList<CheckLinePoint[]> check,
        double mergeDistanceM = .5)
    {
        var values = new List<CheckLineObservation>();
        // Index short observed segments by grid cell; long gaps are split by the caller.
        const double cell = 50;
        var index = new Dictionary<(long X, long Y), List<int>>();
        var originalSegments = Segments(original).ToArray();
        for (int i = 0; i < originalSegments.Length; i++)
        {
            var segment = originalSegments[i];
            foreach (var key in Cells(segment.A, segment.B, cell))
            {
                if (!index.TryGetValue(key, out var list)) index[key] = list = [];
                list.Add(i);
            }
        }
        foreach (var (c, d) in Segments(check))
        {
            var candidates = Cells(c, d, cell).Where(index.ContainsKey).SelectMany(key => index[key]).Distinct();
            foreach (int candidate in candidates)
            {
                var (a, b) = originalSegments[candidate];
                double rx = b.X - a.X, ry = b.Y - a.Y, sx = d.X - c.X, sy = d.Y - c.Y;
                double denominator = rx * sy - ry * sx;
                // Parallel or effectively parallel observed segments are not tie-line crossings.
                if (Math.Abs(denominator) < .173648 * Distance(a, b) * Distance(c, d)) continue;
                double t = ((c.X - a.X) * sy - (c.Y - a.Y) * sx) / denominator;
                double u = ((c.X - a.X) * ry - (c.Y - a.Y) * rx) / denominator;
                if (t is < -1e-10 or > 1.0000000001 || u is < -1e-10 or > 1.0000000001) continue;
                var main = Interpolate(a, b, Math.Clamp(t, 0, 1));
                if (values.Any(row => Math.Abs(row.X - main.X) <= mergeDistanceM && Math.Abs(row.Y - main.Y) <= mergeDistanceM &&
                    Math.Sqrt(Math.Pow(row.X - main.X, 2) + Math.Pow(row.Y - main.Y, 2)) <= mergeDistanceM)) continue;
                values.Add(new(main.X, main.Y, main.Field, Interpolate(c, d, Math.Clamp(u, 0, 1)).Field));
            }
        }
        return Summary(values, null);
    }

    private static IEnumerable<CheckLinePoint[]> Monotone(CheckLinePoint[] source, Func<CheckLinePoint, double> along)
    {
        if (source.Length < 2) yield break;
        int start = 0, direction = 0;
        for (int i = 1; i < source.Length; i++)
        {
            double delta = along(source[i]) - along(source[i - 1]);
            int sign = Math.Abs(delta) < 1e-7 ? 0 : Math.Sign(delta);
            if (sign == 0 || direction != 0 && sign != direction)
            {
                if (i - start >= 2) yield return Ordered(source[start..i], direction);
                start = sign == 0 ? i : i - 1;
            }
            direction = sign;
        }
        if (source.Length - start >= 2) yield return Ordered(source[start..], direction);

        static CheckLinePoint[] Ordered(CheckLinePoint[] rows, int sign)
        {
            if (sign < 0) Array.Reverse(rows);
            return rows;
        }
    }

    private static IEnumerable<(CheckLinePoint A, CheckLinePoint B)> Segments(IEnumerable<CheckLinePoint[]> runs) =>
        runs.SelectMany(run => run.Zip(run.Skip(1))).Where(segment => Distance(segment.First, segment.Second) > .001);

    private static IEnumerable<(long X, long Y)> Cells(CheckLinePoint a, CheckLinePoint b, double cell)
    {
        long left = (long)Math.Floor(Math.Min(a.X, b.X) / cell), right = (long)Math.Floor(Math.Max(a.X, b.X) / cell);
        long bottom = (long)Math.Floor(Math.Min(a.Y, b.Y) / cell), top = (long)Math.Floor(Math.Max(a.Y, b.Y) / cell);
        for (long x = left; x <= right; x++)
        for (long y = bottom; y <= top; y++)
            yield return (x, y);
    }

    internal static CheckLineAccuracy Summary(List<CheckLineObservation> values, double? length)
    {
        double? rms = values.Count == 0 ? null : Math.Sqrt(values.Average(row => Math.Pow(row.DifferenceNt, 2)));
        return new(rms, rms / Math.Sqrt(2), length, values);
    }

    private static CheckLinePoint Interpolate(CheckLinePoint a, CheckLinePoint b, double t) =>
        new(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y), a.Field + t * (b.Field - a.Field));

    private static double Distance(CheckLinePoint a, CheckLinePoint b) =>
        Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
}
