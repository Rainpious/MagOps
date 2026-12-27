using System.Globalization;

namespace MagOps.Infrastructure.Services;

/// <summary>
/// 读取已确认正式测线 CSV 的 UTC 和原始磁场。每份表单独建立实例，逐行核对同义列。
/// 设备时间换算和测线归属应在上游确认，不能从日期分布、列顺序或场值推断。
/// </summary>
public sealed class FormalSurveyColumns
{
    private readonly string[] header;
    private readonly Dictionary<string, int> columns = new(StringComparer.OrdinalIgnoreCase);
    private readonly SurveyMagneticColumns magnetic;
    private readonly int[] dates, clocks;
    private readonly int raw, timestamp, line, pass, task;

    public string DateColumn => header[dates[0]];
    public string TimeColumn => header[clocks[0]];
    public string? RawMagneticColumn => raw < 0 ? null : header[raw];

    public FormalSurveyColumns(string[] names)
    {
        header = names.Select(name => name.Trim().Trim('\uFEFF').Trim()).ToArray();
        for (int i = 0; i < header.Length; i++)
            if (!columns.TryAdd(header[i], i))
                throw new InvalidDataException($"处理用 CSV 表头重复：{header[i]}（第 {columns[header[i]] + 1}、{i + 1} 列）。");
        foreach (string key in new[] { "LineName", "LinePass", "LineTaskId", "Longitude", "Latitude", "AltitudeM" })
            if (!columns.ContainsKey(key)) throw new InvalidDataException($"不是受支持的处理用 CSV，缺少字段：{key}");

        line = columns["LineName"];
        pass = columns["LinePass"];
        task = columns["LineTaskId"];

        // Keep the shared order of precedence. Date/Time and 日期/时间 without
        // UTC labels do not establish a timezone for formal observations.
        int[] ExplicitUtc(string[] aliases) => aliases
            .Where(a => a.Contains("UTC", StringComparison.OrdinalIgnoreCase) && columns.ContainsKey(a))
            .Select(a => columns[a]).ToArray();
        dates = ExplicitUtc(SurveyTableChannels.Date);
        clocks = ExplicitUtc(SurveyTableChannels.Time);
        if (dates.Length == 0 || clocks.Length == 0)
            throw new InvalidDataException("正式测线 CSV 需要明确的 UTC 日期和时间列（DateUtc、TimeUtc 或 UTCDate/UTCData、UTCTime）。请先核实并换算源时区。");
        timestamp = columns.GetValueOrDefault("TimestampUtc", -1);
        magnetic = new SurveyMagneticColumns(header);
        raw = SurveyTableChannels.Find(magnetic.Names, SurveyMagneticColumns.Raw);
    }

    public int IndexOf(string column) => columns.GetValueOrDefault(column, -1);

    public (DateTimeOffset TimeUtc, double? RawMagNt) Read(string[] row, long rowNumber)
    {
        magnetic.Check(row, rowNumber);
        if (string.IsNullOrWhiteSpace(row[line]) || string.IsNullOrWhiteSpace(row[pass]) || string.IsNullOrWhiteSpace(row[task]))
            throw new InvalidDataException($"CSV 第 {rowNumber} 行缺少测线/任务/Pass 身份。");
        var date = row[dates[0]];
        var clock = row[clocks[0]];
        var utc = ParseUtc(date, clock, rowNumber);
        for (int i = 1; i < dates.Length; i++)
            if (ParseUtc(row[dates[i]], clock, rowNumber) != utc)
                throw new InvalidDataException($"CSV 第 {rowNumber} 行 {DateColumn} 与 {header[dates[i]]} 日期冲突。");
        for (int i = 1; i < clocks.Length; i++)
            if (ParseUtc(date, row[clocks[i]], rowNumber) != utc)
                throw new InvalidDataException($"CSV 第 {rowNumber} 行 {TimeColumn} 与 {header[clocks[i]]} 时间冲突。");
        if (timestamp >= 0)
        {
            string stamp = row[timestamp].Trim();
            int at = stamp.IndexOfAny(['T', ' ']);
            if (at < 1 || ParseUtc(stamp[..at], stamp[(at + 1)..], rowNumber) != utc)
                throw new InvalidDataException($"CSV 第 {rowNumber} 行 TimestampUtc 与 {DateColumn}、{TimeColumn} 冲突。");
        }

        double? value = raw >= 0 && double.TryParse(row[raw], NumberStyles.Float, CultureInfo.InvariantCulture,
            out double number) && double.IsFinite(number) ? number : null;
        return (utc, value);
    }

    public static DateTimeOffset ParseUtc(string date, string time, long rowNumber)
    {
        // A non-zero offset contradicts a UTC-labelled clock. Never adjust a
        // conflicting clock across a day boundary or add seconds by inference.
        string clock = time.Trim();
        if (clock.EndsWith('Z')) clock = clock[..^1];
        else if (clock.EndsWith("+00:00", StringComparison.Ordinal)) clock = clock[..^6];
        else if (clock.EndsWith("+0000", StringComparison.Ordinal)) clock = clock[..^5];

        int dot = clock.IndexOf('.');
        int whole = dot < 0 ? clock.Length : dot;
        try
        {
            if (clock.Contains('+') || clock.Contains('-') || (dot >= 0 && clock.Length - dot is < 2 or > 8) ||
                (!clock.Contains(':') && whole != 6))
                throw new FormatException();
            return IntermediateCsvSegmentationService.ParseSourceTime(date, clock);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException($"CSV 第 {rowNumber} 行 UTC 日期或时间无效。请填写完整日期和时分秒，最多 7 位小数秒；UTC 列不能带非零时区偏移。", ex);
        }
    }
}
