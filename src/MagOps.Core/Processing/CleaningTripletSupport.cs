using static System.Math;

namespace MagOps.Core.Processing;

internal sealed partial class CleaningRun
{
    // These are observations on the original comparison support, before bin rejection,
    // including validation candidates. No new gate is applied to a match or a correction.
    private int leftKnown, rightKnown, leftHigherGap, rightHigherGap, bothKnown, eitherHigherGap, bothHigherGap;
    private int datesKnown, crossDate;
    private double largestSideGap;

    private void RecordTripletHeights(double centre, double left, double right)
    {
        if (!double.IsFinite(centre)) return;
        double dl = Abs(left - centre), dr = Abs(right - centre);
        bool l = double.IsFinite(dl), r = double.IsFinite(dr);
        if (l)
        {
            leftKnown++;
            if (dl > maxHeight) leftHigherGap++;
            largestSideGap = Max(largestSideGap, dl);
        }
        if (r)
        {
            rightKnown++;
            if (dr > maxHeight) rightHigherGap++;
            largestSideGap = Max(largestSideGap, dr);
        }
        if (!l || !r) return;
        bothKnown++;
        if (dl > maxHeight || dr > maxHeight) eitherHigherGap++;
        if (dl > maxHeight && dr > maxHeight) bothHigherGap++;
    }

    private void RecordTripletDates(Track middle, Track left, Track right, int count)
    {
        // Connected already breaks on a change in Day. Compare source dates once per
        // triplet, without inferring a flight, time zone or date for any missing record.
        if (CleaningTriplet.CompareDates(src[middle.Run.Start].Day, src[left.Run.Start].Day,
            src[right.Run.Start].Day) is not bool different) return;
        datesKnown += count;
        if (different) crossDate += count;
    }

    private void ReportTripletSupport()
    {
        stats["三线对照范围"] = "按本步输入的有效横断面对照点统计，含留出和后续未入选的对照点。";
        stats["三线高差口径"] = "高差限制与平均绝对高差按中线和两侧横向插值高程的绝对差计算。左右按指定正向区分，单侧绝对高差仅供对照。";
        stats["三线高差限制 (m)"] = maxHeight.ToString("R", Invariant);
        Stat("三线对照点", supportCount);
        stats["三线左侧高差大于限值 / 左侧可核点"] = $"{leftHigherGap} / {leftKnown}";
        stats["三线右侧高差大于限值 / 右侧可核点"] = $"{rightHigherGap} / {rightKnown}";
        stats["三线至少一侧高差大于限值 / 双侧可核点"] = $"{eitherHigherGap} / {bothKnown}";
        stats["三线两侧高差均大于限值 / 双侧可核点"] = $"{bothHigherGap} / {bothKnown}";
        Stat("三线高程不全点", supportCount - bothKnown);
        if (leftKnown > 0 || rightKnown > 0) stats["三线最大单侧绝对高差 (m)"] = F(largestSideGap);
        stats["三线跨日 / 三线日期可核点"] = $"{crossDate} / {datesKnown}";
        Stat("三线日期缺失或无法识别点", supportCount - datesKnown);
        if (eitherHigherGap > 0)
            Warn("三线插值高差符合限制，部分单侧高差仍大于同一限值。请复核两侧高程、基准和地形。");
        if (crossDate > 0)
            Warn("三线对照中有跨测日的记录，请核对架次、设备和日变基准。日期按源表比较，未换算时区。");
        if (datesKnown < supportCount)
            Warn("部分三线对照的测日缺失或无法识别，未计入跨日统计。");
    }
}
