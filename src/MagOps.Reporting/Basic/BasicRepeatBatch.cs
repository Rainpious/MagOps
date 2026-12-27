using System.Globalization;
using Microsoft.VisualBasic.FileIO;
using static MagOps.Reporting.ReportCsvField;

namespace MagOps.Reporting;

public sealed record ReportMatchedPoint(string Segment, string PointId, long CsvRow, double DistanceM,
    double OriginalNt, double RepeatNt, bool Included, string Reason);

public sealed record BasicRepeatSeries(string Name, IReadOnlyList<ReportMatchedPoint> Points, int Used,
    double PrecisionNt)
{
    public int Removed => Points.Count - Used;
}

// This adapter accepts already paired magnetic values. It cannot select two production
// passes, interpolate or decide which correction or levelling version is applicable.
public sealed class BasicRepeatBatch
{
    public const string SourceRole = "重复线配对明细";
    public const string Formula = "按已配对测点计算。各线及合计均按 √[Σ(原测值－重复测量值)² / (2N)] 试算，N 为参加计算的点对数。";
    public string Path { get; }
    public string Sha256 { get; }
    public string Mapping { get; }
    public IReadOnlyList<BasicRepeatSeries> Series { get; }
    public double TotalErrorNt { get; }
    public int Included => Series.Sum(s => s.Used);
    public int Removed => Series.Sum(s => s.Removed);

    private static readonly ReportCsvName[] Names =
    [
        new(Pair,"配对名称","配对名","重复线号","PairName","RepeatLine"),
        new(Segment,"连续段","段号","连续段号","Fragment","SegmentId"),
        new(CheckId,"点对编号","检查点编号","检查点ID","PairPointId","CheckPointId"),
        new(ChainageM,"起点距（m）","里程_m","沿线距离_m","起点距_米","DistanceM"),
        new(OriginalNt,"原测磁场（nT）","原测值_nT","原测_nT","OriginalMagNt","OriginalValueNt"),
        new(RepeatNt,"重复测量磁场（nT）","复测磁场_nT","重复磁场_nT","检查磁场_nT","复测_nT","检查值_nT","CheckMagNt","RepeatMagNt"),
        new(Include,"是否采用","是否参与计算","参加计算","Included","Use"),
        new(Reason,"剔除原因","剔除理由","ExclusionReason","ExcludeReason")
    ];

    public BasicRepeatBatch(string file)
    {
        Path = System.IO.Path.GetFullPath(file);
        Sha256 = ReportSnapshotBuilder.Hash(Path);
        var groups = new Dictionary<string, List<ReportMatchedPoint>>(StringComparer.Ordinal);
        var ids = new HashSet<(string, string)>();
        var positions = new HashSet<(string, string, double)>();
        try
        {
            using var reader = ReportCsvColumns.Open(Path);
            var columns = new ReportCsvColumns(reader, Names);
            columns.Require(Pair, ChainageM, OriginalNt, RepeatNt, Include);
            Mapping = columns.Mapping;
            while (!reader.EndOfData)
            {
                var row = columns.Read(reader);
                string pair = row[Pair];
                string fragment = columns.Has(Segment) ? row[Segment] : "1";
                string id = columns.Has(CheckId) ? row[CheckId] : row.Number.ToString(CultureInfo.InvariantCulture);
                if (pair.Length == 0 || fragment.Length == 0 || id.Length == 0 || !ids.Add((pair, id)))
                    throw new InvalidDataException($"第 {row.Number} 行缺少配对名称、连续段或点对编号，或同组编号重复。");
                if (row.Numeric(ChainageM) is not { } distance || distance < 0 ||
                    !positions.Add((pair, fragment, distance)))
                    throw new InvalidDataException($"第 {row.Number} 行起点距缺失、为负或在同一连续段重复。请核实分段和点对。");
                bool use = row.IsIncluded();
                if (row.Numeric(OriginalNt) is not { } original || row.Numeric(RepeatNt) is not { } check ||
                    !double.IsFinite((original - check) * (original - check)))
                    throw new InvalidDataException($"第 {row.Number} 行须有同一单位的原测值和重复测量值。");
                if (!groups.TryGetValue(pair, out var points)) groups[pair] = points = [];
                points.Add(new(fragment, id, row.Number, distance, original, check, use, row[Reason]));
            }
        }
        catch (Exception ex) when (ex is MalformedLineException or System.Text.DecoderFallbackException)
        { throw new InvalidDataException("点对表无法读取，请核对 CSV 编码、引号和分隔符。", ex); }
        if (groups.Count == 0) throw new InvalidDataException("没有可复核的点对。");
        var all = new List<BasicRepeatSeries>();
        double total = 0;
        foreach (var (name, points) in groups)
        {
            double squares = 0;
            int count = 0;
            foreach (var point in points.Where(p => p.Included))
            {
                double difference = point.OriginalNt - point.RepeatNt;
                squares += difference * difference;
                count++;
            }
            if (count == 0) throw new InvalidDataException(name + " 没有参加计算的点对，请核对本次范围。");
            total += squares;
            all.Add(new(name, points.AsReadOnly(), count, Math.Sqrt(squares / (2d * count))));
        }
        Series = all.AsReadOnly();
        TotalErrorNt = Math.Sqrt(total / (2d * Included));
        if (!double.IsFinite(TotalErrorNt)) throw new InvalidDataException("点对差值超出可计算范围，请核对单位。");
        ValidateSource();
    }

    private void ValidateSource()
    {
        if (!File.Exists(Path) || ReportSnapshotBuilder.Hash(Path) != Sha256)
            throw new IOException("点对来源已变化，请重新引用。");
    }

    internal bool Matches(BasicReportData data)
    {
        if (Series.Count != data.Repeats.Count) return false;
        foreach (var result in Series)
        {
            var rows = data.Repeats.Where(r => r.Name == result.Name).ToArray();
            if (rows.Length != 1 || rows[0].Total != result.Points.Count || rows[0].Used != result.Used ||
                rows[0].Removed != result.Removed || rows[0].Error != result.PrecisionNt) return false;
        }
        return true;
    }

    public void ApplyTo(BasicReportData data)
    {
        ValidateSource();
        if (data.Repeats.GroupBy(p => p.Name.Trim()).Any(g => g.Count() != 1))
            throw new InvalidDataException("已有配对名称重复，请先区分线号。");
        var previous = data.Repeats.ToDictionary(r => r.Name.Trim());
        data.Repeats = Series.Select(s => new ReportCheckLine
        {
            Name = s.Name,
            Total = s.Points.Count,
            Used = s.Used,
            Removed = s.Removed,
            Error = s.PrecisionNt,
            Km = previous.GetValueOrDefault(s.Name)?.Km,
            DesignId = previous.GetValueOrDefault(s.Name)?.DesignId ?? "",
            ReferenceOnly = true
        }).ToList();
        // Preserve working amounts. An along-line coordinate span is not a surveyed length.
        if (data["Repeat"].Length == 0) data["Repeat"] = Series.Count.ToString(CultureInfo.InvariantCulture);
        if (data["RepeatError"].Length == 0 || data.RepeatSelection?.CalculatedError == data["RepeatError"])
            data["RepeatError"] = TotalErrorNt.ToString("0.######", CultureInfo.InvariantCulture);
        data.RepeatSelection = new(Sha256, Mapping, TotalErrorNt.ToString("0.######", CultureInfo.InvariantCulture));
        data.Evidence.RemoveAll(e => e.Role == SourceRole);
        data.Evidence.Add(new() { Role = SourceRole, Path = Path, Sha256 = Sha256 });
        data.Plates.RemoveAll(p => p.Role == ReportPlate.Repeat && p.DerivedFrom.Length > 0);
        foreach (var picture in data.Plates.Where(p => p.Role == ReportPlate.Repeat)) picture.ReferenceOnly = true;
    }
}
