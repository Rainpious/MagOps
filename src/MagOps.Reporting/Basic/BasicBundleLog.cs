using System.Text;
using System.Text.Json;

namespace MagOps.Reporting;

public sealed partial class BasicReportStore
{
    // A receipt belongs to the project, outside the immutable batch and outside the ZIP.
    // Never reopen a destination from the log. Verification requires a file selected now.
    private sealed record BundleLog(string Schema, string Batch, string Revision, DateTimeOffset ExportedUtc,
        string Output, string Sha256, int Entries, bool Signed);
    private const string BundleSchema = "magops-basic-report-export-1";

    private string LogDirectory => Path.Combine(DirectoryPath, "独立包记录");

    private void CommitBundle(string temporary, string target, BasicReportBatch batch, BasicBundleCheck result,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var manifest = CheckedManifest(batch);
        Directory.CreateDirectory(LogDirectory);
        if ((File.GetAttributes(LogDirectory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("独立包记录目录为链接，请核对项目保存位置。");
        var record = new BundleLog(BundleSchema, batch.Name, batch.Revision, DateTimeOffset.UtcNow,
            ProjectRelative(root, target), result.Sha256, result.Entries, false);
        string receipt = Path.Combine(LogDirectory, $"{record.Revision}_{record.ExportedUtc:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}.json");
        string staged = receipt + ".tmp";
        bool own = false;
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                own = true;
                JsonSerializer.Serialize(stream, record, BasicReportData.Json);
                stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, target);
            try { File.Move(staged, receipt); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                own = false;
                throw new IOException("独立包已另存，登记未完成。请保留登记临时文件并在历次装配核对 ZIP。\n" +
                    target + "\n" + staged, ex);
            }
            own = false;
        }
        finally { if (own) TryCleanup(() => File.Delete(staged)); }
    }

    private string BundleHistory(BasicReportBatch batch, string? current = null)
    {
        if (!Directory.Exists(LogDirectory)) return current == null ? "" : "无该批次的独立包导出记录。";
        var report = new StringBuilder();
        bool matches = false;
        try
        {
            if ((File.GetAttributes(LogDirectory) & FileAttributes.ReparsePoint) != 0)
                return "独立包登记目录为链接，未读取登记。";
            foreach (var file in Directory.EnumerateFiles(LogDirectory, batch.Revision + "_*.json").OrderDescending())
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                {
                    report.AppendLine("跳过链接形式的登记记录。");
                    continue;
                }
                BundleLog? record;
                try { record = JsonSerializer.Deserialize<BundleLog>(File.ReadAllBytes(file), BasicReportData.Json); }
                catch (Exception ex) when (HistoryError(ex)) { report.AppendLine("存在不可读取的独立包记录。"); continue; }
                if (record?.Schema != BundleSchema || record.Batch != batch.Name || record.Revision != batch.Revision ||
                    record.Signed || record.Sha256 is not { Length: 64 } || !record.Sha256.All(Uri.IsHexDigit) ||
                    string.IsNullOrWhiteSpace(record.Output) || record.Entries < 1)
                {
                    report.AppendLine("存在不完整或归属不符的独立包记录。");
                    continue;
                }
                if (record.Sha256 == current) matches = true;
                report.AppendLine($"{record.ExportedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}　{record.Entries} 个文件　{record.Output}");
                report.AppendLine("SHA-256　" + record.Sha256);
            }
        }
        catch (Exception ex) when (HistoryError(ex)) { report.AppendLine("导出登记暂不可读。"); }
        if (current != null)
            return matches ? "整包指纹与本批导出记录一致。" :
                report.Length == 0 ? "未找到对应导出记录，已按装配清单核对包内文件。" :
                "包内文件一致，整包指纹未匹配到原导出记录。请核实是否重新压缩。";
        return report.Length == 0 ? "" : "本批导出记录（仅显示登记，未读取导出位置）" + Environment.NewLine + report;
    }
}
