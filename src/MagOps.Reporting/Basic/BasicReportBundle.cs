using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MagOps.Reporting;

public sealed record BasicBundleFile(string Name, string Sha256, long? Length = null);
public sealed record BasicBundleCheck(string Path, string Sha256, int Entries, string Details);

public sealed partial class BasicReportStore
{
    internal const string AttachmentFolder = "附件";

    private static void StageAttachments(BasicPreview plan, string output, List<string> created)
    {
        if (plan.Prepared.Count == 0) return;
        string folder = Path.Combine(output, AttachmentFolder);
        Directory.CreateDirectory(folder);
        foreach (var item in plan.Prepared)
        {
            string file = Path.Combine(folder, item.Info.Name);
            using (var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created.Add(file);
                if (item.Content != null) target.Write(item.Content);
                else
                {
                    using var source = File.OpenRead(item.Source);
                    source.CopyTo(target);
                }
            }
            if (new FileInfo(file).Length != item.Info.Length || !string.Equals(FileRevision(file), item.Info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("随附文件在保存期间发生变化，请重新核对 " + item.Info.Name);
        }
    }

    private static BasicAttachmentInfo[] SavedAttachments(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("Attachments", out var entries)) return [];
        var items = entries.Deserialize<BasicAttachmentInfo[]>(BasicReportData.Json)
            ?? throw new InvalidDataException("无法读取随附资料清单。");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item == null) throw new InvalidDataException("随附资料记录为空。");
            ReportAttachment.ValidateName(item.Name);
            if (!seen.Add(item.Name.Normalize()) || item.Length < 1 || item.Rows is <= 0 ||
                item.Sha256 is not { Length: 64 } || !item.Sha256.All(Uri.IsHexDigit) ||
                item.Kind != ReportAttachment.FileKind && !ReportAttachment.Tables.Contains(item.Kind))
                throw new InvalidDataException("随附资料清单中存在不完整文件或重名。");
        }
        return items;
    }

    public IReadOnlyList<BasicBundleFile> BundleFiles(BasicReportBatch batch)
    {
        using var manifest = CheckedManifest(batch);
        var m = manifest.RootElement;
        bool candidate = m.GetProperty("Status").GetString() == "FOR_SIGNATURE_REVIEW";
        if (candidate != batch.Name.StartsWith("签审候选_", StringComparison.Ordinal) ||
            candidate && (m.GetProperty("Issues").GetArrayLength() != 0 || !m.GetProperty("WordPagination").GetBoolean()))
            throw new InvalidDataException("批次类型或待核状态不一致，未生成独立包。");
        string key = candidate ? "Candidate" : "Review";
        string file = candidate ? CandidateName : ReviewName;
        var plan = new List<BasicBundleFile>();
        void Add(string name, string? sha, long? length = null)
        {
            if (sha is not { Length: 64 } || !sha.All(Uri.IsHexDigit))
                throw new InvalidDataException("批次文件缺少完整指纹，请核对 " + name);
            plan.Add(new(name, sha, length));
        }
        Add(file, m.GetProperty(key + "Sha256").GetString());
        if (m.TryGetProperty(key + "PdfSha256", out var pdf) && pdf.ValueKind != JsonValueKind.Null)
            Add(Path.ChangeExtension(file, ".pdf"), pdf.GetString());
        var saved = SavedAttachments(m);
        var chosen = ReadBatch(batch).Attachments;
        if (chosen.Count != saved.Length || chosen.Where((a, i) => a.Name != saved[i].Name || a.Kind != saved[i].Kind ||
            a.Kind == ReportAttachment.FileKind && a.Sha256 != saved[i].Sha256).Any())
            throw new InvalidDataException("本批尚有附件缺失、重名或未完整保存，请补齐资料后重新装配。");
        foreach (var item in saved)
            Add(AttachmentFolder + "/" + item.Name, item.Sha256, item.Length);
        return plan.AsReadOnly();
    }

    // Use a closed list of files recorded for this batch. Never enumerate a directory
    // into the archive, and never follow the current source paths from the working copy.
    public BasicBundleCheck ExportBundle(BasicReportBatch batch, string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string target = Path.GetFullPath(destination);
        string destinationFolder = Path.GetDirectoryName(target) ?? throw new InvalidDataException("请选择独立包的保存目录。");
        if (!Path.GetExtension(target).Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(target).Contains(':') || !Directory.Exists(destinationFolder))
            throw new InvalidDataException("请在已有目录中选择新的 ZIP 文件名。");
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("目标已存在，请选择新的 ZIP 文件名。");
        var entries = BundleFiles(batch);
        string dir = BatchPath(batch.Name);
        if (Inside(dir, target)) throw new InvalidDataException("请将独立包保存到本批次目录之外。");
        if (batch.Name.StartsWith("签审候选_", StringComparison.Ordinal)) dir = Path.Combine(dir, "签审");
        string temp = Path.Combine(destinationFolder, ".magops_" + Guid.NewGuid().ToString("N") + ".tmp");
        bool owned = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                owned = true;
                using var zip = new ZipArchive(file, ZipArchiveMode.Create, false, Encoding.UTF8);
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    var input = Path.Combine(dir, entry.Name);
                    foreach (string path in new[] { dir, Path.GetDirectoryName(input)!, input })
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException("不能通过链接导出批次文件，请核对 " + entry.Name);
                    if (entry.Name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                        BasicWordDocument.CheckForPagination(File.ReadAllBytes(input));
                    using var source = File.OpenRead(input);
                    using var output = zip.CreateEntry(entry.Name, CompressionLevel.Fastest).Open();
                    CopyAndCheck(source, output, entry, token);
                }
            }
            var result = CheckBundle(batch, temp, token);
            CommitBundle(temp, target, batch, result, token);
            owned = false;
            return result with { Path = target };
        }
        finally { if (owned) TryCleanup(() => File.Delete(temp)); }
    }

    public BasicBundleCheck VerifyBundle(BasicReportBatch batch, string archive, CancellationToken token = default)
    {
        var result = CheckBundle(batch, archive, token);
        return result with { Details = result.Details + Environment.NewLine + BundleHistory(batch, result.Sha256) };
    }

    private BasicBundleCheck CheckBundle(BasicReportBatch batch, string archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var required = BundleFiles(batch).ToDictionary(e => e.Name, StringComparer.Ordinal);
        using var file = File.OpenRead(archive);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, true, Encoding.UTF8);
        var details = new StringBuilder();
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!required.Remove(entry.FullName, out var record) || entry.Length == 0 ||
                (entry.ExternalAttributes & 0x400) != 0 || ((uint)entry.ExternalAttributes >> 16 & 0xf000) == 0xa000)
                throw new InvalidDataException("独立包含多余、空白、链接或重复文件，请核对 " + entry.FullName);
            using var input = entry.Open();
            CopyAndCheck(input, Stream.Null, record, token);
            details.AppendLine($"一致　{record.Name}　{entry.Length} 字节");
        }
        if (required.Count > 0) throw new InvalidDataException("独立包缺少 " + string.Join("、", required.Keys));
        using var recheck = CheckedManifest(batch);
        file.Position = 0;
        string digest = Convert.ToHexString(SHA256.HashData(file));
        return new(Path.GetFullPath(archive), digest, zip.Entries.Count, details.ToString());
    }

    private static void CopyAndCheck(Stream input, Stream output, BasicBundleFile entry, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = input.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            total += n;
            if (entry.Length is { } limit && total > limit) throw new InvalidDataException("附件长度超出登记值 " + entry.Name);
            hash.AppendData(buffer, 0, n);
            output.Write(buffer, 0, n);
        }
        if (total == 0 || entry.Length != null && entry.Length != total ||
            !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("批次文件与装配时记录不符，请核对 " + entry.Name);
    }
}
