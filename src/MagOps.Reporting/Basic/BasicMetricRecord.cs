using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using static MagOps.Reporting.ReportPlate;

namespace MagOps.Reporting;

// A review applies to one statistic, over one explicitly named block. Other columns on
// the same line are independent and may be replaced without discarding this decision.
public sealed class ReportMetricRecord
{
    [DisplayName("指标")] public string Metric { get; set; } = "";
    [DisplayName("区块")] public string Block { get; set; } = "";
    [JsonIgnore, DisplayName("采用状态")] public string Status { get; set; } = "";
    [DisplayName("原始范围")] public string Scope { get; set; } = "";
    [DisplayName("CSV 列对应关系")] public string Columns { get; set; } = "";
    [DisplayName("取值依据")] public string Method { get; set; } = "";
    [DisplayName("核定依据")] public string Basis { get; set; } = "";
    [DisplayName("来源文件")] public string Path { get; set; } = "";
    [DisplayName("文件 SHA256")] public string Sha256 { get; set; } = "";
    [DisplayName("原数据 SHA256")] public string InputHash { get; set; } = "";
    [DisplayName("导入值摘要")] public string InitialHash { get; set; } = "";
    [DisplayName("核定值摘要")] public string ReviewedHash { get; set; } = "";
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? BoundEvidenceSha256 { get; private set; }
    [JsonIgnore, Browsable(false)] public string Subject => Metric + (Block.Length == 0 ? "" : " · " + Block);
    [JsonIgnore, Browsable(false)] internal string EvidencePrefix => "统计批次 · " + Subject + " ｜ ";

    internal static double? Value(ReportQualityLine line, string metric) => metric switch
    {
        Offset => line.Offset,
        Height => line.Height,
        Dynamic => line.Noise,
        _ => null
    };

    private bool OwnsEvidence(BasicReportData data, BasicEvidence item)
    {
        // A block name can contain the separator used in older evidence labels.
        string prefix = EvidencePrefix;
        return item.Role.StartsWith(prefix, StringComparison.Ordinal) &&
            !data.Metrics.Any(other => other.Metric == Metric && other.EvidencePrefix.Length > prefix.Length &&
                item.Role.StartsWith(other.EvidencePrefix, StringComparison.Ordinal));
    }

    private bool Included(ReportQualityLine line) => line.Block.Trim() == Block && Metric switch
    {
        Offset => line.Offset.HasValue || line.MaxOffset.HasValue || line.OffsetPoints.HasValue,
        Height => line.Height.HasValue || line.HeightPoints.HasValue,
        Dynamic => line.Noise.HasValue || line.Windows.HasValue,
        _ => false
    };

    // Bind only the source rows owned by this metric. Relative locations keep a
    // whole project portable while detecting a same-content replacement elsewhere.
    private string? EvidenceHash(BasicReportData data)
    {
        try
        {
            string? root = System.IO.Path.GetDirectoryName(Path);
            if (root == null || !System.IO.Path.IsPathFullyQualified(root)) return null;
            var owned = data.Evidence.Where(e => OwnsEvidence(data, e)).ToArray();
            if (owned.Length == 0 || owned.Any(e => !System.IO.Path.IsPathFullyQualified(e.Path))) return null;
            var files = owned.Select(e => new
            {
                e.Role, File = System.IO.Path.GetRelativePath(root, e.Path), e.Sha256
            }).OrderBy(e => e.Role, StringComparer.Ordinal).ThenBy(e => e.File, StringComparer.Ordinal)
                .ThenBy(e => e.Sha256, StringComparer.Ordinal);
            return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(files)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    internal void BindEvidence(BasicReportData data)
    {
        BoundEvidenceSha256 = EvidenceHash(data) ?? throw new InvalidDataException("统计来源不完整，请重新引用。");
        Capture(data);
    }

    private bool MatchesEvidence(BasicReportData data) =>
        BoundEvidenceSha256 == null || BoundEvidenceSha256 == EvidenceHash(data);

    private string Signature(BasicReportData data, string basis = "")
    {
        var values = data.Lines.Where(Included).OrderBy(l => l.Line, StringComparer.Ordinal).Select(l => new
        {
            l.Line,
            l.MotherId,
            Value = Value(l, Metric),
            Maximum = Metric == Offset ? l.MaxOffset : null,
            Design = Metric == Offset ? l.Design : "",
            Count = Metric == Offset ? l.OffsetPoints : Metric == Height ? l.HeightPoints : l.Windows
        });
        string digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { Metric, Block, Method, Columns, Sha256, InputHash, Scope, values, basis })));
        return BoundEvidenceSha256 == null ? digest : Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { digest, BoundEvidenceSha256 })));
    }

    internal void Capture(BasicReportData d)
    {
        var lines = d.Lines.Where(Included).ToList();
        int valid = lines.Count(l => Value(l, Metric) != null);
        Scope = valid.ToString(CultureInfo.InvariantCulture) + " / " + lines.Count.ToString(CultureInfo.InvariantCulture) + " 条有值";
        InitialHash = Signature(d);
        ReviewedHash = "";
        Basis = "";
    }

    public bool Changed(BasicReportData d) => !MatchesEvidence(d) || Signature(d) != InitialHash;
    public bool Confirmed(BasicReportData d) => !string.IsNullOrWhiteSpace(Basis) &&
        MatchesEvidence(d) && ReviewedHash == Signature(d, Basis);
    public string State(BasicReportData d) => Confirmed(d) ? "已核定" :
        ReviewedHash.Length != 0 ? "核定后有改动" : Changed(d) ? "导入后有改动" : "待核定";

    // Re-open the exact evidence owned by this block. A moved project's result
    // can still contain old absolute paths, so read only the linked local copy.
    internal void CheckAdoptedChannel(BasicReportData data)
    {
        if (Metric != Dynamic || BoundEvidenceSha256 == null || !MatchesEvidence(data)) return;
        BasicEvidence? Evidence(string suffix) => data.Evidence.FirstOrDefault(e => e.Role == EvidencePrefix + suffix);
        var json = Evidence("quality-reference");
        var table = Evidence("quality-reference-source:quality-table");
        if (json == null || table == null || table.Sha256 != InputHash) return;
        QualityCheckResult result;
        try
        {
            var batch = QualityLineTrace.OpenResult(json.Path);
            if (batch == null || batch.ResultHash != json.Sha256 ||
                batch.Result.Request.SourceSha256 != table.Sha256 ||
                ReportSnapshotBuilder.Hash(table.Path) != table.Sha256) return;
            result = batch.Result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            // Existing evidence checks handle missing or modified files independently.
            return;
        }
        try
        {
            QualityDynamicInput.CheckReportChannel(result with {Request = result.Request with {SourcePath = table.Path}});
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException(Subject + "　" + ex.Message + "请在统计批次中撤下此项或重新引用。", ex);
        }
    }

    public void Confirm(BasicReportData d, string basis)
    {
        basis = basis.Trim();
        if (basis.Length == 0 || BasicReportChecks.PendingText().IsMatch(basis))
            throw new InvalidDataException("请填写实际复核的资料、口径及采用依据。");
        if (!d.Lines.Any(l => Included(l) && Value(l, Metric) != null))
            throw new InvalidDataException("该批没有可核定的有效数值。请补充资料后重新引用。");
        if (!MatchesEvidence(d) || !d.Evidence.Any(e => e.Path == Path && e.Sha256 == Sha256) ||
            !File.Exists(Path) || ReportSnapshotBuilder.Hash(Path) != Sha256 ||
            d.Evidence.Where(e => OwnsEvidence(d, e))
                .Any(e => !File.Exists(e.Path) || ReportSnapshotBuilder.Hash(e.Path) != e.Sha256))
            throw new IOException("统计来源有变动，请重新引用后核定。");
        CheckAdoptedChannel(d);
        Basis = basis;
        ReviewedHash = Signature(d, basis);
        if (Metric == Dynamic) foreach (var line in d.Lines.Where(Included)) line.NoiseReference = false;
    }

    public void Withdraw(BasicReportData d)
    {
        Basis = "";
        ReviewedHash = "";
        if (Metric == Dynamic) foreach (var line in d.Lines.Where(Included)) line.NoiseReference = line.Noise != null;
    }

    internal static void Drop(BasicReportData data, string metric, string block)
    {
        foreach (var old in data.Metrics.Where(m => m.Metric == metric && m.Block == block).ToArray())
        {
            data.Evidence.RemoveAll(e => old.OwnsEvidence(data, e));
            data.Metrics.Remove(old);
        }
    }

    public void Remove(BasicReportData data)
    {
        foreach (var line in data.Lines.Where(l => l.Block.Trim() == Block))
            BasicReportAdoption.ClearMetric(line, Metric);
        Drop(data, Metric, Block);
    }

    internal static void Register(BasicReportData data, string metric, string block, string method,
        ReportSource primary, string inputHash = "", IReadOnlyList<ReportSource>? sources = null, string columns = "")
    {
        var record = new ReportMetricRecord
        {
            Metric = metric,
            Block = block,
            Method = method,
            Columns = columns,
            Path = primary.Path,
            Sha256 = primary.Sha256,
            InputHash = inputHash
        };
        record.Capture(data);
        Drop(data, metric, block);
        foreach (var file in sources ?? [primary])
        {
            string label = record.EvidencePrefix + file.Role;
            if (!data.Evidence.Any(e => e.Role == label && e.Path == file.Path && e.Sha256 == file.Sha256))
                data.Evidence.Add(new() { Role = label, Path = file.Path, Sha256 = file.Sha256 });
        }
        data.Metrics.Add(record);
    }

    internal static void Validate(BasicReportData data, List<BasicIssue> issues)
    {
        if (data.Metrics.GroupBy(m => (m.Metric, m.Block.Trim())).Any(g => g.Count() > 1))
            issues.Add(new("统计批次", "同区块同指标存在多组取值依据，请重新引用。"));
        foreach (var m in data.Metrics)
        {
            if (m.Metric is not (Offset or Height or Dynamic) || m.Method.Length == 0 || m.InitialHash.Length != 64 ||
                !data.Evidence.Any(e => e.Path == m.Path && e.Sha256 == m.Sha256))
                issues.Add(new("统计批次", m.Subject + " 缺少配套资料或统计口径，请重新引用。"));
            if (!m.Confirmed(data))
            {
                string extra = data.Metrics.Any(other => other.Block == m.Block && other.InputHash.Length > 0 &&
                    m.InputHash.Length > 0 && !other.InputHash.Equals(m.InputHash, StringComparison.OrdinalIgnoreCase))
                    ? "同一区块各指标的原始数据指纹不同，请核对测量范围。" : "";
                issues.Add(new("统计批次", m.Subject + " " + m.State(data) + "，请核对逐线值、通道及采用依据。" + extra));
            }
        }
    }
}
