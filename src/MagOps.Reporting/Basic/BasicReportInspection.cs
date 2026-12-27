using System.Text;
using System.Text.Json;

namespace MagOps.Reporting;

public sealed partial class BasicReportStore
{
    // The saved bytes and today's source files answer two different questions. A changed
    // upstream source never by itself invalidates the historical report snapshot.
    public BasicBatchInspection InspectBatch(BasicReportBatch batch, BasicReportData? current = null,
        bool inspectSources = false, CancellationToken cancellation = default)
    {
        using var manifest = CheckedManifest(batch);
        var m = manifest.RootElement;
        var folder = BatchPath(batch.Name);
        var report = new StringBuilder();
        int fileCount = 0, fileChanges = 0, sourceCount = 0, sourceChanges = 0;
        bool snapshot = CheckFile(SnapshotName, "DataSha256");
        CheckFile(ReviewName, "ReviewSha256");
        if (m.TryGetProperty("ReviewPdfSha256", out var reviewPdf) && reviewPdf.ValueKind != JsonValueKind.Null)
            CheckFile(Path.ChangeExtension(ReviewName, ".pdf"), "ReviewPdfSha256");
        if (m.TryGetProperty("CandidatePdfSha256", out var candidatePdf) && candidatePdf.ValueKind != JsonValueKind.Null)
            CheckFile(Path.Combine("签审", Path.ChangeExtension(CandidateName, ".pdf")), "CandidatePdfSha256");
        if (m.TryGetProperty("ChecklistSha256", out _)) CheckFile(ListName, "ChecklistSha256");
        else report.AppendLine("旧批次未登记装配检查清单的指纹。");
        if (!string.IsNullOrEmpty(m.GetProperty("PreviousWord").GetString())) CheckFile(PriorName, "PreviousWord");
        if (m.GetProperty("Status").GetString() == "FOR_SIGNATURE_REVIEW")
            CheckFile(Path.Combine("签审", CandidateName), "CandidateSha256");

        foreach (var attachment in SavedAttachments(m))
        {
            string path = Path.Combine(AttachmentFolder, attachment.Name);
            CheckFile(path, "", attachment.Sha256);
            if (m.GetProperty("Status").GetString() == "FOR_SIGNATURE_REVIEW")
                CheckFile(Path.Combine("签审", path), "", attachment.Sha256);
        }
        if (snapshot && current != null)
        {
            try
            {
                var saved = ReadBatch(batch);
                report.AppendLine().AppendLine(BasicReportComparison.Describe(current, saved));
            }
            catch (Exception ex) when (HistoryError(ex))
            {
                snapshot = false;
                report.AppendLine("采用快照暂不可读　" + ex.Message);
            }
        }
        if (inspectSources)
        {
            string recordedRoot = m.TryGetProperty("ProjectRoot", out var parent) ? parent.GetString() ?? "" : "";
            var checkedSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            report.AppendLine().AppendLine("当前来源与当时记录的文件指纹对照");
            foreach (var row in m.GetProperty("Sources").EnumerateArray())
            {
                cancellation.ThrowIfCancellationRequested();
                sourceCount++;
                string role = row.GetProperty("Role").GetString() ?? "";
                string path = row.GetProperty("Path").GetString() ?? "";
                string result;
                try
                {
                    path = SnapshotFilePath(RestoreBatchPath(path, recordedRoot), folder);
                    if (!checkedSources.TryGetValue(path, out var sha))
                        checkedSources[path] = sha = FileRevision(path);
                    result = sha.Length == 0 ? "缺失" : Matches(row, "Sha256", sha) ? "一致" : "已变化";
                }
                catch (Exception ex) when (HistoryError(ex)) { result = "无法核对　" + ex.Message; }
                if (result != "一致") sourceChanges++;
                string display = path;
                if (Path.IsPathFullyQualified(path) && !result.StartsWith("无法核对", StringComparison.Ordinal) && Inside(root, path))
                    display = "项目内　" + ProjectRelative(root, path);
                report.AppendLine(result + "　" + role).AppendLine("    " + display);
            }
            var packages = InspectHistoricalPackages(m, checkedSources.Keys, report, cancellation);
            sourceCount += packages.Count;
            sourceChanges += packages.Changes;
        }
        cancellation.ThrowIfCancellationRequested();
        using var final = CheckedManifest(batch);
        var exported = BundleHistory(batch);
        if (exported.Length > 0) report.AppendLine().AppendLine(exported);
        string totals = $"批次文件共 {fileCount} 个，{fileChanges} 个需核对。" +
            (inspectSources ? $"来源引用共 {sourceCount} 项，{sourceChanges} 项需核对。" : "本次未读取外部来源。");
        return new(fileCount, fileChanges, sourceCount, sourceChanges, snapshot, totals + Environment.NewLine + report);

        bool CheckFile(string name, string property, string? expected = null)
        {
            cancellation.ThrowIfCancellationRequested();
            fileCount++;
            string result;
            try
            {
                var path = Path.Combine(folder, name);
                var sha = FileRevision(path);
                bool matches = expected == null ? Matches(m, property, sha) : string.Equals(sha, expected, StringComparison.OrdinalIgnoreCase);
                result = sha.Length == 0 ? "缺失" : matches ? "一致" : "已变化";
            }
            catch (Exception ex) when (HistoryError(ex)) { result = "无法核对　" + ex.Message; }
            report.AppendLine(result + "　" + name);
            if (result == "一致") return true;
            fileChanges++;
            return false;
        }
    }
}

public static class BasicReportComparison
{
    // Detail groups retain authoring order because row order changes tables and figures.
    public static string Describe(BasicReportData current, BasicReportData saved)
    {
        var lines = new List<string>();
        foreach (var field in BasicFields.All)
        {
            var now = current[field.Key].ReplaceLineEndings("\n");
            var then = saved[field.Key].ReplaceLineEndings("\n");
            if (now == then) continue;
            lines.Add(field.Label);
            lines.Add("    当前　" + Display(now));
            lines.Add("    本批　" + Display(then));
        }
        Add("范围拐点", current.Corners, saved.Corners);
        Add("人员", current.People, saved.People);
        Add("仪器设备", current.Instruments, saved.Instruments);
        Add("检查线设计", current.DesignLines, saved.DesignLines);
        Add("逐线统计", current.Lines, saved.Lines);
        Add("统计批次", current.Metrics, saved.Metrics);
        Add("静态试验", current.Trials, saved.Trials);
        Add("重复线", current.Repeats, saved.Repeats);
        Add("成图批次", current.MapRecords, saved.MapRecords);
        Add("图件", current.Plates, saved.Plates);
        Add("共用资料", current.Shared, saved.Shared);
        Add("采用来源", current.Evidence, saved.Evidence);
        Add("随附资料", current.Attachments, saved.Attachments);
        if (JsonSerializer.Serialize(current.CrossingSelection) != JsonSerializer.Serialize(saved.CrossingSelection))
            lines.Add("联络线交点及核定记录不同");
        if (current.RepeatSelection != saved.RepeatSelection) lines.Add("重复线点对记录不同");
        if (current.SharedReviewed != saved.SharedReviewed) lines.Add("共用资料核对状态不同");
        return lines.Count == 0 ? "当前字典与本批采用值一致。" : "当前编辑值与本批采用值的差异" + Environment.NewLine +
            string.Join(Environment.NewLine, lines);
        static string Display(string text) => text.Length == 0 ? "（空）" : text.ReplaceLineEndings("　");
        void Add<T>(string name, List<T> now, List<T> then)
        {
            if (now.Count == then.Count && JsonSerializer.Serialize(now, BasicReportData.Json) == JsonSerializer.Serialize(then, BasicReportData.Json))
                return;
            lines.Add($"{name}内容或顺序不同　当前 {now.Count} 行，本批 {then.Count} 行");
        }
    }
}
