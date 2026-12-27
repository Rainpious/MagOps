using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MagOps.Reporting;

// Only the actual quality export owns a JSON result and a completion marker.
// A report drawing tables from a reduced reference cannot issue a new batch.
internal sealed partial class QualityLineTrace
{
    internal const string ResultName = "质量验算结果.json";
    internal const string CompletionName = "完成标记.txt";
    private const string Schema = "magops-quality-lines-1";
    private const string Prefix = Schema + "/";
    private const string BatchColumn = "MagOps质量批次", HashColumn = "MagOps验算结果SHA256";
    private const string Dynamic = "DYNAMIC", Offset = "OFFSET";
    private static readonly UTF8Encoding Utf8 = new(true);

    private sealed record Manifest(string Version, string Batch, string Metric, string Table, string TableSha256,
        string Result, string ResultSha256, string Completion, string CompletionSha256, string InputSha256);
    private static string Name(string metric) => metric == Dynamic ? "动态噪声逐线" : "偏航距逐母线";
    private static string TableName(string metric) => Name(metric) + "统计.csv";
    private static string IndexName(string metric) => Name(metric) + "来源.json";
    private static bool Included(QualityCheckResult result, string metric) => metric == Dynamic
        ? result.DynamicLines.Length > 0 && result.Request.Metrics.Contains(Dynamic)
        : result.OffsetLines.Length > 0 && result.Request.OffsetReferenceMode != "ACTUAL_FIT" && result.Request.Metrics.Contains(Offset);
    private static string Input(QualityCheckResult result, string metric) =>
        metric == Offset ? result.Sources.FirstOrDefault(s => s.Role == QualityOffsetImport.OriginalObservedRole)?.Sha256
            ?? result.Request.SourceSha256 : result.Request.SourceSha256;

    internal static QualityCheckResult ForExport(QualityCheckResult result) => result with
    {
        LineBatchId = Included(result, Offset) || Included(result, Dynamic) ? Prefix + Guid.NewGuid().ToString("N") : null
    };

    internal static void WriteTable(string directory, QualityCheckResult result, string metric)
    {
        bool linked = result.LineBatchId != null && Included(result, metric);
        string name = metric == Offset && result.Request.OffsetReferenceMode == "ACTUAL_FIT"
            ? "实测拟合偏离逐母线统计.csv" : TableName(metric);
        string hash = linked ? QualityCheckService.Hash(Path.Combine(directory, ResultName)) : "";
        string path = Path.Combine(directory, name);
        if (!linked && metric == Dynamic && File.Exists(path) && Marked(path))
            throw new IOException("重绘附表不能覆盖原生质量验算逐线表，请另选输出目录。");
        using var output = new FileStream(path,
            linked || metric == Offset ? FileMode.CreateNew : FileMode.Create, FileAccess.Write);
        WriteRows(output, result, metric, hash);
    }

    private static void WriteRows(Stream output, QualityCheckResult result, string metric, string hash)
    {
        var rows = metric == Dynamic ? QualityCheckService.DynamicTableRows(result) : QualityCheckService.OffsetTableRows(result);
        string header = "", suffix = "";
        if (hash.Length != 0)
        {
            header = (metric == Offset ? ",来源SHA256" : "") + "," + BatchColumn + "," + HashColumn;
            suffix = (metric == Offset ? "," + Input(result, metric) : "") + "," + result.LineBatchId + "," + hash;
        }
        using var writer = new StreamWriter(output, Utf8, leaveOpen: true);
        bool first = true;
        foreach (string row in rows)
        {
            writer.WriteLine(row + (first ? header : suffix));
            first = false;
        }
    }

    private static Manifest Index(QualityCheckResult result, string metric, string tableHash, string hash, string completion) =>
        new(Schema, result.LineBatchId!, metric, TableName(metric), tableHash, ResultName, hash,
            CompletionName, completion, Input(result, metric));

    internal static string Seal(string directory, QualityCheckResult result, string completion)
    {
        if (result.LineBatchId == null) return completion;
        completion += "\n" + result.LineBatchId;
        string completedHash = Convert.ToHexString(SHA256.HashData([.. Utf8.GetPreamble(), .. Utf8.GetBytes(completion)]));
        string hash = QualityCheckService.Hash(Path.Combine(directory, ResultName));
        foreach (string metric in new[] { Dynamic, Offset }.Where(m => Included(result, m)))
        {
            string csv = QualityCheckService.Hash(Path.Combine(directory, TableName(metric)));
            using var output = new FileStream(Path.Combine(directory, IndexName(metric)), FileMode.CreateNew);
            JsonSerializer.Serialize(output, Index(result, metric, csv, hash, completedHash));
        }
        return completion;
    }

    // Never materialise the per-observation details here. A large calculation can
    // have millions of records but only a few dozen distinct lines.
    private sealed class Payload
    {
        public JsonElement LineBatchId { get; init; }
        public string? SchemaVersion { get; init; }
        public QualityCheckRequest? Request { get; init; }
        public ReportSource[]? Sources { get; init; }
        public QualityMetricResult[]? Metrics { get; init; }
        public QualityDynamicLine[]? DynamicLines { get; init; }
        public QualityOffsetLine[]? OffsetLines { get; init; }
        public string? DesignCatalogFingerprint { get; init; }
        public string? DynamicAlgorithmVersion { get; init; }
        public string? TimeEvidence { get; init; }
    }

    private readonly string directory;
    internal QualityCheckResult Result { get; }
    internal string ResultHash { get; }
    private QualityLineTrace(string path, string hash, QualityCheckResult result)
    {
        directory = Path.GetDirectoryName(path)!;
        ResultHash = hash;
        Result = result;
    }

    internal static QualityLineTrace? OpenResult(string path)
    {
        string full = Path.GetFullPath(path);
        bool standard = Path.GetFileName(full).Equals(ResultName, StringComparison.OrdinalIgnoreCase);
        if (standard) Local(full, ".json");
        using var stream = File.OpenRead(full);
        var p = JsonSerializer.Deserialize<Payload>(stream, new JsonSerializerOptions { AllowDuplicateProperties = false })
            ?? throw new InvalidDataException("质量验算结果为空。");
        if (p.LineBatchId.ValueKind == JsonValueKind.Undefined)
        {
            if (standard && HasDeclaration(Path.GetDirectoryName(full)!))
                throw new InvalidDataException("本批质量验算结果缺少逐线批次标记，请重新导出。");
            return null;
        }
        if (!standard || p.LineBatchId.ValueKind != JsonValueKind.String || p.LineBatchId.GetString() is not { } id ||
            !id.StartsWith(Prefix, StringComparison.Ordinal) || !Guid.TryParseExact(id[Prefix.Length..], "N", out _) ||
            p.SchemaVersion != "magops-quality-check-1" || p.Request is not { Columns: not null, Metrics: not null } request ||
            p.Sources is not { Length: > 0 } || p.Sources.Any(s => s == null || string.IsNullOrWhiteSpace(s.Role) || !IsHash(s.Sha256)) ||
            p.Metrics == null || p.Metrics.Any(m => m == null) || p.OffsetLines == null || p.DynamicLines == null ||
            p.OffsetLines.Any(l => l == null || l.Identity == null) || p.DynamicLines.Any(l => l == null || l.MotherId == null))
            throw new InvalidDataException("质量验算批次、来源或逐线记录不完整。");
        var result = new QualityCheckResult(request, default, p.Sources, p.Metrics, [], [])
        {
            LineBatchId = id, OffsetLines = p.OffsetLines, DynamicLines = p.DynamicLines,
            DynamicAlgorithmVersion = p.DynamicAlgorithmVersion ?? "", TimeEvidence = p.TimeEvidence ?? "",
            DesignCatalogFingerprint = p.DesignCatalogFingerprint ?? ""
        };
        if (!Included(result, Dynamic) && !Included(result, Offset))
            throw new InvalidDataException("质量验算批次未包含声明的逐线结果。");
        stream.Position = 0;
        return new(full, Convert.ToHexString(SHA256.HashData(stream)), result);
    }

    private static bool Marked(string path)
    {
        using var reader = ReportCsvColumns.Open(path);
        string[] header = reader.ReadFields() ?? [], row = reader.ReadFields() ?? [];
        return header.Any(v => v == BatchColumn || v == HashColumn) || row.Any(v => v.StartsWith(Prefix, StringComparison.Ordinal));
    }

    // Old unmarked tables remain manual references. Other batch declarations
    // are consulted only to prevent silent downgrades, never to infer a pairing.
    private static bool HasDeclaration(string directory)
    {
        foreach (string metric in new[] { Dynamic, Offset })
        {
            if (File.Exists(Path.Combine(directory, IndexName(metric)))) return true;
            string table = Path.Combine(directory, TableName(metric));
            if (!File.Exists(table)) continue;
            Local(table, ".csv");
            if (Marked(table)) return true;
        }
        string completion = Path.Combine(directory, CompletionName);
        if (!File.Exists(completion)) return false;
        Local(completion, ".txt");
        return File.ReadLines(completion).LastOrDefault()?.StartsWith(Prefix, StringComparison.Ordinal) == true;
    }

    internal static QualityLineTrace? OpenTable(string path, string metric)
    {
        bool marked = Marked(path);
        bool standard = Path.GetFileName(path).Equals(TableName(metric), StringComparison.OrdinalIgnoreCase);
        if (!marked && !standard) return null;
        Local(path, ".csv");
        string folder = Path.GetDirectoryName(path)!;
        string json = Path.Combine(folder, ResultName);
        if (!marked && !File.Exists(json) && !HasDeclaration(folder)) return null;
        Local(json, ".json");
        var batch = OpenResult(json);
        if (!marked && batch == null) return null;
        if (!standard || !marked || batch == null || !Included(batch.Result, metric))
            throw new InvalidDataException("逐线统计表、质量验算结果与原生批次标记不匹配。");
        return batch;
    }

    // Re-render the actual columns from the JSON and hash them without retaining
    // a second table. An updated file digest alone cannot validate changed values.
    private string ExpectedTable(string metric)
    {
        using var hash = SHA256.Create();
        using (var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            WriteRows(sink, Result, metric, ResultHash);
        return Convert.ToHexString(hash.Hash!);
    }

    private ReportSource[] BatchFiles(string metric)
    {
        if (!Included(Result, metric) || Result.Metrics.Count(m => m.Metric == metric) != 1)
            throw new InvalidDataException("验算结果未包含所选逐线指标。");
        string table = Path.Combine(directory, TableName(metric));
        string completed = Path.Combine(directory, CompletionName);
        string index = Path.Combine(directory, IndexName(metric));
        Local(table, ".csv");
        Local(completed, ".txt");
        Local(index, ".json");
        string tableHash = QualityCheckService.Hash(table);
        if (ExpectedTable(metric) != tableHash)
            throw new InvalidDataException(Name(metric) + "表与质量验算结果的数值、口径或批次不符。");
        if (File.ReadLines(completed).FirstOrDefault() != "COMPLETE" ||
            File.ReadLines(completed).LastOrDefault() != Result.LineBatchId)
            throw new InvalidDataException("逐线统计的完成标记不属于当前质量验算批次。");
        string completionHash = QualityCheckService.Hash(completed);
        var manifest = Index(Result, metric, tableHash, ResultHash, completionHash);
        string expected = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(manifest)));
        if (QualityCheckService.Hash(index) != expected)
            throw new InvalidDataException(Name(metric) + "来源清单与统计表、验算结果或完成标记不符。");
        return [new("逐线表", table, tableHash), new(Name(metric) + "来源清单", index, expected),
            new("质量验算完成标记", completed, completionHash)];
    }
}
