using System.Globalization;
using MagOps.Core;
using static MagOps.Reporting.ReportPlate;

namespace MagOps.Reporting;

public static partial class BasicReportAdoption
{
    internal static void ClearMetric(ReportQualityLine line, string role)
    {
        if (role == Offset) { line.Offset = null; line.MaxOffset = null; line.OffsetPoints = null; line.Design = ""; }
        if (role == Height) { line.Height = null; line.HeightPoints = null; }
        if (role == Dynamic) { line.Noise = null; line.Windows = null; line.NoiseReference = false; }
    }

    // A line has independent values for the three indicators. Replacing a series must
    // clear holes from that series only. Never join by ordinal or by a fuzzy name match.
    private static string ReplaceSeries(BasicReportData data, string block, string role, IReadOnlyList<ReportQualityLine> rows,
        string method, ReportSource primary, string inputHash = "", IReadOnlyList<ReportSource>? sources = null, string columns = "")
    {
        block = block.Trim();
        if (rows.Count == 0) throw new InvalidDataException("没有可读取的测线记录。");
        var index = new Dictionary<string, ReportQualityLine>(StringComparer.Ordinal);
        var supplied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (string.IsNullOrWhiteSpace(row.Line) || !supplied.Add(row.Line))
                throw new InvalidDataException("逐线表缺少唯一的测线号：" + row.Line);
        foreach (var row in data.Lines.Where(l => l.Block.Trim() == block))
            if (!index.TryAdd(row.Line.Trim(), row)) throw new InvalidDataException("采用字典中的测线号有重复：" + row.Line);
        foreach (var row in rows.Where(r => r.MotherId.Length > 0))
        {
            if (index.TryGetValue(row.Line, out var existing) && existing.MotherId.Length > 0 && existing.MotherId != row.MotherId ||
                index.Values.Any(r => r.MotherId == row.MotherId && r.Line.Trim() != row.Line))
                throw new InvalidDataException("同名测线的母线身份不同或相同母线对应多个线号，请核实区块和测线：" + row.Line);
        }
        foreach (var row in index.Values) ClearMetric(row, role);
        foreach (var source in rows)
        {
            if (!index.TryGetValue(source.Line, out var dest))
            {
                dest = new ReportQualityLine { Block = block, Line = source.Line };
                data.Lines.Add(dest);
            }
            if (source.MotherId.Length > 0) dest.MotherId = source.MotherId;
            if (role == Offset)
            {
                dest.Offset = source.Offset;
                dest.MaxOffset = source.MaxOffset;
                dest.OffsetPoints = source.OffsetPoints;
                dest.Design = source.Design;
            }
            else if (role == Height)
            {
                dest.Height = source.Height;
                dest.HeightPoints = source.HeightPoints;
            }
            else if (role == Dynamic)
            {
                dest.Noise = source.Noise;
                dest.Windows = source.Windows;
                dest.NoiseReference = source.Noise != null;
            }
        }
        foreach (var plate in data.Plates.Where(p => p.Role == role && (p.Block.Trim().Length == 0 || p.Block.Trim() == block)))
            plate.ReferenceOnly = true;
        ReportMetricRecord.Register(data, role, block, method, primary, inputHash, sources, columns);
        int valid = rows.Count(l => ReportMetricRecord.Value(l, role) != null);
        return $"{role}逐线表 共 {rows.Count} 条，有值 {valid} 条。按区块与线号更新本指标，未匹配的旧值已清空。";
    }

    public static string FromQualityResult(BasicReportData data, string path, string block = "") =>
        FromQualityResults(data, [path], block);

    // Validate the entire selection before replacing any adopted lines or review records.
    // A selection targets one block. Only usable series supplied by these files may conflict.
    public static string FromQualityResults(BasicReportData data, IReadOnlyList<string> paths, string block = "")
    {
        var draft = BasicReportData.Parse(data.ToJson());
        var included = new HashSet<string>(StringComparer.Ordinal);
        var report = new List<string>();
        foreach (string path in paths)
            ReadQualityResult(draft, path, block.Trim(), included, report);
        if (included.Count == 0)
            throw new InvalidDataException("所选验算结果没有有效的逐线偏航距或动态噪声，已保留原有统计和核定记录。");
        data.Lines = draft.Lines;
        data.Metrics = draft.Metrics;
        data.Evidence = draft.Evidence;
        data.Plates = draft.Plates;
        return string.Join("\n", report);
    }

    private static void ReadQualityResult(BasicReportData draft, string path, string block,
        HashSet<string> included, List<string> report, QualityLineTrace? tableBatch = null,
        string tableMetric = "", string? selectedHash = null, string tableColumns = "")
    {
        var sources = new List<ReportSource>();
        var batch = tableBatch ?? QualityLineTrace.OpenResult(path);
        QualityCheckResult result;
        QualityOffsetLine[] offsets;
        ReportSource? legacy = null;
        if (batch == null)
        {
            var reference = QualityCheckService.AddReportReference(path, sources, [], [], out offsets);
            legacy = new("独立质量验算", reference.ResultPath, reference.ResultSha256);
            result = reference.Result;
        }
        else
        {
            result = batch.Result;
            offsets = result.OffsetLines;
        }
        var request = result.Request;
        if (offsets.Length == 0 && result.DynamicLines.Length == 0)
            throw new InvalidDataException("未找到偏航距或动态噪声的逐线统计。可改用逐线统计 CSV 或独立静态试验。");

        void Add(string role, ReportQualityLine[] rows, string method, string inputHash)
        {
            var verified = batch?.Verify(role == Offset ? "OFFSET" : "DYNAMIC", tableBatch != null, selectedHash);
            if (!rows.Any(l => ReportMetricRecord.Value(l, role) != null))
            {
                report.Add(role + "没有有效逐线值，已跳过该项。");
                return;
            }
            if (role == Dynamic && verified != null) QualityDynamicInput.CheckReportChannel(result);
            if (!included.Add(role))
                throw new InvalidDataException("一次选入了多份" + role + "。请为本区块选用一个版本。");
            string mapping = verified == null ? "" :
                (tableColumns.Length == 0 ? "" : "逐线表\n" + tableColumns + "\n") + verified.Columns;
            report.Add(ReplaceSeries(draft, block, role, rows, method, verified?.Primary ?? legacy!,
                verified?.InputHash ?? inputHash, verified?.Sources ?? sources, mapping));
            if (verified != null)
            {
                draft.Metrics.Single(m => m.Metric == role && m.Block == block).BindEvidence(draft);
                report.Add(role + "来源　原生批次，已核对逐线表、质量验算结果及所用输入资料。");
            }
        }

        if (offsets.Length > 0 && tableMetric != "DYNAMIC")
        {
            string basis = request.OffsetReferenceMode switch
            {
                "DESIGN_KML" => "以所选设计 KML 为参考。",
                "SEGMENTATION_REFERENCE" => "以已分线数据的参考几何为依据。",
                _ => throw new InvalidDataException("实测拟合或不明参考几何不能用于设计偏航距。请另选设计参考。")
            };
            var rows = offsets.OrderBy(l => l.LineOrder).Select(l => new ReportQualityLine
            {
                Line = l.Identity.Trim(),
                Design = l.Placemark ?? "",
                Offset = l.MeanM,
                MaxOffset = l.MaximumM,
                OffsetPoints = l.ValidPoints
            }).ToArray();
            string observed = result.Sources.FirstOrDefault(s => s.Role == "quality-original-observed-csv")?.Sha256
                ?? request.SourceSha256;
            Add(Offset, rows, basis + "按逐母线有效点统计水平偏航距。", observed);
        }
        if (result.DynamicLines.Length > 0 && tableMetric != "OFFSET")
        {
            var rows = result.DynamicLines.OrderBy(l => l.LineOrder).Select(l => new ReportQualityLine
            {
                Line = l.MotherId.Trim(),
                Noise = l.SvNt,
                Windows = l.ValidWindows
            }).ToArray();
            string filter = request.FilterGradient ? "梯度筛选限值 " + request.GradientLimitNtKm.ToString("G", CultureInfo.InvariantCulture) +
                " nT/km。" : "未作梯度筛选。";
            string formula = NoiseMethod(result.Metrics.FirstOrDefault(m => m.Metric == "DYNAMIC")?.Formula ?? "");
            Add(Dynamic, rows, "按连续记录段汇总有效窗口。" + filter + formula, request.SourceSha256);
        }
    }

    private static string NoiseMethod(string formula) =>
        formula.Contains("sample_sd(D4)/sqrt(70)", StringComparison.OrdinalIgnoreCase)
            ? "逐线计算四阶差分样本标准差，再除以 √70。" : "";

    internal static ReportQualityLine[] SurveyRows(ReportSnapshot snapshot, string block) =>
        (snapshot.Survey?.Mothers ?? []).Where(m => m.Role == "SURVEY").Select(m => new ReportQualityLine
        {
            Block = block,
            Line = string.IsNullOrWhiteSpace(m.Name) ? m.MotherId.Trim() : m.Name.Trim(),
            MotherId = m.MotherId.Trim(),
            Offset = m.MeanOffsetM,
            MaxOffset = m.MaxOffsetM,
            Height = m.MeanAboveGroundM,
            Noise = m.DynamicNoiseNt,
            OffsetPoints = m.ValidOffsetPoints,
            HeightPoints = m.HeightPoints,
            Windows = m.NoiseWindows,
            NoiseReference = m.DynamicNoiseNt != null
        }).OrderBy(l => l.Line, SurveyLineNameOrder.Comparer).ToArray();

    private static string SurveyMethod(string metric, ReportSnapshot snapshot)
    {
        string gradient = snapshot.Inputs.GradientLimitNtKm.ToString("0.######", CultureInfo.InvariantCulture);
        return metric switch
        {
            Offset => "依据本次确认的母线和参考几何，按有效主测点统计偏航距。",
            Height => "按高程基准相容且有设计参考面的有效主测点统计离地飞高。",
            Dynamic => "采用原始磁场 RawMagNt，在连续片段内取满足采样节拍条件的五点窗口，梯度限值为 " +
                gradient + " nT/km。逐母线四阶差分的样本标准差除以 √70。",
            _ => throw new ArgumentOutOfRangeException(nameof(metric))
        };
    }
}
