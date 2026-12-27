using System.Globalization;
using MagOps.Core.Analysis;
using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

public sealed record QualityTimeEvidence(double?[] Seconds, CadenceEvidence Cadence, string Mode);

public static class QualityTimeReader
{
    public static string SegmentKey(string[] row, int width, QualityColumns columns)
    {
        if (row.Length != width) return "";
        string Cell(int? c) => c is { } i && i >= 0 && i < width ? row[i].Trim() : "";
        string segment = columns.Segment is null ? "FILE" : Cell(columns.Segment);
        if (segment.Length == 0) return "";
        if (columns.Task is null) return segment;
        string task = Cell(columns.Task);
        // Length prefix prevents two different task/Pass combinations sharing a key.
        return task.Length == 0 ? "" : task.Length + ":" + task + "/" + segment;
    }
    internal static readonly string[] UtcDates = ["dateutc", "utcdate", "utcdata"];
    internal static readonly string[] UtcTimes = ["timestamputc", "datetimeutc", "timeutc", "utctime", "utc"];

    private static DateTimeOffset? Clock(string date, string clock, bool utc)
    {
        if (utc)
        {
            int split = clock.IndexOfAny(['T', ' ']);
            if (split > 0) (date, clock) = (clock[..split], clock[(split + 1)..]);
            if (date.Length == 0 || clock.Length < 6 ||
                clock.Contains(':') && clock.IndexOf(':') == clock.LastIndexOf(':')) return null;
            try { return FormalSurveyColumns.ParseUtc(date, clock, 0); }
            catch (InvalidDataException) { return null; }
        }
        // A generic date/time can establish elapsed time, never a confirmed UTC day.
        bool Parse(string value, out DateTimeOffset stamp) => DateTimeOffset.TryParseExact(value,
            ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy/MM/dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK",
                "yyyy/MM/dd HH:mm:ss.FFFFFFFK", "yyyyMMdd'T'HHmmss.FFFFFFF"], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out stamp);
        return Parse(clock, out var time) || date.Length > 0 && Parse(date + "T" + clock, out time) ? time : null;
    }

    private static double? Seconds(string value) => double.TryParse(value, NumberStyles.Float,
        CultureInfo.InvariantCulture, out double seconds) && double.IsFinite(seconds) ? seconds : null;

    public static QualityTimeEvidence Read(TextTable table, QualityColumns columns, int first = 1, int? last = null)
    {
        string Cell(string[] row, int? col) => row.Length == table.Headers.Length && col is { } i && i >= 0 && i < row.Length ? row[i].Trim() : "";
        var rows = table.Rows.Skip(first - 1).Take((last ?? table.Rows.Count) - first + 1).ToArray();
        bool utc = columns.Timestamp is int t && t >= 0 && t < table.Headers.Length &&
            UtcTimes.Contains(QualityHeaderRecognition.Normalize(table.Headers[t]));
        double? Parse(string[] row)
        {
            if (columns.RelativeSeconds != null) return Seconds(Cell(row, columns.RelativeSeconds));
            if (columns.Timestamp == null) return null;
            string date = Cell(row, columns.Date), text = Cell(row, columns.Timestamp);
            var time = Clock(date, text, false) ?? (utc ? Clock(date, text, true) : null);
            return time == null ? null : (time.Value - DateTimeOffset.UnixEpoch).TotalSeconds;
        }
        var seconds = rows.Select(Parse).ToArray();
        var segments = rows.Select(r => SegmentKey(r, table.Headers.Length, columns)).ToArray();
        return new(seconds, SamplingCadence.Analyze(seconds, segments), columns.RelativeSeconds is not null ? "相对秒" : columns.Timestamp is not null ? "完整日期时刻（只用于间隔，不认定原始时区）" : "无可用时间列");
    }

    // Only DYNAMIC calls this after column-bound validation. Preview and other
    // metrics can still report unavailable time evidence without aborting a run.
    internal static void CheckDynamic(TextTable table, QualityCheckRequest request, QualityTimeEvidence evidence)
    {
        var c = request.Columns;
        if (c.Timestamp == null && c.RelativeSeconds == null) return;
        var names = table.Headers.Select(QualityHeaderRecognition.Normalize).ToArray();
        int[] Include(int? selected, string[] aliases) => Enumerable.Range(0, names.Length)
            .Where(i => i == selected || aliases.Contains(names[i])).ToArray();
        var dates = Include(c.Date, UtcDates);
        var clocks = Include(c.Timestamp, [.. UtcTimes, "timestamp", "datetime", "时间戳"])
            .OrderBy(i => c.Timestamp == i ? 0 : 1).ToArray();
        var relative = Include(c.RelativeSeconds, QualityHeaderRecognition.RelativeNames);
        if (relative.Intersect(clocks).Any() || relative.Intersect(dates).Any() || dates.Intersect(clocks).Any())
            throw new InvalidDataException("相对秒、日期和时刻不能映射为同一列。");

        string[]? previous = null;
        DateTimeOffset? lastClock = null;
        double[] lastSeconds = new double[relative.Length];
        for (int k = 0; k < evidence.Seconds.Length; k++)
        {
            int number = request.FirstRecord + k;
            var row = table.Rows[number - 1];
            if (row.Length != table.Headers.Length) { previous = null; continue; }
            InvalidDataException Error(string reason) => new($"第 {number} 条数据的{reason}。请核对时间映射和原始记录。");
            if (evidence.Seconds[k] == null)
                throw Error("所选时间无效，不能自动按行序跨越缺口");
            string date = c.Date is int d ? row[d].Trim() : dates.Length > 0 ? row[dates[0]].Trim() : "";
            DateTimeOffset? stamp = null;
            foreach (int i in clocks)
            {
                var value = Clock(date, row[i].Trim(), UtcTimes.Contains(names[i]));
                if (value == null) throw Error($"时刻列“{table.Headers[i]}”无效或 UTC 偏移冲突");
                if (stamp != null && stamp != value) throw Error("同义时刻列冲突");
                stamp = value;
                if (dates.Length == 0 && UtcTimes.Contains(names[i]) && date.Length == 0)
                    date = stamp.Value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            if (stamp.HasValue)
            {
                foreach (int i in dates)
                    if (UtcDates.Contains(names[i]) && Clock(row[i].Trim(), "00:00:00", true)?.UtcDateTime.Date != stamp.Value.UtcDateTime.Date)
                        throw Error($"日期列“{table.Headers[i]}”与 UTC 时刻冲突");
            }

            bool adjacent = previous != null &&
                (c.Segment == null || previous[c.Segment.Value].Trim() == row[c.Segment.Value].Trim()) &&
                (c.Task == null || previous[c.Task.Value].Trim() == row[c.Task.Value].Trim()) &&
                (c.Mother == null || previous[c.Mother.Value].Trim() == row[c.Mother.Value].Trim()) &&
                (c.Source == null || previous[c.Source.Value].Trim() == row[c.Source.Value].Trim());
            double? delta = stamp != null && lastClock != null ? (stamp.Value - lastClock.Value).TotalSeconds : null;
            for (int i = 0; i < relative.Length; i++)
            {
                double value = Seconds(row[relative[i]]) ?? throw Error($"相对秒列“{table.Headers[relative[i]]}”无效");
                double step = value - lastSeconds[i];
                if (adjacent && delta.HasValue && Math.Abs(delta.Value - step) > 1e-6)
                    throw Error("相对秒与其他时间列的相邻间隔冲突");
                delta ??= step;
                lastSeconds[i] = value;
            }
            previous = row;
            lastClock = stamp;
        }
    }
}
