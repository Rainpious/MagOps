using MagOps.Core.Analysis;

namespace MagOps.Reporting;

public sealed record DynamicNoiseImportOptions(string? MagneticColumn = null, string? LineColumn = null,
    bool ConfirmNt = false, int? Epsg = null, double? GradientLimitNtKm = null);

public sealed record DynamicNoiseImportExport(string Directory, string SourcePath, string SourceSha256,
    string MagneticColumn, string? LineColumn, int Records, int Lines, int ValidLines, QualityMetricResult Metric,
    double? EqualLineMeanNt, double? MinimumLineNt, double? MaximumLineNt, int? GradientEpsg,
    double? GradientLimitNtKm, string[] Warnings);

/// <summary>Reads an already segmented survey CSV in its stored record order.</summary>
public sealed class QualityDynamicNoiseImport
{
    public DynamicNoiseImportExport Run(string csv, string output, DynamicNoiseImportOptions options)
    {
        if (string.IsNullOrWhiteSpace(csv) || !Path.GetExtension(csv).Equals(".csv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择已分线的实飞 CSV。");
        if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException("请选择动态噪声成果目录。");
        if (options.GradientLimitNtKm is { } limit && (!double.IsFinite(limit) || limit <= 0))
            throw new ArgumentException("梯度阈值须为正有限数值（nT/km）。");
        bool gradient = options.GradientLimitNtKm is not null;
        int? epsg = gradient ? options.Epsg : null;
        if (gradient && (epsg is not { } code || !QualityHorizontalCoordinates.Supports(code)))
            throw new ArgumentException("梯度筛选须明确选择 EPSG:4326、3375 或 3168。");

        string path = Path.GetFullPath(csv);
        string hash = QualityCheckService.Hash(path);
        var table = new TextTableAnalysisService().Read(path);
        if (table.Rows.Count == 0) throw new InvalidDataException("实飞 CSV 没有数据记录。");
        string[] headers = table.Headers;
        var suggestions = QualityHeaderRecognition.Suggest(table).ToDictionary(item => item.Field);
        var warnings = new List<string>();
        int? Optional(string field, string role)
        {
            var candidate = suggestions[field];
            if (candidate.Candidates.Length > 1 && field is "timestamp" or "date" or "time")
            {
                if (candidate.Column == null) throw new InvalidDataException($"{role}有多列，无法确定采集间隔。请先核对字段，或在高级验算中明确映射。");
                warnings.Add($"{role}采用“{headers[candidate.Column.Value]}”，动态验算核对同义时间列。");
            }
            else if (field == "mother" && candidate.Candidates.Length > 1 &&
                     candidate.Candidates.All(i => MagOps.Infrastructure.Services.LegacySurveyLines.IsLegacy(headers[i])))
            {
                if (candidate.Column == null) throw new InvalidDataException(candidate.Note);
                warnings.Add(candidate.Note);
            }
            else if (candidate.Candidates.Length > 1) warnings.Add($"{role}有多个候选，未用于识别连续片段。{candidate.Note}。");
            return candidate.Column;
        }

        int magnetic = string.IsNullOrWhiteSpace(options.MagneticColumn)
            ? suggestions["mag"].Column ?? throw new InvalidDataException("请明确选择原始磁场列。" + suggestions["mag"].Note)
            : NamedColumn(headers, options.MagneticColumn);
        string magName = headers[magnetic];
        bool explicitNt = QualityHeaderRecognition.HasExplicitNtUnit(magName);
        if (!explicitNt && !options.ConfirmNt)
            throw new InvalidDataException($"“{magName}”表头未标注 nT，请核对磁通道和单位后确认。");
        if (!explicitNt) warnings.Add($"按本次输入设置采用“{magName}”作为 nT 磁场通道。");
        int? line = string.IsNullOrWhiteSpace(options.LineColumn) ? Optional("mother", "测线列") : NamedColumn(headers, options.LineColumn);
        if (line is null) warnings.Add("未映射测线身份，仅按可识别的连续片段计算全表值。");

        var columns = new QualityColumns(Magnetic: magnetic, Mother: line,
            Segment: Optional("segment", "采集段列"), Task: Optional("task", "任务列"),
            Source: Optional("source", "来源列"), SourceRecord: Optional("sourceRecord", "原记录号列"),
            RelativeSeconds: Optional("time", "相对秒列"), Timestamp: Optional("timestamp", "时间列"), Date: Optional("date", "日期列"));
        if (gradient)
        {
            if (epsg == 4326)
            {
                columns = columns with
                {
                    Longitude = CoordinateColumn(headers, "经度", "Longitude", "Lon", "Lng", "经度", "经度度", "X"),
                    Latitude = CoordinateColumn(headers, "纬度", "Latitude", "Lat", "纬度", "纬度度", "Y")
                };
            }
            else
            {
                columns = columns with
                {
                    Easting = CoordinateColumn(headers, "东坐标", "Easting", "X", "东坐标"),
                    Northing = CoordinateColumn(headers, "北坐标", "Northing", "Y", "北坐标")
                };
            }
        }

        var result = new QualityCheckService().Compute(new()
        {
            SourcePath = path, SourceSha256 = hash, Columns = columns, MagneticUnitNtConfirmed = true,
            Metrics = ["DYNAMIC"], Wgs84Confirmed = epsg == 4326, DynamicGradientEpsg = epsg,
            FilterGradient = gradient, GradientLimitNtKm = options.GradientLimitNtKm ?? 600
        });
        var metric = result.Metrics.Single();
        if (metric.Status == "BLOCKED") throw new InvalidDataException(metric.Note);
        result = result with { Warnings = [.. result.Warnings, .. warnings] };
        string directory = QualityCheckService.Export(result, output);
        var values = result.DynamicLines.Select(l => l.SvNt).ToArray();
        return new(directory, path, hash, magName, line is { } index ? headers[index] : null, table.Rows.Count,
            values.Length, values.Count(v => v.HasValue), metric, values.Average(), values.Min(), values.Max(),
            epsg, options.GradientLimitNtKm, result.Warnings);
    }

    private static int NamedColumn(string[] headers, string name) =>
        FindColumn(headers, name) ?? throw new InvalidDataException($"实飞 CSV 找不到“{name}”列。");

    private static int CoordinateColumn(string[] headers, string role, params string[] names)
    {
        foreach (string name in names)
            if (FindColumn(headers, name) is { } column) return column;
        throw new InvalidDataException($"梯度筛选缺少{role}列。");
    }

    private static int? FindColumn(string[] headers, string name)
    {
        var matches = Enumerable.Range(0, headers.Length)
            .Where(i => headers[i].Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidDataException($"实飞 CSV 的“{name}”列重名，请区分后导入。")
        };
    }
}
