namespace MagOps.Infrastructure.Services;

/// <summary>Spatial grouping only. Keep the production LinePass and all source ordinals intact.</summary>
internal sealed class OasisPassPlan
{
    internal const string Column = "MagOpsOasisPass";
    private readonly record struct Point(UavMagCanonicalSample Sample, int Recognition, int Pass, double X, double Y);
    private readonly List<Point> points = [];
    private readonly Dictionary<int,int> changes = new();

    internal void Add(UavMagCanonicalSample sample, MagneticSegmentAssignment? assignment, double x, double y)
        => points.Add(new(sample, assignment?.RecognizedOrdinal ?? 0, assignment?.LinePass ?? 0, x, y));

    internal bool Resolve()
    {
        // A recognized ordinal is unique across all matched passes in this audit.
        // Keep hard boundaries introduced by either production filter unless both
        // sides independently show continuous motion across a known exact repeat.
        int mapped = 0;
        for (int i = 0; i < points.Count; ++i)
        {
            var p = points[i];
            if (i == 0 || p.Pass != points[i-1].Pass || p.Recognition != points[i-1].Recognition)
            {
                if (i == 0 || !CanBridge(i)) mapped = p.Pass;
            }
            if (mapped != p.Pass) changes[i] = mapped;
        }
        return changes.Count != 0;
    }

    internal string PassAt(int index, string strict) => changes.TryGetValue(index, out int pass)
        ? pass.ToString(System.Globalization.CultureInfo.InvariantCulture) : strict;

    private bool CanBridge(int i)
    {
        const int side = 5;
        if (i <= side || i + side >= points.Count) return false;
        var a = points[i-1]; var b = points[i];
        if (a.Recognition == 0 || a.Recognition != b.Recognition || a.Pass == b.Pass ||
            !a.Sample.NextIsExactRepeat || b.Sample.SourceRecord != a.Sample.SourceRecord + 2)
            return false;

        // Conservative instrument field checks, in projected metres. No extrapolation
        // through a turn, frozen fix, stationary end, unrelated exclusion or time jump.
        for (int j = i-side; j <= i+side; j++)
        {
            var u = points[j-1]; var v = points[j];
            if (u.Recognition != a.Recognition || v.Recognition != a.Recognition ||
                u.Sample.SourceFile != v.Sample.SourceFile ||
                (v.Sample.TimestampUtc-u.Sample.TimestampUtc).TotalSeconds is < 0 or > 1 ||
                (j != i && (v.Pass != u.Pass || v.Sample.SourceRecord != u.Sample.SourceRecord+1)) ||
                double.Hypot(v.X-u.X,v.Y-u.Y) > 5) return false;
        }
        var start = points[i-side-1]; var end = points[i+side];
        double ax = a.X-start.X, ay = a.Y-start.Y, bx = end.X-b.X, by = end.Y-b.Y;
        double l = double.Hypot(ax,ay), r = double.Hypot(bx,by);
        return l >= 2 && r >= 2 && ax*bx+ay*by >= 0.9*l*r &&
            (b.X-a.X)*(ax+bx)+(b.Y-a.Y)*(ay+by) > 0;
    }
}
