using static System.Math;

namespace MagOps.Core.Processing;

internal sealed partial class CleaningRun
{
    private static List<Evidence> NonOverlapping(IEnumerable<Evidence> matches)
    {
        var used = new HashSet<int>();
        var disjoint = new List<Evidence>();
        // Sweep neighbours from left to right. Prefer the best-supported match on the same
        // footprint, so a long central triplet does not displace two independent groups.
        foreach (var row in matches.OrderBy(e => e.Match.Right?.Cross ?? e.Match.Middle.Cross)
            .ThenByDescending(e => e.Bins).ThenBy(e => e.Mad))
        {
            if (!row.Match.Independent(used)) continue;
            row.Match.Include(used);
            disjoint.Add(row);
        }
        return disjoint;
    }

    // Additional diagnostic on the actual segment selection. It must not change fit weights.
    private int HeadingLineSupport(string label, List<Evidence> selected)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count=0;
        foreach (var e in selected)
        {
            var m=e.Match;
            string[] names=m.Right is { } right
                ? [Name(m.Middle.Run.Start),Name(m.Left.Run.Start),Name(right.Run.Start)]
                : [Name(m.Middle.Run.Start),Name(m.Left.Run.Start)];
            // An opposite-direction repeat can intentionally use the same line name twice.
            if (names.Any(used.Contains)) continue;
            used.UnionWith(names);
            count++;
        }
        Stat(label+" 不复用线名组数",count);
        if (count<selected.Count)
            Warn("不共享测段的方向组仍有线名重复。请核对分段、重复飞行和独立支撑，勿将测段数当作独立航线数。");
        return count;
    }

    private void Heading(List<Track> tracks)
    {
        string method = options["method"];
        bool manual = method == "手动改正表", confirmed = options["confirmed"] == "是";
        double specified = Number("differenceNt"), bin = Positive("binM");
        int required = Integer("minGroups", 1, 1_000_000);
        int groupCount = 0, accepted = 0, applied = 0, usable = 0, independent = 0, holdouts = 0, separateHoldouts = 0;
        stats["方向差约定"] = "正向减反向，格网北起顺时针";
        stats["方向依据"] = "连续投影航迹";
        if (!confirmed) Warn("未确认机头随航迹反转及方向改正历史，仅估计航迹相关差值，不写入改正。");
        if (manual) Warn("手动差值只适用于指定的一对相反方位，需核实方向试验和正负号。");
        if (options["group"] == "全工区") Warn("全工区共用方向差，请核对不同测日、设备和安装条件能否合并。");
        foreach (var group in tracks.GroupBy(t => t.Group))
        {
            cancel.ThrowIfCancellationRequested();
            var subset = group.ToArray();
            string key = $"组 {++groupCount} {group.Key}";
            IEnumerable<Match> candidates = method == "同轨反向复测"
                ? Repeats(subset, t => t.Sign > 0, t => t.Sign < 0) : Triplets(subset);
            var training = new List<Evidence>();
            var validation = new List<Evidence>();
            foreach (var m in candidates)
            {
                if (Estimate(m, bin) is not { } evidence) continue;
                if (m.Held) validation.Add(evidence);
                else if (evidence.Mad <= maxMad) training.Add(evidence);
            }

            var disjoint = NonOverlapping(training);
            int distinctLines=HeadingLineSupport(key+" 拟合",disjoint);
            usable += training.Count;
            independent += disjoint.Count;
            holdouts += validation.Count;
            var (estimate, mad) = Robust(disjoint.Select(e => e.Value).ToArray());
            double d = manual ? specified : estimate;
            int aligned = training.Count(e => Sign(e.Value) == Sign(d));
            double agreement = training.Count == 0 ? 0 : (double)aligned / training.Count;
            stats[key + " 方向差 (nT)"] = double.IsFinite(d) ? F(d) : "无有效估计";
            stats[key + " 拟合 / 独立 / 留出线组"] = $"{training.Count} / {disjoint.Count} / {validation.Count}";
            if (training.Count > 0)
            {
                stats[key + " 组间 MAD (nT)"] = F(mad);
                stats[key + " 正负号一致率 (%)"] = F(agreement * 100);
                Stat(key + " 配对点", training.Sum(e => e.Count));
                Stat(key + " 有效统计段", training.Sum(e => e.Bins));
            }
            int independentHeld=0;
            if (holdout.Count != 0)
            {
                // Check the uncorrected holdout even in estimate-only mode. Its values
                // never enter the fit, stability gate or decision to apply a correction.
                var check = NonOverlapping(validation);
                independentHeld=HeadingLineSupport(key+" 留出",check);
                separateHoldouts += check.Count;
                Stat(key + " 留出不共享测段线组", check.Count);
                if (check.Count > 0)
                {
                    var (heldValue, heldMad) = Robust(check.Select(e => e.Value).ToArray());
                    stats[key + " 留出输入方向差 (nT)"] = F(heldValue);
                    if (check.Count > 1) stats[key + " 留出组间 MAD (nT)"] = F(heldMad);
                    if (!manual && disjoint.Count > 0 && double.IsFinite(estimate))
                        stats[key + " 留出减拟合方向差 (nT)"] = F(heldValue - estimate);
                    stats[key + " 留出依据"] = "按本步输入计算，不共享测段的各组取中位数。仅作内部核验。";
                }
            }
            bool stable = manual || (disjoint.Count >= required && mad <= maxMad && agreement >= 0.75
                && Abs(d) > Max(0.01, 1.4826 * mad));
            if (!stable)
            {
                stats[key + " 状态"] = disjoint.Count < required ? "独立线组不足，未改正" : "方向差不稳定或与零不可区分，未改正";
                foreach (var track in subset)
                    for (int j = track.Run.Start; j < track.Run.End; j++) flags[j] |= CleaningFlags.InsufficientSupport;
                continue;
            }
            if (!manual && distinctLines<required)
                stats[key+" 拟合线名复核"]="按已选测段顺序去除重复线名后不足最少组数";
            if (!manual && holdout.Count!=0 && independentHeld==0)
            {
                stats[key+" 留出复核"]="本组无独立留出对照";
                Warn("有满足拟合条件的分组缺少自身留出对照。其他设备或测日的留出结果不能代替本组。");
            }
            accepted++;
            double forward = options["reference"] switch { "固定正向" => 0, "固定反向" => -d, _ => -d / 2 };
            double reverse = options["reference"] switch { "固定正向" => d, "固定反向" => 0, _ => d / 2 };
            stats[key + " 状态"] = confirmed ? "已核实，未改正" : "仅估计";
            stats[key + " 限幅后正向 / 反向候选 (nT)"] = $"{F(Clamp(forward * gain, -limit, limit))} / {F(Clamp(reverse * gain, -limit, limit))}";
            if (!confirmed) continue;
            int priorCount = correctedRows;
            foreach (var track in subset)
            {
                double offset = track.Sign == 1 ? forward : reverse;
                for (int j = track.Run.Start; j < track.Run.End; j++)
                {
                    Check(j);
                    if (!Usable(j) || !Selected(j)) continue;
                    Add(j, Limit(j, offset), CleaningFlags.Heading, groupHeading: true);
                }
            }
            if (correctedRows > priorCount)
            {
                applied++;
                stats[key + " 状态"] = $"实际改正 {correctedRows - priorCount} 点";
            }
            Residuals(key + " 拟合", training, bin);
            Residuals(key + " 留出", validation, bin);
        }
        Stat("可用拟合线组", usable);
        Stat("独立拟合线组", independent);
        Stat("整组留出", holdouts);
        if (holdout.Count > 0) Stat("不共享测段的留出线组", separateHoldouts);
        Stat("满足条件的方向组", accepted);
        Stat("实际方向改正组", applied);
        if (accepted < groupCount) Warn("部分分组独立支持不足、差值离散或正负号不一致，保留原值。");
        if (holdout.Count > 0 && holdouts == 0) Warn("留出测线未形成完整独立对照，不能据此评价方向改正。");
        if (holdout.Count == 0 && method == "反向三线稳健估计")
            Warn("三线差仍可能含真实横向曲率，请检查同轨复测、弱异常峰谷和独立留出残差。");
    }

    private void Residuals(string label, List<Evidence> values, double bin)
    {
        if (values.Count == 0) return;
        List<double> before = [], after = [];
        int reversed = 0, worse = 0, affected = 0;
        foreach (var evidence in values)
        {
            if (Estimate(evidence.Match, bin, true) is not { } tested) continue;
            before.Add(Abs(evidence.Value));
            after.Add(Abs(tested.Value));
            if (tested.Adjusted) affected++;
            if (evidence.Value * tested.Value < -1e-8) reversed++;
            if (Abs(tested.Value) > Abs(evidence.Value) + 1e-8) worse++;
        }
        if (before.Count == 0) return;
        if (affected == 0)
        {
            stats[label + " 基线绝对残差中位数 (nT)"] = F(Median(before.ToArray()));
            stats[label + " 评价范围"] = "本步未改变这些对照的有效差值，仅报告基线。";
            return;
        }
        stats[label + " 差值受影响组 / 总组"] = $"{affected} / {before.Count}";
        stats[label + " 绝对残差中位数前 / 后 (nT)"] = $"{F(Median(before.ToArray()))} / {F(Median(after.ToArray()))}";
        stats[label + " 反号 / 变差组数"] = $"{reversed} / {worse}";
        if (reversed > 0 || worse > 0) Warn("有对照组改正后残差反号或增大，请检查过调、地质曲率和组间差异。");
    }
}
