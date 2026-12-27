using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;
using static MagOps.Reporting.ReportCsvField;

namespace MagOps.Reporting;

// Each row is an observed intersection supplied by the operator. No design geometry,
// nearest-neighbour matching or interpolation is performed by the report.
public sealed record ReportCrossingPoint(string Main, string Tie, string Id, long CsvRow,
    double X, double Y, double MainNt, double TieNt, bool Included, string Reason)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public double DifferenceNt => TieNt - MainNt;
    internal CheckLineObservation Observation() => new(X, Y, MainNt, TieNt);
}

public sealed record CrossingStats(int Total, int Used, double? RmsNt, double? MinimumNt, double? MaximumNt)
{
    public int Removed => Total - Used;

    internal static CrossingStats From(IEnumerable<ReportCrossingPoint> points)
    {
        int count = 0;
        var used = new List<CheckLineObservation>();
        foreach (var p in points)
        {
            count++;
            if (p.Included) used.Add(p.Observation());
        }
        double? rms = CheckLineAccuracyService.Summary(used, null).RmsDifferenceNt;
        if (rms is { } value && !double.IsFinite(value))
            throw new InvalidDataException("交点差值超出可计算范围，请核对磁场单位。");
        return new(count, used.Count, rms, used.Count == 0 ? null : used.Min(p => p.DifferenceNt),
            used.Count == 0 ? null : used.Max(p => p.DifferenceNt));
    }
}

public sealed partial class BasicCrossingBatch
{
    internal const string Detail = "联络线交点明细", Result = "联络线交点验算", Identity = " · 身份";
    internal static bool IsSource(BasicEvidence item) =>
        item.Role is Detail or Result or Detail + Identity or Result + Identity;
    private readonly List<BasicEvidence> files = [];
    public ReportCrossingSelection Selection { get; }

    private static readonly ReportCsvName[] ProjectNames =
    [
        new(MainId, "主测线号", "主测线", "原测线号", "MainLineId", "SurveyLine"),
        new(TieId, "联络线号", "联络线", "切割线号", "TieLineId", "TieLine"),
        new(CheckId, "交点编号", "交叉点编号", "交点ID", "CrossingId"),
        new(EastingM, "东坐标（m）", "东距_m", "E_m"),
        new(NorthingM, "北坐标（m）", "北距_m", "N_m"),
        new(OriginalNt, "主测磁值（nT）", "主测值_nT", "主测磁场_nT", "MainNt"),
        new(TieNt, "联络磁值（nT）", "联络值_nT", "切割线磁值_nT", "联络磁场_nT", "TieMagNt"),
        new(DifferenceNt, "差值（nT）", "联络减主测_nT", "DeltaNt"),
        new(Channel, "磁通道", "通道", "FieldChannel"),
        new(ProcessingVersion, "处理版本", "改正版本", "ProcessingBatch"),
        new(CoordinateBasis, "坐标系", "投影坐标系", "CRS"),
        new(Include, "是否采用", "是否参与计算", "参加计算", "Included", "Use"),
        new(Reason, "剔除原因", "剔除理由", "ExclusionReason", "ExcludeReason")
    ];

    // The legacy writer emits X/Y. Preserve those axis names without interpreting
    // them as easting/northing or inferring a projection from numerical ranges.
    private static readonly ReportCsvName[] ArchiveNames =
    [
        new(MainId, "原测"), new(TieId, "检查"), new(EastingM, "X(m)"), new(NorthingM, "Y(m)"),
        new(OriginalNt, "原测磁值(nT)"), new(TieNt, "检查磁值(nT)"), new(DifferenceNt, "差值(nT)")
    ];

    internal BasicCrossingBatch(string path, string project, string area)
    {
        string full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new InvalidDataException("找不到所选交点资料，请检查来源文件。");
        bool archive = Path.GetFileName(full) is "检查线配对点.csv" or "检查线精度结果.json";
        if (!archive && !Path.GetExtension(full).Equals(".csv", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择联络线交点 CSV，或原验算目录中的检查线精度结果.json。");
        string folder = Path.GetDirectoryName(full)!;
        string csv = archive ? Path.Combine(folder, "检查线配对点.csv") : full;
        var result = archive ? ReadArchive(folder, project, area) : null;
        AddFile(csv, Detail, project, area, result);
        var points = new List<ReportCrossingPoint>();
        var positions = new HashSet<(string, string, double, double)>();
        var ids = new HashSet<(string, string, string)>();
        string mapping, channel = result?.Channel ?? "", version = "", crs = "";
        try
        {
            using var reader = ReportCsvColumns.Open(csv);
            var columns = new ReportCsvColumns(reader, archive ? ArchiveNames : ProjectNames);
            columns.Require(MainId, TieId, EastingM, NorthingM, OriginalNt, TieNt);
            if (archive) columns.Require(DifferenceNt);
            else columns.Require(Channel, ProcessingVersion, CoordinateBasis, Include);
            mapping = columns.Mapping + (columns.Extra.Length > 0 ? "\n未采用列　" + columns.Extra : "");
            while (!reader.EndOfData)
            {
                var row = columns.Read(reader);
                string main = row[MainId], tie = row[TieId];
                string id = columns.Has(CheckId) ? row[CheckId] : row.Number.ToString(CultureInfo.InvariantCulture);
                if (main.Length == 0 || tie.Length == 0 || main == tie || id.Length == 0 || !ids.Add((main, tie, id)))
                    throw new InvalidDataException($"第 {row.Number} 行须区分两条测线，并确保同一线对内交点编号不重复。");
                if (row.Numeric(EastingM) is not { } x || row.Numeric(NorthingM) is not { } y ||
                    !positions.Add((main, tie, x, y)))
                    throw new InvalidDataException($"第 {row.Number} 行交点坐标缺失，或同一线对在该位置重复。");
                if (row.Numeric(OriginalNt) is not { } a || row.Numeric(TieNt) is not { } b || !double.IsFinite((b - a) * (b - a)))
                    throw new InvalidDataException($"第 {row.Number} 行请核对两条测线在交点处的磁值和单位。");
                if (columns.Has(DifferenceNt) && !Equal(row.Numeric(DifferenceNt), b - a))
                    throw new InvalidDataException($"第 {row.Number} 行差值与联络磁值减主测磁值不符，请核实符号和精度。");
                if (!archive)
                {
                    if (points.Count == 0) (channel, version, crs) = (row[Channel], row[ProcessingVersion], row[CoordinateBasis]);
                    if (channel.Length == 0 || version.Length == 0 || crs.Length == 0 ||
                        channel != row[Channel] || version != row[ProcessingVersion] || crs != row[CoordinateBasis])
                        throw new InvalidDataException($"第 {row.Number} 行磁通道、处理版本或坐标系为空或与本批不一致，请分批整理。");
                }
                points.Add(new(main, tie, id, row.Number, x, y, a, b, archive || row.IsIncluded(), row[Reason]));
            }
        }
        catch (Exception ex) when (ex is MalformedLineException or DecoderFallbackException)
        { throw new InvalidDataException("交点 CSV 无法读取，请核对编码、引号和分隔符。", ex); }
        var total = CrossingStats.From(points);
        if (total.Used == 0) throw new InvalidDataException("本次没有可参加计算的交点，请核对明细及采用范围。");
        if (result != null) VerifyArchive(result, points, total);
        Selection = new(project, area, archive, channel, version, crs, mapping, result?.SourceFingerprint ?? "",
            files.Single(f => f.Role == Detail).Sha256, points.AsReadOnly());
        VerifyFiles();
    }

    // Tolerance is limited to numerical serialisation noise. It is not a quality threshold.
    private static bool Equal(double? actual, double? expected) =>
        actual == null || expected == null ? actual == expected :
        double.IsFinite(actual.Value) && Math.Abs(actual.Value - expected.Value) <= 1e-10 * Math.Max(1, Math.Abs(expected.Value));

    private void VerifyFiles()
    {
        foreach (var f in files)
            if (!File.Exists(f.Path) || ReportSnapshotBuilder.Hash(f.Path) != f.Sha256)
                throw new IOException("联络线交点文件发生变化，请重新引用。");
    }

    internal bool Matches(BasicReportData data, ReportCrossingSelection current) =>
        current.SameInput(Selection) && data.Evidence.Count(IsSource) == files.Count &&
        files.All(f => data.Evidence.Any(e => e.Role == f.Role && e.Sha256 == f.Sha256 &&
            string.Equals(e.Path, f.Path, StringComparison.OrdinalIgnoreCase)));

    public void ApplyTo(BasicReportData data)
    {
        VerifyFiles();
        data.CrossingSelection = Selection;
        data.Evidence.RemoveAll(IsSource);
        foreach (var f in files)
            data.Evidence.Add(new() { Role = f.Role, Path = f.Path, Sha256 = f.Sha256 });
    }
}
