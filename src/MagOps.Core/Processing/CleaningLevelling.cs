using static System.Math;

namespace MagOps.Core.Processing;

internal sealed partial class CleaningRun
{
    private void Level(List<Track> tracks)
    {
        double half = Positive("halfWindowM");
        var matched = Triplets(tracks).ToList();
        int supported = 0, considered = 0;
        int size = matched.Count > 0 ? matched.Max(m => m.Middle.Run.Length) : 0;
        double[] work = new double[Min(size, 192)], diffs = new double[size];
        foreach (var m in matched)
        {
            cancel.ThrowIfCancellationRequested();
            if (m.Held) continue;
            var t = m.Middle;
            for (int k = 0; k < t.Run.Length; k++)
            {
                Check(k);
                diffs[k] = Compare(m, k, out var diff) ? diff.Value : double.NaN;
            }
            for (int first = 0; first < t.Run.Length;)
            {
                if (!double.IsFinite(diffs[first])) { first++; continue; }
                int end = first + 1;
                while (end < t.Run.Length && double.IsFinite(diffs[end])) end++;
                int lo = first, hi = first, previousLo = -1, previousHi = -1;
                double residual = 0, mad = 0;
                ResidualWindow? moving = null;
                for (int j = first; j < end; j++)
                {
                    Check(j);
                    int i = t.At(j);
                    if (!Editable(i)) continue;
                    considered++;
                    while (lo < j && s[i] - s[t.At(lo)] > half) lo++;
                    while (hi < end && s[t.At(hi)] - s[i] <= half) hi++;
                    int count = hi - lo;
                    if (count < minPairs || j == lo || j == hi - 1) continue;
                    if (lo != previousLo || hi != previousHi)
                    {
                        previousLo = lo;
                        previousHi = hi;
                        if (count <= work.Length)
                        {
                            diffs.AsSpan(lo, count).CopyTo(work);
                            (residual, mad) = Robust(work.AsSpan(0, count));
                        }
                        else
                        {
                            moving ??= new ResidualWindow(diffs, first, end);
                            (residual, mad) = moving.Measure(lo, hi);
                        }
                    }
                    if (mad > maxMad || Abs(residual) < 1.4826 * mad ||
                        Abs(diffs[j] - residual) > Max(0.5, mad * 4.4478)) continue;
                    // Alternating high/low lines differ by twice the symmetric line offset.
                    // Use a robust window, never the centre sample's own local anomaly.
                    flags[i] |= CleaningFlags.Estimated;
                    supported++;
                    Add(i, Limit(i, -residual / 2), CleaningFlags.Levelling);
                }
                first = end;
            }
        }
        Stat("邻线实测支持点", considered);
        Stat("稳定调平窗口", supported);
        if (supported == 0) Warn("无足够稳定的双侧邻线窗口，未调平。请核对线距、方向、高差和窗口。");
        if (correctedRows > 0) Warn("直接调平只估计当前工作值的剩余线间差，仍须检查边线、弱异常、峰位和接缝。");
        else if (supported > 0 && gain > 0) Warn("稳定窗口没有产生非零改正量，保留原磁场。");
        var training = new List<Evidence>();
        var validation = new List<Evidence>();
        foreach (var m in matched)
            if (Estimate(m, half) is { } evidence)
                (m.Held ? validation : training).Add(evidence);
        Residuals("拟合", training, half);
        // The withheld centre is never levelled. Its immediate neighbours cannot use that
        // line either. Their original triplet residual is a baseline, not a validation score.
        if (validation.Count > 0)
        {
            stats["留出三线基线绝对残差中位数 (nT)"] = F(Median(validation.Select(v => Abs(v.Value)).ToArray()));
            stats["留出三线评价范围"] = "仅报告本步输入的三线基线，不提供独立改后评价。";
            Warn("留出线不参与调平，紧邻测线也不能用它拟合。留出三线仅作基线，不能据此判断调平效果。");
        }
        Stat("整线留出对照", validation.Count);
        if (holdout.Count > 0 && validation.Count == 0) Warn("留出线缺少双侧有效邻线，无法核对留出残差。");
    }

    private string Block(Track track)
    {
        int start = track.Run.Start;
        return string.IsNullOrWhiteSpace(src[start].Block) ? Name(start) : src[start].Block!;
    }

    private void Stitch(List<Track> tracks)
    {
        string reference = options["referenceBlock"], target = options["targetBlock"];
        if (reference.Length == 0 || target.Length == 0 || reference.Equals(target, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请指定两个不同的参考区和待调区。");
        bool IsTarget(Track track) => Block(track).Equals(target, StringComparison.OrdinalIgnoreCase);
        bool IsReference(Track track) => Block(track).Equals(reference, StringComparison.OrdinalIgnoreCase);
        if (!tracks.Any(IsTarget) || !tracks.Any(IsReference)) throw new ArgumentException("未找到对应的同方位区块，请核对区块名、线名和方位。");
        List<Evidence> training = [], validation = [];
        var used = new HashSet<int>();
        const double bin = 50;
        foreach (var m in Repeats(tracks, IsTarget, IsReference))
        {
            if (Estimate(m, bin) is not { } evidence) continue;
            if (m.Held) validation.Add(evidence);
            else if (evidence.Mad <= maxMad && m.Independent(used))
            {
                training.Add(evidence);
                m.Include(used);
            }
        }
        Stat("重叠独立线对", training.Count);
        Stat("重叠配对点", training.Sum(e => e.Count));
        Stat("整线留出对照", validation.Count);
        if (training.Count == 0)
        {
            Warn("没有稳定同轨重叠或高度约束不足，保留原值。");
            return;
        }
        var (diff, mad) = Robust(training.Select(e => e.Value).ToArray());
        stats["待调区减参考区 (nT)"] = F(diff);
        stats["重叠线对 MAD (nT)"] = F(mad);
        if (mad > maxMad || (training.Count > 1 && Abs(diff) < mad * 1.4826))
        {
            Warn("区块差随位置变化或方向不稳定，未做常量拼接。");
            return;
        }
        if (training.Count == 1) Warn("仅有一对有效重叠测段，无法独立验证整块偏移。");
        if (training.Any(e => e.Match.Middle.Sign != e.Match.Left.Sign)) Warn("同轨重叠含相反飞向，请先核对方向改正。");
        if (holdout.Count > 0 && validation.Count == 0) Warn("没有形成独立的同轨留出对照。");
        foreach (var r in segments)
        {
            string name = string.IsNullOrWhiteSpace(src[r.Start].Block) ? Name(r.Start) : src[r.Start].Block!;
            if (!name.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
            for (int i = r.Start; i < r.End; i++)
            {
                Check(i);
                if (Editable(i)) Add(i, Limit(i, -diff), CleaningFlags.Stitch);
            }
        }
        Residuals("拟合", training, bin);
        Residuals("留出", validation, bin);
        if (correctedRows > 0) Warn("区块常量由同轨重叠支持，请复核其他接缝和未重叠区域。");
        else if (gain > 0) Warn("本步未改变所选点磁场，请核对重叠差和待调区选点。");
    }
}
