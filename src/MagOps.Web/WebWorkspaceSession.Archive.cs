using System.Security.Cryptography;
using System.Text.Json;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record WebArchivePaths(string Context, string[] Paths);
internal sealed record WebArchiveContext(string Context);
internal sealed record WebArchiveBoundary(string Context, string Path, string Revision, double? Meridian = null);
internal sealed record EditWebArtifact(string Context, string Path, string Revision, string? WorkareaId,
    string? Notes, bool? Selected, string? Role, string? Stage, string? Quality, string? Version);
internal sealed record ArchiveProgressSnapshot(RawImportProgress? Progress, RawImportBatchResult? Result, string? Error, bool Done);

internal sealed partial class WebWorkspaceSession
{
    private static readonly string[] ArtifactRoles = ["raw", "registry", "coordinate", "route", "route_result", "field", "processing",
        "derived", "figure", "report", "external_software", "project_management", "workarea", "other", "unclassified"];
    private static readonly string[] ArtifactStages = ["raw", "registry", "coordinate", "route", "field", "processing", "reporting",
        "gis", "project", "management", "derived", "unclassified"];
    private static readonly string[] ArtifactQuality = ["UNREVIEWED", "PASSED", "REVIEW_REQUIRED", "BLOCKED", "DEFERRED"];
    private readonly Dictionary<string, ArchiveJob> _archiveJobs = [];
    private bool _stopping;

    private sealed class ArchiveJob(string root) : IProgress<RawImportProgress>
    {
        private ArchiveProgressSnapshot _snapshot = new(null, null, null, false);
        private readonly CancellationTokenSource _cancellation = new();
        public string Root { get; } = root;
        public CancellationToken Token => _cancellation.Token;
        public ArchiveProgressSnapshot Read() => Volatile.Read(ref _snapshot);
        public void Report(RawImportProgress value) => Volatile.Write(ref _snapshot,
            new(value with { CurrentFile = Path.GetFileName(value.CurrentFile) }, null, null, false));
        public void Complete(RawImportBatchResult value) => Volatile.Write(ref _snapshot, new(Read().Progress, value, null, true));
        public void Fail(string message) => Volatile.Write(ref _snapshot, new(Read().Progress, null, message, true));
        public void Cancel() => _cancellation.Cancel();
    }

    public object ReadArchive(string context, string? scope, string? search, string? role, string? extension, bool missing, int offset)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            var areas = _workspaces.GetWorkareas(root).ToDictionary(area => area.WorkareaId, StringComparer.OrdinalIgnoreCase);
            var records = _artifacts.List(root);
            if (scope == "current") scope = _areaId;
            var query = records.AsEnumerable();
            if (scope == "project") query = query.Where(row => row.WorkareaAssignmentStatus == "PROJECT");
            else if (scope == "review") query = query.Where(row => row.WorkareaAssignmentStatus == "REVIEW_REQUIRED");
            else if (!string.IsNullOrEmpty(scope)) query = query.Where(row => row.WorkareaRef.Equals(scope, StringComparison.OrdinalIgnoreCase)
                && row.WorkareaAssignmentStatus == "ASSIGNED");
            if (!string.IsNullOrWhiteSpace(search))
            {
                string term = search.Trim();
                query = query.Where(row => row.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.Path.Contains(term, StringComparison.OrdinalIgnoreCase) || row.Notes.Contains(term, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(role)) query = query.Where(row => row.Role == role);
            if (!string.IsNullOrWhiteSpace(extension))
            {
                string[] extensions = extension.Split([',', ';', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(value => "." + value.TrimStart('*', '.')).ToArray();
                if (extensions.Length > 0 && !extensions.Contains("."))
                    query = query.Where(row => extensions.Contains(Path.GetExtension(row.Path), StringComparer.OrdinalIgnoreCase));
            }
            if (missing) query = query.Where(row => row.ScanStatus == "MISSING");
            var matching = query.OrderBy(row => row.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            var rows = matching.Skip(Math.Max(0, offset)).Take(100).Select(row =>
                PresentArtifact(row, areas.GetValueOrDefault(row.WorkareaRef)?.DisplayName)).ToArray();
            string? lastManifest = records.Where(row => row.SourceKind == "raw_import_manifest")
                .OrderByDescending(row => row.ModifiedAt, StringComparer.Ordinal).Select(row => row.Path).FirstOrDefault();
            var active = _archiveJobs.FirstOrDefault(item => SameProject(item.Value.Root, root) && !item.Value.Read().Done);
            return new
            {
                rows, total = matching.Length, lastManifest, activeJob = active.Key,
                areas = areas.Values.Select(area => new { id = area.WorkareaId, name = area.DisplayName }),
                roles = ArtifactRoles, stages = ArtifactStages, qualities = ArtifactQuality
            };
        }
    }

    public object SaveArtifact(EditWebArtifact request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var prior = RequireArtifact(root, request.Path);
            if (ArtifactRevision(prior) != request.Revision)
                throw new TieWebConflictException("资料已经修改，请刷新台账后再保存。");
            string? assignment = request.WorkareaId is null ? null : request.WorkareaId.Length == 0 ? "PROJECT" : "ASSIGNED";
            string? workarea = request.WorkareaId;
            if (assignment == "ASSIGNED")
                workarea = _workspaces.GetWorkareas(root).SingleOrDefault(x => x.WorkareaId == workarea)?.WorkareaId
                    ?? throw new InvalidDataException("请选择当前项目内已登记的工区。");
            ValidateChoice(request.Role, prior.Role, ArtifactRoles, "资料类型");
            ValidateChoice(request.Stage, prior.ProcessingStage, ArtifactStages, "处理阶段");
            ValidateChoice(request.Quality, prior.QualityStatus, ArtifactQuality, "质量状态");
            var row = _artifacts.Update(root, prior.Path, role: request.Role, selected: request.Selected,
                qualityStatus: request.Quality, processingStage: request.Stage, notes: request.Notes,
                versionLabel: request.Version, workareaRef: workarea, workareaAssignmentStatus: assignment);
            return PresentArtifact(row, _workspaces.GetWorkareas(root).FirstOrDefault(area => area.WorkareaId == row.WorkareaRef)?.DisplayName);
        }
    }

    public object ScanArchive(string context, bool withHash)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            return _artifacts.Scan(root, withHash);
        }
    }

    public object InspectPartialArchive(string context)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            string[] files = new RawMaterialImportService(_layout).FindPartialFiles(root, 500)
                .Select(path => Path.GetRelativePath(root, path)).ToArray();
            return new { files };
        }
    }

    public string ArchiveFile(string context, string relative)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            string archivePath = ResolveArchivePath(root, RequireArtifact(root, relative).Path);
            if (!File.Exists(archivePath)) throw new FileNotFoundException("归档文件缺失，请刷新台账。");
            return archivePath;
        }
    }

    public object BindArchivedBoundary(WebArchiveBoundary input)
    {
        lock (_gate)
        {
            CheckContext(input.Context);
            string root = RequireRoot();
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var area = RequireArea(root);
            var artifact = RequireArtifact(root, input.Path);
            if (ArtifactRevision(artifact) != input.Revision || artifact.WorkareaRef != area.WorkareaId ||
                artifact.WorkareaAssignmentStatus != "ASSIGNED")
                throw new TieWebConflictException("请重新选择当前工区内的边界资料。");
            string path = ResolveArchivePath(root, artifact.Path);
            using var stream = File.OpenRead(path);
            return ImportBoundary(input.Context, Path.GetFileName(path), stream, input.Meridian);
        }
    }

    public object StartArchive(string context, string[] paths, string? scratch = null)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            var area = RequireArea(root);
            if (_stopping) throw new InvalidOperationException("网页工作台正在关闭。");
            if (_archiveJobs.Values.Any(job => SameProject(job.Root, root) && !job.Read().Done))
                throw new InvalidOperationException("当前项目已有归档任务在运行。");
            string[] inputs = paths.Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetFullPath(path.Trim().Trim('"'))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (inputs.Length == 0) throw new InvalidDataException("请选择文件或填写本机路径。");
            string archiveTarget = _layout.ResolveOperationDirectory(root, "raw_import", area.Path);
            if (inputs.Any(path => Directory.Exists(path) &&
                (RouteProjectLocation.ContainsFile(path, archiveTarget) || SameProject(path, archiveTarget))))
                throw new InvalidDataException("源目录不能包含当前工区的归档输出目录。");

            var job = new ArchiveJob(root);
            string id = Guid.NewGuid().ToString("N");
            foreach (string expired in _archiveJobs.Where(item => item.Value.Read().Done).Select(item => item.Key)
                .Take(Math.Max(0, _archiveJobs.Count - 11)).ToArray())
                _archiveJobs.Remove(expired);
            _archiveJobs.Add(id, job);
            _ = Task.Run(() => RunArchiveAsync(job, area.WorkareaId, inputs, scratch));
            return new { id };
        }
    }

    public void PrepareStop()
    {
        lock (_gate)
        {
            if (_terrainInProgress is not null)
                throw new InvalidOperationException("请等待地形补齐完成或取消后再关闭。");
            if (_archiveJobs.Values.Any(job => !job.Read().Done))
                throw new InvalidOperationException("原始资料正在归档，请等待完成或取消归档后再关闭。");
            if (_oasisJob?.State.Status == "running")
                throw new InvalidOperationException("Oasis 正在成图，请等待完成或取消成图后再关闭。");
            DiscardPendingTerrain();
            _stopping = true;
        }
    }

    public object GetArchiveJob(string context, string id, bool cancel = false)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            if (!_archiveJobs.TryGetValue(id, out var job) || !SameProject(job.Root, root))
                throw new InvalidDataException("此归档任务不属于当前项目或已过期。");
            if (cancel && !job.Read().Done) job.Cancel();
            return job.Read();
        }
    }

    private async Task RunArchiveAsync(ArchiveJob job, string workareaId, string[] inputs, string? scratch)
    {
        try
        {
            string root = job.Root;
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var area = _workspaces.GetWorkareas(root).SingleOrDefault(x => x.WorkareaId == workareaId)
                ?? throw new InvalidDataException("导入的目标工区已不存在。");
            var hashes = _artifacts.List(root).Where(row => !string.IsNullOrWhiteSpace(row.Sha256) &&
                (row.Role == "raw" || row.SourceKind == "raw_import") &&
                row.Path.StartsWith(area.Path.TrimEnd('/', '\\').Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(root, row.Path)))
                .GroupBy(row => row.Sha256!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Path, StringComparer.OrdinalIgnoreCase);
            var result = await new RawMaterialImportService(_layout).ImportAsync(root, area.Path, inputs, hashes, job,
                job.Token, scratch is null ? null : source => "浏览器上传/" + Path.GetFileName(source)).ConfigureAwait(false);
            _artifacts.RegisterRawImportBatch(root, result);
            job.Complete(result);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or
            InvalidOperationException or UnauthorizedAccessException or TimeoutException or KeyNotFoundException or JsonException)
        {
            job.Fail(error.Message);
        }
        finally
        {
            if (scratch is not null) RemoveUploadScratch(scratch);
        }
    }

    public static void RemoveUploadScratch(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private ArtifactRecord RequireArtifact(string root, string relative) =>
        _artifacts.List(root).FirstOrDefault(row => row.Path.Equals(relative, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidDataException("找不到所选资料，请刷新台账。");

    private static string ResolveArchivePath(string root, string relative)
    {
        string path = Path.GetFullPath(Path.Combine(root, relative));
        if (!RouteProjectLocation.ContainsFile(root, path))
            throw new InvalidDataException("资料路径不在当前项目内。");
        for (string? current = path; current is not null && !SameProject(current, root); current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("资料路径包含指向其他目录的链接，请在本机核对。");
        }
        return path;
    }

    private static bool SameProject(string first, string second) =>
        Path.TrimEndingDirectorySeparator(first).Equals(Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    private static object PresentArtifact(ArtifactRecord row, string? areaName) => new
    {
        id = row.ArtifactId, row.Path, row.Name, row.Role, row.ProcessingStage, row.QualityStatus, row.ChangeStatus,
        row.Notes, row.Selected, row.VersionLabel, row.Sha256, row.HashStatus, row.SizeBytes, row.ScanStatus,
        row.SourceKind, row.SourceRef, row.WorkareaRef, row.WorkareaAssignmentStatus, areaName,
        revision = ArtifactRevision(row)
    };

    private static string ArtifactRevision(ArtifactRecord row) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.ArtifactId, row.Path, row.Role, row.ProcessingStage, row.QualityStatus, row.Notes,
            row.Selected, row.VersionLabel, row.WorkareaAssignmentStatus, row.WorkareaRef, row.Sha256, row.ModifiedAt
        })));

    private static void ValidateChoice(string? value, string current, string[] options, string label)
    {
        if (value is not null && value != current && !options.Contains(value))
            throw new InvalidDataException($"请选择有效的{label}。");
    }
}
