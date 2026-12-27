using System.Text;

namespace MagOps.Infrastructure.Services;

/// <summary>Flags to inspect in the exported observations. No change to acceptance or coordinates.</summary>
public sealed record PositionReview(string Reason, string File, string Line, int Pass, int Interval,
    int FirstRecord, int LastRecord, int FirstCsvRow, int LastCsvRow,
    DateTimeOffset Start, DateTimeOffset End, int? MinSatellites, double? MinHeight, double? MaxHeight)
{
    public const string LowSatellites = "LOW_SATELLITES";
    public const string SameLocation = "SAME_LOCATION";

    public static IReadOnlyList<PositionReview> Inspect(
        IReadOnlyList<(UavMagCanonicalSample Sample, MagneticSegmentAssignment? Assignment)> points)
    {
        var results = new List<PositionReview>();
        Scan(LowSatellites);
        Scan(SameLocation);
        return results;

        void Scan(string reason)
        {
            int start = 0;
            while (start < points.Count)
            {
                var (first, assignment) = points[start];
                bool low = reason == LowSatellites;
                if (assignment is not { LinePass: int pass, ValidInterval: int interval } id ||
                    (low ? first.Satellites is not (>= 0 and < 4) :
                     first.Longitude is not (>= -180 and <= 180) || first.Latitude is not (>= -90 and <= 90)))
                {
                    start++;
                    continue;
                }
                int next = start+1;
                var last = first;
                int? minSat = first.Satellites;
                double? min = first.AltitudeM, max = min;
                while (next < points.Count)
                {
                    var (row, segment) = points[next];
                    if (segment is not {} current || current.LineTaskId != id.LineTaskId ||
                        current.LineName != id.LineName || current.LinePass != pass || current.ValidInterval != interval ||
                        row.SourceFile != first.SourceFile || row.SourceRecord != last.SourceRecord+1 ||
                        (row.TimestampUtc-last.TimestampUtc).TotalSeconds is < 0 or > 2 ||
                        (low ? row.Satellites is not (>= 0 and < 4) :
                         row.Longitude != first.Longitude || row.Latitude != first.Latitude))
                        break;
                    if (row.Satellites is int n && (minSat == null || n < minSat)) minSat = n;
                    if (row.AltitudeM is double h && double.IsFinite(h))
                    {
                        min = Math.Min(min ?? h,h);
                        max = Math.Max(max ?? h,h);
                    }
                    last = row;
                    next++;
                }
                if (low || (last.TimestampUtc-first.TimestampUtc).TotalSeconds > 5)
                    results.Add(new(reason,Path.GetFileName(first.SourceFile),id.LineName,pass,interval,
                        first.SourceRecord,last.SourceRecord,start+2,next+1,first.TimestampUtc,last.TimestampUtc,minSat,min,max));
                start = next;
            }
        }
    }

    internal static void AppendQc(StringBuilder sb, MagneticPreLevelProcessingSummary summary)
    {
        if (summary.PositionReviews.Count == 0) return;
        static string Cell(string text) => System.Net.WebUtility.HtmlEncode(text).Replace("|","&#124;").ReplaceLineEndings(" ");
        sb.AppendLine("## 处理表定位复核").AppendLine().AppendLine(summary.PositionNotice).AppendLine()
            .AppendLine("LOW_SATELLITES 为卫星数记录 0–3，空白不计。SAME_LOCATION 为经纬度完全相同且首尾记录时标相差超过 5 秒。按同文件、同测线趟次、同数值区间和连续源号检查，遇时间倒退或相邻时差大于 2 秒分开。两类可重叠。")
            .AppendLine("下表只列已输出点。时标跨度按原始记录计算，不能据此区分悬停、定位冻结或设备写入异常。请对照飞控日志。未据此改值或删除。CSV 行号含表头。").AppendLine()
            .AppendLine("|特征|原件|测线|趟次|区间|源号|CSV 行|开始 UTC|结束 UTC|卫星数最低|高度最低 m|高度最高 m|")
            .AppendLine("|---|---|---|---:|---:|---|---|---|---|---:|---:|---:|");
        foreach (var r in summary.PositionReviews)
            sb.AppendLine(FormattableString.Invariant($"|{r.Reason}|{Cell(r.File)}|{Cell(r.Line)}|{r.Pass}|{r.Interval}|{r.FirstRecord}–{r.LastRecord}|{r.FirstCsvRow}–{r.LastCsvRow}|{r.Start.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff}|{r.End.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff}|{r.MinSatellites}|{r.MinHeight:0.###}|{r.MaxHeight:0.###}|"));
        sb.AppendLine();
    }
}
