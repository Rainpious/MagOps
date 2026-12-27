using System.Text;
using System.Text.Json;

namespace MagOps.Reporting;

public sealed record BasicReportBatch(string Name, string Revision, string When, string Kind, int Pending,
    int Figures, string Summary, bool Readable);

public sealed record BasicBatchInspection(int FileCount, int FileChanges, int SourceCount, int SourceChanges,
    bool SnapshotMatches, string Details);

public sealed partial class BasicReportStore
{
    private const string BatchSchema = "magops-basic-report-batch-1";
    private const string ReviewName = "基础成果报告_审阅稿.docx", SnapshotName = "采用快照.json", ListName = "装配检查清单.txt";
    private const string PriorName = "更新前工作稿.docx", CandidateName = "无人机航空磁测报告.docx";

    // Reading the list only looks at batch records. Large files, images and the original
    // observations are read on demand. One incomplete batch does not hide the other rows.
    public IReadOnlyList<BasicReportBatch> History()
    {
        CheckContext();
        if (!Directory.Exists(DirectoryPath)) return [];
        var result = new List<BasicReportBatch>();
        foreach (string dir in Directory.EnumerateDirectories(DirectoryPath).OrderDescending(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(dir);
            if (!BatchName(name)) continue;
            try
            {
                byte[] bytes = ReadManifest(name);
                using var doc = ParseManifest(bytes);
                var m = doc.RootElement;
                var details = new StringBuilder();
                bool word = m.GetProperty("WordPagination").GetBoolean();
                bool candidate = m.GetProperty("Status").GetString() == "FOR_SIGNATURE_REVIEW";
                var issues = m.GetProperty("Issues");
                var figures = m.GetProperty("Figures");
                details.AppendLine(name).AppendLine((word ? "Word 已更新目录" : "目录需人工更新") + "　·　未签审");
                if (m.TryGetProperty("ReviewPdfWordPages", out var reviewPages) && reviewPages.ValueKind == JsonValueKind.Number)
                    details.AppendLine($"随稿 PDF　审阅稿 {reviewPages.GetInt32()} 页" +
                        (m.TryGetProperty("CandidatePdfWordPages", out var candidatePages) && candidatePages.ValueKind == JsonValueKind.Number
                            ? $"　签审候选稿 {candidatePages.GetInt32()} 页" : "") + "（Word 分页）");
                var attachments = SavedAttachments(m);
                if (attachments.Length > 0)
                {
                    details.AppendLine().AppendLine("随附资料");
                    foreach (var a in attachments)
                        details.AppendLine("附件/" + a.Name + (a.Rows is { } n ? $"　{n} 行" : "") + $"　{a.Length} 字节");
                }
                if (issues.GetArrayLength() > 0)
                {
                    details.AppendLine().AppendLine("保存时的待核项");
                    foreach (var issue in issues.EnumerateArray())
                        details.AppendLine(issue.GetProperty("Location").GetString() + "　" + issue.GetProperty("Message").GetString());
                }
                if (m.TryGetProperty("Notices", out var notes) && notes.GetArrayLength() > 0)
                {
                    details.AppendLine().AppendLine(m.TryGetProperty("NoticesAcknowledged", out var seen) && seen.GetBoolean() ?
                        "口径对照（生成候选稿时已确认）" : "口径对照");
                    foreach (var note in notes.EnumerateArray()) details.AppendLine(note.GetString());
                }
                if (m.TryGetProperty("Packages", out var packages) && packages.GetArrayLength() > 0)
                {
                    details.AppendLine().AppendLine("装配时的外部成果包");
                    foreach (var p in packages.EnumerateArray())
                        details.AppendLine(p.GetProperty("ManifestPath").GetString() + "　" +
                            p.GetProperty("Status").GetString() + "　" + p.GetProperty("ReviewId").GetString());
                }
                details.AppendLine().AppendLine("装配变动");
                foreach (var change in m.GetProperty("Changes").EnumerateArray())
                    details.AppendLine(change.GetProperty("Position").GetString() + "　" + change.GetProperty("Action").GetString());
                if (figures.GetArrayLength() > 0) details.AppendLine().AppendLine("图件与来源批次");
                foreach (var figure in figures.EnumerateArray())
                    details.AppendLine(figure.GetProperty("Caption").GetString() + "　" + figure.GetProperty("Batch").GetString());
                var time = m.GetProperty("CreatedUtc").GetDateTimeOffset().ToLocalTime();
                result.Add(new(name, Digest(bytes), time.ToString("yyyy-MM-dd HH:mm:ss"), candidate ? "签审候选" : "审阅稿",
                    issues.GetArrayLength(), figures.GetArrayLength(), details.ToString(), true));
            }
            catch (Exception ex) when (HistoryError(ex))
            {
                result.Add(new(name, "", "—", "需核对", 0, 0, name + Environment.NewLine + ex.Message, false));
            }
        }
        return result.OrderByDescending(r => r.When, StringComparer.Ordinal).ThenByDescending(r => r.Name, StringComparer.Ordinal).ToList();
    }

    private static bool HistoryError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException;

    private static bool BatchName(string name) => (name.StartsWith("审阅_", StringComparison.Ordinal) ||
        name.StartsWith("签审候选_", StringComparison.Ordinal)) && Path.GetFileName(name) == name && !name.Contains(':');

    private string BatchPath(string name)
    {
        if (!BatchName(name)) throw new InvalidDataException("请选择当前工区的装配记录。");
        var folder = Path.Combine(DirectoryPath, name);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("装配目录为链接，请在实际的装配目录内核对。");
        return folder;
    }

    private byte[] ReadManifest(string name) => File.ReadAllBytes(Path.Combine(BatchPath(name), "manifest.json"));

    private JsonDocument ParseManifest(byte[] bytes)
    {
        var doc = JsonDocument.Parse(bytes);
        try
        {
            var m = doc.RootElement;
            if (m.GetProperty("Schema").GetString() != BatchSchema || m.GetProperty("ProjectId").GetString() != projectId ||
                m.GetProperty("WorkareaId").GetString() != areaId || m.GetProperty("Status").GetString() is not ("DRAFT" or "FOR_SIGNATURE_REVIEW") ||
                m.GetProperty("Signed").GetBoolean())
                throw new InvalidDataException("该批次不属于本项目及工区，或状态不受支持。");
            return doc;
        }
        catch { doc.Dispose(); throw; }
    }

    private JsonDocument CheckedManifest(BasicReportBatch batch)
    {
        CheckContext();
        var bytes = ReadManifest(batch.Name);
        if (!batch.Readable || Digest(bytes) != batch.Revision)
            throw new IOException("装配清单不可用或打开后已变化，请重新打开装配记录。");
        return ParseManifest(bytes);
    }

    public string HistoryDirectory(BasicReportBatch batch)
    {
        using var manifest = CheckedManifest(batch);
        return BatchPath(batch.Name);
    }

    public BasicReportData ReadBatch(BasicReportBatch batch)
    {
        using var manifest = CheckedManifest(batch);
        string path = Path.Combine(BatchPath(batch.Name), SnapshotName);
        var current = File.ReadAllBytes(path);
        var m = manifest.RootElement;
        if (!Matches(m, "DataSha256", Digest(current)))
            throw new InvalidDataException("采用快照与清单不一致，请核对该批次。");
        var data = BasicReportData.Parse(Encoding.UTF8.GetString(current));
        if (m.TryGetProperty("ProjectRoot", out var old)) RestoreBatchPaths(data, old.GetString() ?? "");
        TransformPaths(data, value => SnapshotFilePath(value, Path.GetDirectoryName(path)!));
        return data;
    }

    private static bool Matches(JsonElement manifest, string key, string value) => value.Length == 64 &&
        manifest.TryGetProperty(key, out var expected) && string.Equals(expected.GetString(), value, StringComparison.OrdinalIgnoreCase);
}
