using static System.Math;

namespace MagOps.Core.Processing;

internal sealed partial class CleaningRun
{
    private readonly record struct Intersection(int Main, int Tie, double Fraction, double Difference);
    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;

    private bool Intersect(int a, int b, out Intersection result)
    {
        result = default;
        ref readonly var p = ref src[a];
        ref readonly var q = ref src[b];
        double ux = src[a + 1].X - p.X, uy = src[a + 1].Y - p.Y;
        double vx = src[b + 1].X - q.X, vy = src[b + 1].Y - q.Y;
        double denominator = Cross(ux, uy, vx, vy);
        if (Abs(denominator) <= 1e-10 || Abs(denominator) < 0.5 * double.Hypot(ux, uy) * double.Hypot(vx, vy)) return false;
        double t = Cross(q.X - p.X, q.Y - p.Y, vx, vy) / denominator;
        double u = Cross(q.X - p.X, q.Y - p.Y, ux, uy) / denominator;
        if (t < 0 || t > 1 || u < 0 || u > 1) return false;
        if (!Gradient(a, a + 1) || !Gradient(b, b + 1) ||
            !Height(a, Lerp(p.Altitude, src[a + 1].Altitude, t), Lerp(q.Altitude, src[b + 1].Altitude, u))) return false;
        double difference = Lerp(p.Field, src[a + 1].Field, t) - Lerp(q.Field, src[b + 1].Field, u);
        result = new Intersection(a, b, t, difference);
        return true;
    }

    private void Crossovers()
    {
        var ties = Names("tieLines");
        if (ties.Count == 0) throw new ArgumentException("请填写用作固定参考的联络测线。");
        if (ties.Overlaps(holdout) && ties.IsSubsetOf(holdout)) throw new ArgumentException("所有参考线均已留出，无法拟合。");
        var cells = new Dictionary<(long, long), List<int>>();
        IEnumerable<(long, long)> Cells(int index)
        {
            var a = src[index];
            var b = src[index + 1];
            long x0 = (long)Floor(Min(a.X, b.X) / maxGapM), x1 = (long)Floor(Max(a.X, b.X) / maxGapM);
            long y0 = (long)Floor(Min(a.Y, b.Y) / maxGapM), y1 = (long)Floor(Max(a.Y, b.Y) / maxGapM);
            for (long xx = x0; xx <= x1; xx++)
                for (long yy = y0; yy <= y1; yy++)
                    yield return (xx, yy);
        }
        foreach (var r in segments)
        {
            if (!ties.Contains(Name(r.Start))) continue;
            for (int j = r.Start; j < r.End - 1; j++)
            {
                Check(j);
                if (!FitPoint(j) || !FitPoint(j + 1)) continue;
                foreach (var cell in Cells(j))
                {
                    if (!cells.TryGetValue(cell, out var list)) cells[cell] = list = [];
                    list.Add(j);
                }
            }
        }
        if (cells.Count == 0) throw new ArgumentException("未找到足够有效的参考线测段。");
        int fitted = 0, applied = 0, rejected = 0, fitChanged = 0, heldChanged = 0;
        List<double> fitBefore = [], fitAfter = [], testBefore = [], testAfter = [];
        var visited = new HashSet<int>();
        foreach (var r in segments)
        {
            cancel.ThrowIfCancellationRequested();
            if (ties.Contains(Name(r.Start)) || Held(r.Start)) continue;
            var observations = new Dictionary<string, List<Intersection>>(StringComparer.OrdinalIgnoreCase);
            for (int j = r.Start; j < r.End - 1; j++)
            {
                Check(j);
                if (!Editable(j) || !Editable(j + 1) || !FitPoint(j) || !FitPoint(j + 1)) continue;
                visited.Clear();
                foreach (var cell in Cells(j))
                {
                    if (!cells.TryGetValue(cell, out var candidates)) continue;
                    foreach (int t in candidates)
                    {
                        if (!visited.Add(t) || !Intersect(j, t, out var hit)) continue;
                        string key = Name(t);
                        if (!observations.TryGetValue(key, out var list)) observations[key] = list = [];
                        list.Add(hit);
                        flags[j] |= CleaningFlags.Estimated;
                    }
                }
            }
            if (observations.Count == 0) continue;
            // Multiple edges can meet at a vertex. Every named tie has a single vote.
            var samples = observations.Values.Where(list => !Held(list[0].Tie))
                .Select(list => Median(list.Select(hit => hit.Difference).ToArray())).ToArray();
            var (offset, mad) = Robust(samples);
            if (samples.Length < minPairs || mad > maxMad || Abs(offset) < 1.4826 * mad)
            {
                rejected++;
                continue;
            }
            fitted++;
            int priorCount = correctedRows;
            for (int j = r.Start; j < r.End; j++)
            {
                Check(j);
                if (Editable(j)) Add(j, Limit(j, -offset), CleaningFlags.Crossover | CleaningFlags.Levelling);
            }
            if (correctedRows > priorCount) applied++;
            foreach (var list in observations.Values)
            {
                bool held = Held(list[0].Tie);
                double before = Median(list.Select(h => h.Difference).ToArray());
                double after = Median(list.Select(h => h.Difference + Lerp(corrections[h.Main], corrections[h.Main + 1], h.Fraction)).ToArray());
                if (after != before)
                {
                    if (held) heldChanged++;
                    else fitChanged++;
                }
                (held ? testBefore : fitBefore).Add(Abs(before));
                (held ? testAfter : fitAfter).Add(Abs(after));
            }
        }
        Stat("通过拟合的交点测段", fitted);
        Stat("交点调平测段", applied);
        Stat("独立交点不足或离散超限段", rejected);
        Stat("拟合主线与参考线对", fitBefore.Count);
        Stat("留出主线与参考线对", testBefore.Count);
        void Report(string label, List<double> before, List<double> after, int changed)
        {
            if (before.Count == 0) return;
            if (changed == 0) stats[label + "基线绝对残差中位数 (nT)"] = F(Median(before.ToArray()));
            else
            {
                stats[label + "差值受影响线对 / 总线对"] = $"{changed} / {before.Count}";
                stats[label + "绝对残差中位数前 / 后 (nT)"] = $"{F(Median(before.ToArray()))} / {F(Median(after.ToArray()))}";
            }
        }
        Report("拟合", fitBefore, fitAfter, fitChanged);
        Report("留出", testBefore, testAfter, heldChanged);
        if (holdout.Count > 0 && testBefore.Count == 0) Warn("没有可用的留出参考线交点。");
        if (fitted == 0) Warn("无足够独立且稳定的交点，主测线未调整。");
        else if (applied == 0 && gain > 0) Warn("通过拟合的测段没有产生非零改正量，保留原磁场。");
        if (applied > 0) Warn("交点调平固定参考线，仅对主测段估计常量。需先排除方向差和高差影响。");
    }
}
