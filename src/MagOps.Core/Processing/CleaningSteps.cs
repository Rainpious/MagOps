using static System.Math;

namespace MagOps.Core.Processing;

internal sealed partial class CleaningRun
{
    private void Steps()
    {
        int half = HalfWindow(), maxWidth = Integer("maxWidth", 1, 100_000);
        double threshold = Positive("thresholdNt");
        string action = options["action"];
        int pairs = 0, doubtful = 0;
        foreach (var r in segments)
        {
            cancel.ThrowIfCancellationRequested();
            if (hasExplicitSegment && !(r.Start <= from && to <= r.End)) continue;
            int start = hasExplicitSegment ? from : r.Start + 1;
            int end = hasExplicitSegment ? from + 1 : r.End;
            for (int i = start; i < end; i++)
            {
                Check(i);
                if (i <= r.Start || !Editable(i) || !Reliable(i - 1, false)) continue;
                double enter = src[i].Field - src[i - 1].Field;
                if (Abs(enter) < threshold) continue;
                int last = i;
                // Stop at the first discontinuity. Never pair across a second jump or a masked gap.
                while (last < r.End - 1 && last - i + 1 <= maxWidth && Editable(last) && Reliable(last + 1, false)
                    && Abs(src[last].Field - src[last + 1].Field) < threshold)
                {
                    Check(last);
                    last++;
                }
                if (last + half >= r.End || i - half < r.Start || last - i + 1 > maxWidth || !Editable(last) ||
                    (hasExplicitSegment ? last != to - 1 : last == i) ||
                    !IsPlateau(i, last, half, threshold, enter, out double leave))
                {
                    flags[i] |= CleaningFlags.Step | CleaningFlags.InsufficientSupport;
                    doubtful++;
                    continue;
                }

                pairs++;
                for (int j = i; j <= last; j++)
                {
                    flags[j] |= CleaningFlags.Step;
                    switch (action)
                    {
                        case "屏蔽": Mask(j); break;
                        case "常量平移": Add(j, -(enter + leave) / 2, CleaningFlags.Step); break;
                        case "线性调整":
                            double fraction = i == last ? 0.5 : (double)(j - i) / (last - i);
                            Add(j, -((1 - fraction) * enter + fraction * leave), CleaningFlags.Step);
                            break;
                    }
                }
                if (action == "样条插补")
                {
                    if (Bounded(i, last)) Interpolate(i, last, false, true);
                    else Warn("候选段时间或空间跨度超限，未做样条插补。");
                }
                i = last + 1;
            }
        }
        Stat("双端阶跃段", pairs);
        Stat("单边或约束不足跳变", doubtful);
        if (hasExplicitSegment && pairs == 0) Warn("指定段未通过双端阶跃核对。无可靠外部约束时保留原值。");
        if (doubtful > 0) Warn("存在单边跳变或不稳定背景，未跨断段或移动整条测线。");
        if (pairs > 0) Warn("阶跃候选仍可能包含地质边界，请对照同向复测和邻线后再采用。");
    }

    private bool IsPlateau(int first, int last, int half, double threshold, double enter, out double leave)
    {
        leave = src[last].Field - src[last + 1].Field;
        if (!double.IsFinite(leave) || Abs(leave) < threshold || Sign(enter) != Sign(leave) ||
            Abs(enter - leave) > threshold / 2 ||
            !Shoulders(first, last, half, false, threshold, 6, out double baseline, out double required)) return false;
        for (int j = first; j <= last; j++)
            if (!Editable(j) || Sign(enter) * (src[j].Field - baseline) < required) return false;
        return true;
    }
}
