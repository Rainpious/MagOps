using System.Globalization;
using static MagOps.Reporting.ReportPlate;

namespace MagOps.Reporting;

public sealed record SurveyIndicator(string Metric, int Available, int Existing, bool Confirmed, bool Changed);
public sealed record SurveyScope(string Block, int Previous, int Incoming, int Others, int Added, int Removed,
    IReadOnlyList<SurveyIndicator> Indicators)
{
    public int Total => Others + Incoming;
    public string Label => Block.Length == 0 ? "未分区" : Block;
}

public static partial class BasicReportAdoption
{
    private const string FormalPrefix = "正式测线来源 · ";
    private const string BlockSeparator = " ｜ ";
    private const string SnapshotName = "正式测线与试验";

    // Keep unnamed legacy evidence unchanged. The first separator delimits the source
    // role (a fixed producer identifier), so block names may themselves contain it.
    internal static string FormalSource(string role, string block) =>
        FormalPrefix + role + (block.Length == 0 ? "" : BlockSeparator + block);
    public static string SurveySnapshotRole(string block) =>
        block.Length == 0 ? SnapshotName : SnapshotName + BlockSeparator + block;

    internal static string? FormalBlock(string role)
    {
        if (role == SnapshotName) return "";
        if (!role.StartsWith(FormalPrefix, StringComparison.Ordinal) &&
            !role.StartsWith(SnapshotName + BlockSeparator, StringComparison.Ordinal)) return null;
        int split = role.IndexOf(BlockSeparator, StringComparison.Ordinal);
        return split < 0 ? "" : role[(split + BlockSeparator.Length)..];
    }

    public static string[] ExistingSurveyBlocks(BasicReportData d) =>
        d.Lines.Select(l => l.Block.Trim()).Concat(d.Metrics.Select(m => m.Block.Trim()))
            .Concat(d.Evidence.Select(e => FormalBlock(e.Role)).OfType<string>())
            .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    public static SurveyScope InspectSurveyScope(BasicReportData d, ReportSnapshot snapshot, string block)
    {
        block = block.Trim();
        if (block.Any(char.IsControl)) throw new InvalidDataException("区块名不能包含换行或制表符。");
        var rows = SurveyRows(snapshot, block);
        var old = d.Lines.Where(l => l.Block.Trim() == block).ToArray();
        ValidateRows(rows, "本次正式测线");
        ValidateRows(old, "目标区块");
        var keys = rows.Select(r => r.Line).ToHashSet(StringComparer.Ordinal);
        int shared = old.Count(l => keys.Contains(l.Line.Trim()));
        var indicators = new List<SurveyIndicator>();
        foreach (var metric in new[] { Offset, Height, Dynamic })
        {
            var prior = d.Metrics.Where(m => m.Block.Trim() == block && m.Metric == metric).ToArray();
            if (prior.Length > 1 || prior.Any(m => m.Block != block))
                throw new InvalidDataException($"请先核对目标区块中重复或含空格的{metric}统计批次。");
            var record = prior.SingleOrDefault();
            indicators.Add(new(metric, rows.Count(l => ReportMetricRecord.Value(l, metric) != null),
                old.Count(l => ReportMetricRecord.Value(l, metric) != null),
                record?.Confirmed(d) == true, record?.Changed(d) == true));
        }
        return new(block, old.Length, rows.Length, d.Lines.Count - old.Length,
            rows.Length - shared, old.Length - shared, indicators);

        static void ValidateRows(ReportQualityLine[] lines, string title)
        {
            if (lines.Any(l => string.IsNullOrWhiteSpace(l.Line)) ||
                lines.GroupBy(l => l.Line.Trim(), StringComparer.Ordinal).Any(g => g.Count() > 1) ||
                lines.Where(l => !string.IsNullOrWhiteSpace(l.MotherId)).GroupBy(l => l.MotherId.Trim(), StringComparer.Ordinal).Any(g => g.Count() > 1))
                throw new InvalidDataException($"{title}存在空线号、重复线号或重复母线身份。请按区块分开选择并核对正式测线。");
        }
    }

    private static void SurveyMetrics(BasicReportData d, ReportSnapshot snapshot, SurveyScope scope,
        IReadOnlyCollection<string> selected)
    {
        string block = scope.Block;
        var source = snapshot.Sources.SingleOrDefault(s => s.Role == "production-csv")
            ?? throw new InvalidDataException("正式测线统计缺少对应的 CSV 版本。");
        if (selected.Any(m => !scope.Indicators.Any(i => i.Metric == m && i.Available > 0)))
            throw new InvalidDataException("请只选择有有效逐线值的指标。");
        var old = d.Lines.Where(l => l.Block.Trim() == block).ToDictionary(l => l.Line.Trim(), StringComparer.Ordinal);
        var rows = SurveyRows(snapshot, block);
        var next = rows.ToDictionary(l => l.Line, StringComparer.Ordinal);
        var identities = rows.Where(l => l.MotherId.Length > 0).ToDictionary(l => l.MotherId, StringComparer.Ordinal);
        foreach (var (line, prior) in old)
        {
            if (prior.MotherId.Trim().Length > 0 &&
                (next.TryGetValue(line, out var found) && found.MotherId != prior.MotherId.Trim() ||
                 identities.TryGetValue(prior.MotherId.Trim(), out var same) && same.Line != line))
                throw new InvalidDataException($"区块 {scope.Label} 的 {line} 与已有母线身份或线号不一致，未替换。请核对来源。");
        }

        // Match only an exact block and full line name. A missing series in the new
        // selection must never erase an independent or manually corrected statistic.
        foreach (var item in scope.Indicators.Where(i => !selected.Contains(i.Metric)))
        {
            string role = item.Metric;
            foreach (var line in rows) ClearMetric(line, role);
            foreach (var (name, prior) in old)
            {
                if (!next.TryGetValue(name, out var line))
                {
                    if (HasMetric(prior, role))
                        throw new InvalidDataException($"{scope.Label} 的 {name} 有须保留的{role}，新测线中没有对应线号。请核实选择范围或先处理原记录。");
                    continue;
                }
                if (role == Offset)
                {
                    line.Offset = prior.Offset;
                    line.MaxOffset = prior.MaxOffset;
                    line.Design = prior.Design;
                    line.OffsetPoints = prior.OffsetPoints;
                }
                if (role == Height) { line.Height = prior.Height; line.HeightPoints = prior.HeightPoints; }
                if (role == Dynamic) { line.Noise = prior.Noise; line.Windows = prior.Windows; line.NoiseReference = prior.NoiseReference; }
            }
        }
        int index = d.Lines.FindIndex(l => l.Block.Trim() == block);
        d.Lines.RemoveAll(l => l.Block.Trim() == block);
        d.Lines.InsertRange(index < 0 ? d.Lines.Count : index, rows);
        if (d["Main"].Length == 0) d["Main"] = d.Lines.Count.ToString(CultureInfo.InvariantCulture);
        foreach (string metric in selected.Distinct(StringComparer.Ordinal))
            ReportMetricRecord.Register(d, metric, block, SurveyMethod(metric, snapshot), source, source.Sha256);
        foreach (var metric in d.Metrics.Where(m => m.Block == block && !selected.Contains(m.Metric)))
        {
            // Older formal series relied on a single shared CSV evidence row. Keep the
            // original file attached to retained values when changing that selection.
            if (d.Evidence.Any(e => e.Role == FormalSource("production-csv", block) && e.Path == metric.Path && e.Sha256 == metric.Sha256))
            {
                if (!d.Evidence.Any(e => e.Role == metric.EvidencePrefix + "production-csv" && e.Path == metric.Path && e.Sha256 == metric.Sha256))
                    d.Evidence.Add(new() { Role = metric.EvidencePrefix + "production-csv", Path = metric.Path, Sha256 = metric.Sha256 });
                if (metric.InputHash != source.Sha256) metric.Withdraw(d);
            }
            if (metric.Metric == Dynamic && !metric.Confirmed(d))
                foreach (var row in rows) row.NoiseReference = row.Noise != null;
        }
        foreach (var plate in d.Plates.Where(p => p.Block.Trim() == block || p.Block.Trim().Length == 0))
            if (selected.Contains(plate.Role) || plate.Role == Material) plate.ReferenceOnly = true;
    }

    private static bool HasMetric(ReportQualityLine row, string role) => role switch
    {
        Offset => row.Offset != null || row.MaxOffset != null || row.OffsetPoints > 0 || row.Design.Length > 0,
        Height => row.Height != null || row.HeightPoints > 0,
        Dynamic => row.Noise != null || row.Windows > 0,
        _ => false
    };
}
