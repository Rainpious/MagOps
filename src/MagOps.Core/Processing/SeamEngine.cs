namespace MagOps.Core.Processing;

/// <summary>Read-only two-leg review in one metric grid. The caller selects both legs and
/// verifies a common CRS, field quantity and height datum. No leg discovery or correction.</summary>
public static partial class SeamEngine
{
    public static SeamResult Evaluate(SeamLeg first, SeamLeg second, SeamMode mode, double azimuth,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (!double.IsFinite(azimuth) || azimuth < 0 || azimuth > 360)
            throw new ArgumentException("请明确指定网格北顺时针 0 至 360 度的沿线方位角。");
        if (azimuth == 360) azimuth = 0;
        Validate(first);
        Validate(second);
        if (first.SourceKey.Trim().Equals(second.SourceKey.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            if (first.SegmentId == second.SegmentId)
                throw new ArgumentException("同一来源重复选中了同一测段，请选择两个不同测段。");
            if (first.Points[0].RecordId <= second.Points[^1].RecordId && second.Points[0].RecordId <= first.Points[^1].RecordId ||
                first.Points[0].SourceRow <= second.Points[^1].SourceRow && second.Points[0].SourceRow <= first.Points[^1].SourceRow)
                throw new ArgumentException("同一来源两段的记录号或原行范围重叠，请分开选取。");
        }

        var warnings = new List<string>();
        var axis = Axis.Create(azimuth);
        var a = new Track(first, axis, "第一段", warnings, token);
        var b = new Track(second, axis, "第二段", warnings, token);
        if (a.Forward != b.Forward) warnings.Add("两段沿参考轴的行进方向相反，请区分飞向差异和位置差异。");
        if (string.IsNullOrWhiteSpace(first.Day) || string.IsNullOrWhiteSpace(second.Day))
            warnings.Add("测日信息不全，未判定是否跨日。");
        if (string.IsNullOrWhiteSpace(first.Flight) || string.IsNullOrWhiteSpace(second.Flight))
            warnings.Add("架次信息不全，未据时间或测线名推断架次。");
        if (a.Support.HeightCount < a.Support.Count || b.Support.HeightCount < b.Support.Count)
            warnings.Add("高程不完整或基准未核实，缺少可比高程的窗口或箱不计算高差。");

        var details = new List<SeamComparison>();
        bool higher = false;
        double? gap = null, binGap = null, join = null, x = null, y = null;
        double cross;
        if (mode == SeamMode.Parallel)
        {
            cross = Finite(Math.Abs(a.CrossMedian - b.CrossMedian));
            if (cross == 0) throw new ArgumentException("两段横向位置中位数相同，无法确认是平行异线。");
            if (a.MinCross <= b.MaxCross && b.MinCross <= a.MaxCross)
                warnings.Add("两段横向覆盖相交，请核对是否为平行异线。");
            // Masked endpoints cannot create apparent overlap between two disjoint valid ranges.
            if (a.Support.MaxAlongM > b.Support.MinAlongM && b.Support.MaxAlongM > a.Support.MinAlongM)
                CompareParallel(a, b, details, token);
            if (details.Count == 0) warnings.Add("两段没有同时具备沿线重叠和共同有效点的 10 m 箱，无法比较。");
            else warnings.Add("平行异线按同一沿线箱内各自的实测中位数比较，横向位置不同，箱内也不要求同点。");
        }
        else
        {
            higher = a.Min > b.Min;
            var high = higher ? a : b;
            var low = higher ? b : a;
            if (high.Min <= (low.Min + low.Max) / 2 || low.Max >= (high.Min + high.Max) / 2)
                throw new ArgumentException("两段沿线覆盖过度重合或端部不明确，请核对续接关系或改选平行异线复核。");
            var u = End(a, higher, token);
            var v = End(b, !higher, token);
            cross = Finite(Math.Abs(u.Cross - v.Cross));
            if (cross >= Math.Min(a.Max - a.Min, b.Max - b.Min))
                throw new ArgumentException("端部横距不小于较短段的沿线跨度，无法确定同轨续接关系。");
            if (a.MinCross > b.MaxCross || b.MinCross > a.MaxCross)
                warnings.Add("两段横向覆盖不相交，请核对是否确为同轨续接。");
            if (!first.Line.Trim().Equals(second.Line.Trim(), StringComparison.OrdinalIgnoreCase))
                warnings.Add("两段原测线名不同，保留原标识，请核对端点与对应关系。");
            gap = high.Min - low.Max;
            binGap = higher ? u.Along - v.Along : v.Along - u.Along;
            double center = (u.Along + v.Along) / 2, middle = (u.Cross + v.Cross) / 2;
            join = center;
            x = Finite(center * axis.Sin + middle * axis.Cos);
            y = Finite(center * axis.Cos - middle * axis.Sin);
            warnings.Add("续接差取两侧端箱中点处的稳健拟合差。三个窗口共用测点，不代表三次独立实测。");
            if (gap >= 0) warnings.Add(gap == 0 ? "原始投影仅相接，没有正长度重叠。" : "原始投影有间隙，中间没有共同实测覆盖。");
            foreach (int width in new[] { 80, 140, 220 })
            {
                token.ThrowIfCancellationRequested();
                details.Add(CompareWindow(a, b, u, v, center, width, warnings, token));
            }
            if (binGap > 0) warnings.Add("参考位置超出可比端箱范围。请逐窗查看外推距离，外推差不能视为同位实测差。");
        }

        token.ThrowIfCancellationRequested();
        var before = new List<double>();
        var after = new List<double>();
        int increased = 0;
        foreach (var row in details)
        {
            if ((before.Count & 4095) == 0) token.ThrowIfCancellationRequested();
            if (row.BeforeNt is not double p || row.AfterNt is not double q) continue;
            before.Add(p);
            after.Add(q);
            // Match the existing endpoint review's floating-point tolerance, not a quality limit.
            if (Math.Abs(q) > Math.Abs(p) + 1e-8) increased++;
        }
        if (mode == SeamMode.Continuation && before.Count == 0)
            warnings.Add("没有可比的续接窗口，不给出汇总差值。");
        var result = new SeamResult(mode, azimuth, higher, gap, binGap, join, cross,
            Summary(before, false), Summary(after, false), Summary(before, true), Summary(after, true),
            before.Count, increased, a.Support, b.Support, details, warnings) { JoinX = x, JoinY = y };
        token.ThrowIfCancellationRequested();
        return result;

        double? Summary(List<double> items, bool absolute)
        {
            token.ThrowIfCancellationRequested();
            return items.Count == 0 ? null : Median(absolute ? items.Select(Math.Abs).ToArray() : items.ToArray());
        }
    }

    private static void Validate(SeamLeg leg)
    {
        if (string.IsNullOrWhiteSpace(leg.SourceKey) || string.IsNullOrWhiteSpace(leg.Line) || leg.SegmentId <= 0)
            throw new ArgumentException("请提供来源指纹、原测线名和有效测段号。");
        if (leg.Points is null || leg.Points.Count < 2)
            throw new ArgumentException("每一段至少需要两个原始记录才能确定轴向。");
    }

    private static Bin End(Track track, bool minimum, CancellationToken token)
    {
        if (minimum) return track.Bins.First().Value;
        Bin? last = null;
        foreach (var bin in track.Bins.Values)
        {
            token.ThrowIfCancellationRequested();
            last = bin;
        }
        return last!;
    }

    private static void CompareParallel(Track a, Track b, List<SeamComparison> details, CancellationToken token)
    {
        foreach (var (key, u) in a.Bins)
        {
            token.ThrowIfCancellationRequested();
            if (!b.Bins.TryGetValue(key, out var v)) continue;
            details.Add(new(null, (double)key * BinM, a.Describe(u, token), b.Describe(v, token),
                Finite(u.Before - v.Before), Finite(u.After - v.After),
                u.Height is double z1 && v.Height is double z2 ? Finite(z1 - z2) : null));
        }
    }

    private static SeamComparison CompareWindow(Track a, Track b, Bin u, Bin v, double center,
        int width, List<string> warnings, CancellationToken token)
    {
        List<Bin> Window(Track track, Bin endpoint)
        {
            List<Bin> selected = [];
            foreach (var bin in track.Bins.Values)
            {
                token.ThrowIfCancellationRequested();
                if (Math.Abs(bin.Along - endpoint.Along) <= width) selected.Add(bin);
            }
            return selected;
        }

        var first = Window(a, u);
        var second = Window(b, v);
        var left = a.Describe(first, center, token);
        var right = b.Describe(second, center, token);
        if (first.Count < 2 || second.Count < 2)
        {
            warnings.Add($"{width} m 窗至少一侧不足两个有效箱，无法拟合。");
            return new(width, center, left, right, null, null, null);
        }
        if (left.ExtrapolationM > width || right.ExtrapolationM > width)
        {
            warnings.Add($"{width} m 窗至少一侧外推距离超过窗口长度，不给出差值。");
            return new(width, center, left, right, null, null, null);
        }
        if (left.ExtrapolationM > first[^1].Along - first[0].Along ||
            right.ExtrapolationM > second[^1].Along - second[0].Along)
            warnings.Add($"{width} m 窗至少一侧外推距离超过实有端箱跨度，请谨慎核对。");
        if (HasMissingBin(first) || HasMissingBin(second))
            warnings.Add($"{width} m 窗内存在未支撑的沿线箱，拟合只使用实有箱。");

        double Difference(Func<Bin, double> value) =>
            Finite(Predict(first, center, value) - Predict(second, center, value));
        return new(width, center, left, right, Difference(p => p.Before), Difference(p => p.After),
            left.HeightCount == left.Count && right.HeightCount == right.Count
                ? Difference(p => p.Height!.Value) : null);

        static bool HasMissingBin(List<Bin> bins) =>
            Math.Floor(bins[^1].Along / BinM) - Math.Floor(bins[0].Along / BinM) + 1 > bins.Count;
    }

    // Theil–Sen over at most 23 occupied 10 m bins. No pairwise raw-observation matrix.
    private static double Predict(List<Bin> bins, double center, Func<Bin, double> value)
    {
        var scratch = new double[Math.Max(bins.Count, bins.Count * (bins.Count - 1) / 2)];
        int n = 0;
        for (int i = 0; i < bins.Count; i++)
        for (int j = i + 1; j < bins.Count; j++)
            scratch[n++] = Finite((value(bins[j]) - value(bins[i])) / (bins[j].Along - bins[i].Along));
        var slope = Median(scratch.AsSpan(0, n));
        for (int i = 0; i < bins.Count; i++)
            scratch[i] = Finite(value(bins[i]) - slope * (bins[i].Along - center));
        return Median(scratch.AsSpan(0, bins.Count));
    }
}
