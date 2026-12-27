namespace MagOps.Reporting;

public sealed record QualityHeaderSuggestion(string Field, int? Column, int[] Candidates, string Note);

/// <summary>Names suggest fields; explicit nT suffixes describe units, never continuity or datum.</summary>
public static class QualityHeaderRecognition
{
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["mag"] = ["RawMagNt", "MagNt", "Mag", "Magnetic", "磁场", "磁场值", "原始磁场", "原始磁场nT", "磁场nT", "原始磁通道", "磁总场", "总磁场", "T"],
        ["segment"] = ["LinePass", "Pass", "Segment", "SegmentId", "LegId", "采集段", "采集段号", "航段号", "段号"],
        ["time"] = ["RelativeSeconds", "ElapsedSeconds", "Seconds", "TimeSeconds", "相对时间秒", "相对秒", "相对时间", "经过秒数"],
        ["timestamp"] = ["UTCTime", "Timestamp", "TimestampUtc", "DateTime", "DateTimeUtc", "Utc", "TimeUtc", "日期时间", "时间戳", "采集时间", "时刻", "时间"],
        ["date"] = ["DateUtc", "UTCDate", "UTCData", "Date", "日期", "采集日期"],
        ["mother"] = ["MotherId", "MotherLineId", "MotherLine", "LineName", "Line", "L", "LineNo", "测线", "测线号", "母测线", "母线号"],
        ["task"] = ["LineTaskId", "TaskId", "MissionId", "任务ID", "架次ID", "采集任务"],
        ["source"] = ["SourceFile", "SourcePath", "RawSourceFile", "SourceId", "来源文件", "原始文件", "来源标识"],
        ["sourceRecord"] = ["SourceRecord", "SourceRow", "RawRecordIndex", "原始行号", "源记录号", "原始记录号"],
        ["lon"] = ["Longitude", "Lon", "Lng", "经度", "经度度"],
        ["lat"] = ["Latitude", "Lat", "纬度", "纬度度"],
        ["alt"] = ["AltitudeM", "Altitude", "ElevationM", "Elevation", "海拔", "海拔高度", "高程", "高程米", "实测高程", "实测高程米", "飞行海拔"]
    };

    internal static string Normalize(string text) => new(text.Trim().TrimStart('\uFEFF')
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    internal static readonly string[] RelativeNames = Aliases["time"].Select(Normalize).ToArray();

    public static bool HasExplicitNtUnit(string header) => QualityDynamicInput.Describe(header).ExplicitNt;

    public static QualityHeaderSuggestion[] Suggest(MagOps.Core.Analysis.TextTable table)
    {
        var result = Suggest(table.Headers);
        int index = Array.FindIndex(result, s => s.Field == "mother");
        var lines = result[index];
        if (lines.Candidates.Length > 1 && lines.Candidates.All(i =>
            MagOps.Infrastructure.Services.LegacySurveyLines.IsLegacy(table.Headers[i])))
        {
            try
            {
                int col = MagOps.Infrastructure.Services.LegacySurveyLines.Resolve(table);
                result[index] = lines with { Column = col,
                    Note = $"已逐行核对旧表线号，采用第 {col+1} 列 {table.Headers[col]}。请确认测线身份。" };
            }
            catch (InvalidDataException e) { result[index] = lines with { Note = e.Message }; }
        }
        return result;
    }

    public static QualityHeaderSuggestion[] Suggest(IReadOnlyList<string> headers)
    {
        string[] normalized = headers.Select(Normalize).ToArray();
        var channels = headers.Select(QualityDynamicInput.Describe).ToArray();
        bool legacyLeg = new[] { "linetaskid", "linepass", "record", "sourceleg" }
            .All(key => normalized.Count(n => n == key) == 1);
        return Aliases.Select(pair =>
        {
            var names = pair.Value.Select(Normalize).ToHashSet();
            int[] candidates = Enumerable.Range(0, headers.Count).Where(i => names.Contains(normalized[i])).ToArray();
            if (pair.Key == "mag")
            {
                int[] raw = Enumerable.Range(0, headers.Count).Where(i => !channels[i].Derived &&
                    (channels[i].Raw || channels[i].Probe)).ToArray();
                if (raw.Length > 0) candidates = raw;
                if (candidates.Length == 1 && channels[candidates[0]].WrongUnit)
                    return new QualityHeaderSuggestion("mag", null, candidates, "原始磁场列未确认使用 nT，请核实并换算单位。");
                if (candidates.Length == 1 && channels[candidates[0]].Probe)
                    return new QualityHeaderSuggestion("mag", null, candidates, "含探头或自定义后缀，请手动核实原始磁场列。");
            }
            // Only the paired, explicitly segmented legacy export identifies
            // Record as a source index. Never infer this from a generic Record.
            if (legacyLeg && candidates.Length == 0 && pair.Key is "source" or "sourceRecord")
                candidates = [Array.IndexOf(normalized, pair.Key == "source" ? "sourceleg" : "record")];

            if (candidates.Length > 1 && pair.Key is "timestamp" or "date" or "time")
            {
                string[] priority = pair.Key switch
                {
                    "date" => QualityTimeReader.UtcDates,
                    "time" => RelativeNames,
                    _ => QualityTimeReader.UtcTimes
                };
                foreach (string key in priority)
                {
                    int column = Array.IndexOf(normalized, key);
                    if (column >= 0)
                        return new QualityHeaderSuggestion(pair.Key, column, candidates, "动态验算时核对同义时间列。");
                }
            }
            return new QualityHeaderSuggestion(pair.Key, candidates.Length == 1 ? candidates[0] : null, candidates,
                candidates.Length switch
                {
                    1 => "已按表头识别，仍需核对含义和单位",
                    > 1 => "多个候选，请手动选择：" + string.Join("、", candidates.Select(i => $"{i + 1}. {headers[i]}")),
                    _ => "未识别，请按需手动选择"
                });
        }).ToArray();
    }
}
