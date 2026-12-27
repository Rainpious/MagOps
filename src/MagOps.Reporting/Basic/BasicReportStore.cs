using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MagOps.Infrastructure.Storage;

namespace MagOps.Reporting;

public sealed class BasicPreview
{
    internal BasicPreview(BasicReportStore owner, BasicReportData data, string previous, string? revision, BasicWordResult result, BasicLayout layout,
        IReadOnlyList<BasicPackageSource> packages)
    {
        Owner = owner; Data = data.ToJson(); Previous = previous; Revision = revision; Word = result.Document;
        Issues = layout.Issues.Distinct().ToArray(); Changes = result.Changes.AsReadOnly();
        Figures = layout.Figures.AsReadOnly();
        Notices = BasicRepeatReview.Difference(data) is { } note ? [note] : [];
        WordEdits = result.WordEdits.AsReadOnly(); Sources = layout.Sources.Distinct().ToArray();
        MissingFiles = layout.MissingFiles.ToArray();
        Packages = packages;
        Prepared = layout.Prepared.AsReadOnly();
        Attachments = Prepared.Select(a => a.Info).ToList().AsReadOnly();
    }
    internal BasicReportStore Owner { get; }
    internal string Data { get; }
    internal string Previous { get; }
    internal string? Revision { get; }
    internal byte[] Word { get; }
    internal string[] MissingFiles { get; }
    public IReadOnlyList<BasicIssue> Issues { get; }
    public IReadOnlyList<string> Notices { get; }
    public IReadOnlyList<BasicChange> Changes { get; }
    public IReadOnlyList<ReportSource> Sources { get; }
    internal IReadOnlyList<PreparedAttachment> Prepared { get; }
    public IReadOnlyList<BasicAttachmentInfo> Attachments { get; }
    public IReadOnlyList<BasicPackageSource> Packages { get; }
    public IReadOnlyList<BasicFigure> Figures { get; }
    public IReadOnlyDictionary<string, string> WordEdits { get; }
    public BasicReportData AdoptedData() => BasicReportData.Parse(Data);
    public bool HasConflicts => Changes.Any(c => c.Conflict);
    public bool CanSubmit => Issues.Count == 0 && !HasConflicts;
    public bool IsNew => Previous.Length == 0;
    public string Describe() => string.Join(Environment.NewLine, new[]{
        $"基础成果版 · 五章　{Issues.Count} 项待核　{Changes.Count} 处变动",
        CanSubmit ? "可生成签审候选稿，仍需人工核对签审。" : "可保存审阅稿。签审前请处理以下问题。",
        "", "一、待核位置" }.Concat(Issues.Select(i => i.ToString()))
        .Concat(Notices.Select(s => "口径对照　" + s))
        .Concat(["", "二、本次装配"])
        .Concat(Changes.Select(c => $"{c.Position}　{c.Action}"))
        .Concat(["", "三、插图与批次"]).Concat(Figures.Select(f => $"{f.Caption}　{f.Batch}"))
        .Concat(["", "四、输入文件"]).Concat(Sources.Select(s => $"{s.Role}　{s.Path}　{s.Sha256}"))
        .Concat(Packages.Select(p => $"外部成果包　{p.ManifestPath}　{p.Summary}　复核记录 {p.ReviewId}"))
        .Concat(Attachments.Count == 0 ? [] : new[] { "", "随附资料" }.Concat(Attachments.Select(a => $"附件/{a.Name}　{a.Length} 字节　{a.Sha256}")))
        .Concat(["", "五、项目共用资料"]).Concat(AdoptedData().Shared.Select(s => $"{s.Label}　{s.Source}　{(s.RetainedAfterLoss ? "保留历史值" : s.ReviewedValue != null ? "保留已采用值" : "采用来源值")}")));
}

public sealed record BasicSavedReport(string Workfile, string Batch, string Checklist, string? Candidate)
{
    public string? ReviewPdf { get; init; }
    public string? CandidatePdf { get; init; }
}

public sealed partial class BasicReportStore
{
    private readonly string root, area, areaId, projectId;
    private string? revision;
    public string DirectoryPath { get; }
    public string Workfile => Path.Combine(DirectoryPath, "基础成果报告_工作稿.docx");
    public string DataPath => Path.Combine(DirectoryPath, "报告采用字典.json");
    public string WorkareaId => areaId;
    private sealed record Envelope(string ProjectId, string WorkareaId, BasicReportData Report, bool ProjectRelativePaths = false);

    public BasicReportStore(string root, string area, string areaId)
    {
        this.root = Path.GetFullPath(root);
        this.area = area;
        this.areaId = areaId;
        projectId = WordWorkfilePackage.Context(root, area, areaId).ProjectId;
        DirectoryPath = Path.Combine(ReportInputStore.DirectoryFor(root, area), "基础成果报告");
    }

    private void CheckContext()
    {
        if (WordWorkfilePackage.Context(root, area, areaId).ProjectId != projectId ||
            !string.Equals(DirectoryPath, Path.Combine(ReportInputStore.DirectoryFor(root, area), "基础成果报告"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("项目、工区或报告保存位置已变更，请重新打开基础成果版。");
    }

    public BasicReportData Load(ReportInputs? initial = null)
    {
        CheckContext();
        if (!File.Exists(DataPath))
        {
            revision = "";
            return BasicReportAdoption.Seed(initial ?? new());
        }
        var bytes = File.ReadAllBytes(DataPath);
        var saved = JsonSerializer.Deserialize<Envelope>(bytes, BasicReportData.Json);
        if (saved?.ProjectId != projectId || saved.WorkareaId != areaId || saved.Report == null)
            throw new InvalidDataException("基础成果版字典不属于当前工区或内容为空。");
        var validated = BasicReportData.Parse(saved.Report.ToJson());
        if (saved.ProjectRelativePaths) TransformPaths(validated, ExpandProjectPath);
        revision = Digest(bytes);
        return validated;
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string FileRevision(string path) => File.Exists(path) ? ReportSnapshotBuilder.Hash(path) : "";
    private void CheckRevision()
    {
        CheckContext();
        if (revision == null || revision != FileRevision(DataPath))
            throw new IOException("报告字典已在另一处修改，请重开并核对后保存。");
    }

    public void Save(BasicReportData data)
    {
        using var guard = WorkspaceFileLock.AcquireForRoot(root);
        CheckRevision();
        SaveCore(data);
    }

    private void SaveCore(BasicReportData data)
    {
        Directory.CreateDirectory(DirectoryPath);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(projectId, areaId, ForStorage(data), ProjectRelativePaths: true), BasicReportData.Json);
        if (revision == Digest(bytes)) return;
        string tmp = DataPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            if (revision == "") File.Move(tmp, DataPath);
            else File.Replace(tmp, DataPath, DataPath + ".bak");
            revision = Digest(bytes);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public BasicPreview Preview(BasicReportData data, BasicGraphRenderer? renderer = null, bool restoreAutomatic = false)
    {
        CheckRevision();
        BasicReportData snapshot = BasicReportData.Parse(data.ToJson());
        foreach (var metric in snapshot.Metrics) metric.CheckAdoptedChannel(snapshot);
        byte[]? prior = null;
        if (File.Exists(Workfile))
        {
            using var source = WordWorkfilePackage.ReadSaved(Workfile);
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            prior = buffer.ToArray();
        }
        string[] crossings = CrossingIssues(snapshot).Distinct().ToArray();
        var layout = new BasicLayout(this, snapshot, renderer, BasicWordDocument.PreviousImages(prior), crossings.Length == 0);
        foreach (string warning in crossings) layout.Issues.Add(new("联络线交点", warning));
        if (snapshot.Shared.Count > 0 && !snapshot.SharedReviewed)
            layout.Issues.Add(new("共用资料", "请在“选择项目共用资料”中核对预选的资料和适用范围。"));
        foreach (string warning in SurveyChanges(snapshot))
            layout.Issues.Add(new("正式测线来源", warning));
        foreach (string change in SharedChanges(snapshot))
            layout.Issues.Add(new("共用资料来源", change));
        var packages = PackagesFor(layout.Sources.Select(s => s.Path));
        foreach (var p in packages.Where(p => p.Problem.Length > 0))
            layout.Issues.Add(new("外部成果包来源", p.Problem + "　" + p.ManifestPath));
        var result = BasicWordDocument.Render(projectId, areaId, snapshot, layout, prior, restoreAutomatic);
        return new(this, snapshot, prior == null ? "" : Digest(prior), revision, result, layout, packages);
    }

    private void Verify(BasicPreview plan)
    {
        if (!ReferenceEquals(plan.Owner, this) || revision != plan.Revision)
            throw new InvalidDataException("报告预览已过期或属于其他工区，请重新检查。");
        CheckRevision();
        if (FileRevision(Workfile) != plan.Previous)
            throw new IOException("Word 工作稿已修改，请先保存并关闭，再核对本次差异。");
        var data = plan.AdoptedData();
        if (!CrossingIssues(data).Distinct().SequenceEqual(plan.Issues.Where(i => i.Location == "联络线交点").Select(i => i.Message)))
            throw new IOException("预览后交点资料或配套身份发生变化，请重新核对。");
        if (!SurveyChanges(data).Distinct().SequenceEqual(plan.Issues.Where(i => i.Location == "正式测线来源").Select(i => i.Message)))
            throw new IOException("预览后正式测线来源已发生变化，请重新核对。");
        if (!SharedChanges(data).SequenceEqual(plan.Issues.Where(i => i.Location == "共用资料来源").Select(i => i.Message)))
            throw new IOException("预览后项目共用资料已发生变化，请重新核对。");
        if (!PackagesFor(plan.Sources.Select(s => s.Path)).SequenceEqual(plan.Packages))
            throw new IOException("预览后引用的外部成果包或复核记录已变化，请重新检查装配。");
        if (plan.MissingFiles.Any(File.Exists))
            throw new IOException("预览时缺失的图件或来源现已可用，请重新检查装配。");
        foreach (var s in plan.Sources)
            if (FileRevision(s.Path) != s.Sha256) throw new IOException("预览后来源变化，请重新核对：" + s.Role);
    }

    // Generate into a fresh version. The active Word file is replaced only after all the
    // independently readable review files and, when requested, the candidate are complete.
    public BasicSavedReport Apply(BasicPreview plan, bool candidate = false, bool replaceConflicts = false,
        Action<string>? paginate = null, bool acceptNotices = false, Func<string, string, int>? paginatePdf = null)
    {
        if (paginate != null && paginatePdf != null)
            throw new ArgumentException("Word 分页与同时输出 PDF 只能选用一种处理方式。");
        bool paginated = paginate != null || paginatePdf != null;
        if (plan.HasConflicts && !replaceConflicts)
            throw new InvalidOperationException("Word 与字典同时修改了同一位置。请读回人工内容或逐项核对覆盖范围。");
        if (candidate && !plan.CanSubmit)
            throw new InvalidOperationException("签审候选稿仍有未核内容，请先保存审阅稿并检查缺项。");
        if (candidate && plan.Notices.Count > 0 && !acceptNotices)
            throw new InvalidOperationException("请先核实口径对照提示，确认本次采用数值后再生成签审候选稿。");
        Verify(plan);
        if (candidate && !paginated)
            throw new InvalidOperationException("签审候选稿需先更新并复核目录页码。可先保存审阅稿，随后在装有 Word 的电脑核对分页。");
        if (paginated) BasicWordDocument.CheckForPagination(plan.Word);
        var data = BasicReportData.Parse(plan.Data);
        string batchName = (candidate ? "签审候选_" : "审阅_") + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + Guid.NewGuid().ToString("N")[..6];
        string stage = Path.Combine(DirectoryPath, ".准备_" + batchName);
        string batch = Path.Combine(DirectoryPath, batchName);
        string review = Path.Combine(stage, ReviewName);
        string? destination = candidate ? Path.Combine(stage, "签审", CandidateName) : null;
        string? reviewPdf = paginatePdf == null ? null : Path.ChangeExtension(review, ".pdf");
        string? candidatePdf = paginatePdf == null || destination == null ? null : Path.ChangeExtension(destination, ".pdf");
        if (Directory.Exists(stage) || Directory.Exists(batch)) throw new IOException("批次已存在，请重新装配。");
        var stagedAttachments = new List<string>();
        Directory.CreateDirectory(stage);
        try
        {
            File.WriteAllBytes(review, plan.Word);
            byte[]? candidateBytes = null;
            if (destination != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                candidateBytes = BasicWordDocument.Candidate(plan.Word);
                File.WriteAllBytes(destination, candidateBytes);
            }
            int? Render(string file, string? pdf, byte[] expected, bool isCandidate)
            {
                if (!paginated)
                {
                    BasicWordDocument.ClearLastEditor(file);
                    return null;
                }
                int? pages = null;
                if (pdf == null) paginate!(file);
                else
                {
                    pages = paginatePdf!(file, pdf);
                    CheckPdf(pdf, pages.Value);
                }
                BasicWordDocument.ClearLastEditor(file);
                var actual = File.ReadAllBytes(file);
                BasicWordDocument.Validate(actual, false);
                BasicWordDocument.VerifyPagination(actual, isCandidate);
                BasicWordDocument.VerifyPaginatedContent(expected, actual);
                return pages;
            }
            int? reviewPages = Render(review, reviewPdf, plan.Word, false);
            int? candidatePages = destination == null ? null : Render(destination, candidatePdf, candidateBytes!, true);
            StageAttachments(plan, stage, stagedAttachments);
            if (destination != null) StageAttachments(plan, Path.GetDirectoryName(destination)!, stagedAttachments);
            File.WriteAllText(Path.Combine(stage, ListName), plan.Describe(), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(stage, SnapshotName), plan.Data, new UTF8Encoding(false));
            var evidence = new
            {
                Schema = BatchSchema,
                ProjectId = projectId,
                WorkareaId = areaId,
                ProjectRoot = root,
                CreatedUtc = DateTimeOffset.UtcNow,
                Status = candidate ? "FOR_SIGNATURE_REVIEW" : "DRAFT",
                Signed = false,
                WordPagination = paginated,
                ReviewPdfSha256 = reviewPdf == null ? null : FileRevision(reviewPdf),
                CandidatePdfSha256 = candidatePdf == null ? null : FileRevision(candidatePdf),
                ReviewPdfWordPages = reviewPages,
                CandidatePdfWordPages = candidatePages,
                PreviousWord = plan.Previous,
                ReviewSha256 = FileRevision(review),
                CandidateSha256 = destination == null ? null : FileRevision(destination),
                DataSha256 = FileRevision(Path.Combine(stage, SnapshotName)),
                ChecklistSha256 = FileRevision(Path.Combine(stage, ListName)),
                plan.Issues,
                plan.Notices,
                NoticesAcknowledged = candidate && plan.Notices.Count > 0 && acceptNotices,
                plan.Changes,
                plan.Sources,
                plan.Packages,
                plan.Figures,
                plan.Attachments,
                WordOverrides = plan.WordEdits.Keys,
                ReplacementConfirmed = replaceConflicts
            };
            File.WriteAllText(Path.Combine(stage, "manifest.json"), JsonSerializer.Serialize(evidence, BasicReportData.Json));
            Commit(plan, data, stage, batch, review, evidence.ReviewSha256);
            return new(Workfile, batch, Path.Combine(batch, ListName),
                destination == null ? null : Path.Combine(batch, "签审", CandidateName))
            {
                ReviewPdf = reviewPdf == null ? null : Path.Combine(batch, Path.GetFileName(reviewPdf)),
                CandidatePdf = candidatePdf == null ? null : Path.Combine(batch, "签审", Path.GetFileName(candidatePdf))
            };
        }
        catch
        {
            // Delete only files created for this attempt. Keep a prior Word copy or other
            // recovery evidence if the filesystem prevented a complete rollback.
            if (Directory.Exists(stage) && !File.Exists(Path.Combine(stage, PriorName)))
            {
                foreach (var file in stagedAttachments) TryCleanup(() => File.Delete(file));
                if (plan.Prepared.Count > 0)
                {
                    TryCleanup(() => Directory.Delete(Path.Combine(stage, AttachmentFolder)));
                    if (destination != null) TryCleanup(() => Directory.Delete(Path.Combine(Path.GetDirectoryName(destination)!, AttachmentFolder)));
                }
                foreach (var item in new[] {review, destination, reviewPdf, candidatePdf, Path.Combine(stage,".working.docx"),
                             Path.Combine(stage,ListName),Path.Combine(stage,SnapshotName),Path.Combine(stage,"manifest.json")})
                    if (item != null) TryCleanup(() => File.Delete(item));
                if (destination != null) TryCleanup(() => Directory.Delete(Path.GetDirectoryName(destination)!));
                TryCleanup(() => Directory.Delete(stage));
            }
            throw;
        }
    }

    private static void TryCleanup(Action clean)
    {
        try { clean(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // Basic completeness checks only. Page count comes from Word, not from a PDF parser.
    private static void CheckPdf(string path, int pages)
    {
        if (pages < 1 || !File.Exists(path)) throw new InvalidDataException("Word 未生成可用的 PDF。");
        CheckPdfFile(path);
    }

    internal static void CheckPdfFile(string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> buffer = stackalloc byte[128];
        if (input.Length < buffer.Length) throw new InvalidDataException("PDF 文件不完整。");
        input.ReadExactly(buffer[..5]);
        if (!buffer[..5].SequenceEqual("%PDF-"u8)) throw new InvalidDataException("PDF 文件头不正确。");
        input.Seek(-buffer.Length, SeekOrigin.End);
        input.ReadExactly(buffer);
        if (!Encoding.ASCII.GetString(buffer).TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal))
            throw new InvalidDataException("PDF 缺少完整结束标记。");
    }

    private void Commit(BasicPreview plan, BasicReportData data, string stage, string batch, string review, string reviewHash)
    {
        using var guard = WorkspaceFileLock.AcquireForRoot(root);
        Verify(plan);
        string tmp = Path.Combine(stage, ".working.docx");
        string backup = Path.Combine(stage, PriorName);
        File.Copy(review, tmp, false);
        if (FileRevision(tmp) != reviewHash) throw new IOException("暂存审阅稿意外变化，请重新检查。");
        string? oldRevision = revision;
        bool swapped = false;
        try
        {
            using (var locked = plan.IsNew ? null : new FileStream(Workfile, FileMode.Open, FileAccess.Read, FileShare.Delete))
            {
                if (locked != null && WordWorkfilePackage.Fingerprint(locked) != plan.Previous)
                    throw new IOException("工作稿在保存时发生变化，请重新检查。");
                if (plan.IsNew) File.Move(tmp, Workfile);
                else File.Replace(tmp, Workfile, backup);
                swapped = true;
                SaveCore(data);
            }
            // Windows keeps the previous handle on the backup until the stream closes.
            Directory.Move(stage, batch);
        }
        catch (Exception failure) when (swapped)
        {
            try
            {
                if (FileRevision(Workfile) != reviewHash || FileRevision(DataPath) != revision)
                    throw new IOException("工作稿或字典又被其他程序修改。");
                if (revision != oldRevision)
                {
                    if (oldRevision == "") File.Delete(DataPath);
                    else if (FileRevision(DataPath + ".bak") == oldRevision) File.Replace(DataPath + ".bak", DataPath, null);
                    else throw new IOException("无法核实恢复用的字典备份。");
                    revision = oldRevision;
                }
                if (plan.IsNew) File.Delete(Workfile);
                else File.Replace(backup, Workfile, null);
            }
            catch (Exception recovery)
            {
                throw new IOException($"保存未完成。请保留并核对工作稿、字典及临时目录 {stage}。\n{recovery.Message}", failure);
            }
            throw;
        }
    }
}
