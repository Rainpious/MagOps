using System.Globalization;
using System.Text;
using MagOps.Core.Diurnal;

namespace MagOps.Infrastructure.Services;

/// <summary>Describe observed gaps only. Do not bridge UTC days or base sessions.</summary>
internal static class DiurnalMidnightReview
{
    internal static void Append(StringBuilder text, FieldMagFolderAnalysis analysis, DiurnalCorrectionResult correction)
    {
        if (correction.Days.Count < 2 || correction.UncorrectedCount == 0) return;
        var days = DiurnalBaseValidityGate.Accepted(analysis.BaseSamples)
            .GroupBy(x=>x.TimestampUtc.UtcDateTime.Date).ToDictionary(g=>g.Key, g=>(First:g.First(),Last:g.Last()));
        var missing = correction.Samples.Where(x=>x.Mode==DiurnalCorrectionMode.Uncorrected &&
            (x.QualityFlags.Contains("NO_BASE_AFTER") || x.QualityFlags.Contains("NO_BASE_BEFORE")))
            .ToLookup(x=>x.TimestampUtc.UtcDateTime.Date);
        bool started=false;
        foreach (var (date, pair) in days.OrderBy(x=>x.Key))
        {
            if (date == DateTime.MaxValue.Date || !days.TryGetValue(date.AddDays(1),out var next)) continue;
            var left=pair.Last;
            var right=next.First;
            var rows=missing[date].Concat(missing[date.AddDays(1)])
                .Where(x=>x.TimestampUtc>left.TimestampUtc && x.TimestampUtc<right.TimestampUtc)
                .GroupBy(x=>(x.RoverSourceFile,Reason:x.QualityFlags.Contains("NO_BASE_AFTER")?"NO_BASE_AFTER":"NO_BASE_BEFORE"));
            foreach (var group in rows)
            {
                if (!started)
                {
                    text.AppendLine().AppendLine("## UTC 午夜两侧未改正记录").AppendLine()
                        .AppendLine("仅列相邻 UTC 日有效基站端点之间缺少同日插值端点的机载记录。按来源统计，未按测线筛选。保留原始观测，未跨日插值。");
                    started=true;
                }
                string session=string.IsNullOrEmpty(left.SessionStableId) || string.IsNullOrEmpty(right.SessionStableId)
                    ? "会话待核" : left.SessionStableId==right.SessionStableId ? "同一会话" : "不同会话";
                static string Stamp(DateTimeOffset t)=>t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF",CultureInfo.InvariantCulture);
                static string Source(string path,int row)=>Path.GetFileName(path).Replace('`','′')+" #"+row;
                var first=group.MinBy(x=>x.TimestampUtc)!;
                var last=group.MaxBy(x=>x.TimestampUtc)!;
                text.AppendLine().AppendLine($"- 机载 `{Source(group.Key.RoverSourceFile,first.RoverSourceRow)}` 至 `#{last.RoverSourceRow}`，{Stamp(first.TimestampUtc)} 至 {Stamp(last.TimestampUtc)} UTC，共 {group.Count()} 条未改正，`{group.Key.Reason}`。")
                    .AppendLine($"  基站前端点 `{Source(left.SourceFile,left.SourceRecord)}` {Stamp(left.TimestampUtc)} UTC，后端点 `{Source(right.SourceFile,right.SourceRecord)}` {Stamp(right.TimestampUtc)} UTC，{session}。");
            }
        }
    }
}
