using MagOps.Core;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record ManagementRequest(string Context, string Action, string? Id, string? Value,
    string? Note, string? Status, string? ConfirmedBy, string[]? Evidence);
internal sealed record SaveWebTask(string Context, string? Id, string? Revision, string Title,
    string? WorkareaId, string? Owner, string? Due, string Priority, string? Status, string? Notes);
internal sealed record InitializeWebProject(string Context, string Path, string? Name);

internal sealed partial class WebWorkspaceSession
{
    private readonly JsonStore _managementStore = new();
    private (string Id, string Context, WorkareaDirectoryRenamePlan Plan)? _directoryPreview;

    public object InitializeProject(InitializeWebProject request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            ArgumentException.ThrowIfNullOrWhiteSpace(request.Path);
            string root = Path.GetFullPath(request.Path.Trim());
            if (File.Exists(root) || Ancestors(root).Any(ProjectPaths.HasProject))
                throw new InvalidOperationException("请选择现有项目之外的目录；已有项目请使用“打开项目”。");
            Directory.CreateDirectory(root);
            _workspaces.Initialize(root, request.Name?.Trim());
            return OpenProject(new(root, request.Context));
        }
    }

    private static IEnumerable<string> Ancestors(string root)
    {
        for (DirectoryInfo? path = new(root); path is not null; path = path.Parent)
            yield return path.FullName;
    }

    public object ReadManagement(string context)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            var project = _workspaces.GetWorkspaceReadOnly(root);
            var areas = _workspaces.GetWorkareas(root)
                .Select(x => new { id = x.WorkareaId, name = x.DisplayName, x.Path, x.Status, x.Notes }).ToArray();
            var tasks = _workspaces.GetTasks(root)
                .Select(x => new { id = x.TaskId, x.Title, x.Workarea, x.Owner, x.Due, x.Priority, x.Status, x.Notes, revision = x.UpdatedAt }).ToArray();
            return new
            {
                project = new { project.DisplayName, project.Status, project.TimeZoneId, project.Notes },
                areas, tasks, artifactCount = _artifacts.List(root).Count,
                gates = AppConstants.GateNames.Select(gate =>
                {
                    project.GateRecords.TryGetValue(gate, out var record);
                    return new
                    {
                        name = gate, status = project.Gates.GetValueOrDefault(gate, "PENDING"),
                        note = record?.Note ?? "", confirmedBy = record?.ConfirmedBy ?? "",
                        evidence = record?.EvidenceArtifacts ?? []
                    };
                }).ToArray(),
                projectStatuses = AppConstants.ProjectStatuses, gateStatuses = AppConstants.GateStatuses,
                taskStatuses = AppConstants.TaskStatuses,
                pendingRenames = WorkareaDirectoryRenameService.PendingTransactions(root)
                    .Select(Path.GetFileName).ToArray()
            };
        }
    }

    public object Manage(ManagementRequest request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            string value = request.Value?.Trim() ?? "";
            string note = request.Note?.Trim() ?? "";
            string status = request.Status ?? "";
            string id = request.Id ?? "";
            switch (request.Action)
            {
                case "register-area": _workspaces.RegisterWorkarea(root, value); break;
                case "sync-areas": _workspaces.SyncWorkareas(root); break;
                case "project-name": _workspaces.RenameProjectDisplayName(root, value); break;
                case "area-name": _workspaces.RenameWorkareaDisplayName(root, id, value); break;
                case "timezone": _workspaces.SetProjectTimeZone(root, value); break;
                case "project-status": _workspaces.SetProjectStatus(root, status, note); break;
                case "area-status": _workspaces.SetWorkareaStatus(root, id, status, note); break;
                case "gate":
                    _workspaces.SetGate(root, id, status, note, request.Evidence, request.ConfirmedBy ?? "");
                    break;
                case "validate": return new { validation = new MigrationService(_managementStore).Validate(root) };
                case "snapshot":
                    return new { path = new SnapshotService().Create(root, value.Length == 0 ? "manual" : value) };
                case "task-lock":
                    var taskLock = _workspaces.ReadTaskLock(root);
                    return new { taskLock };
                case "handoff":
                    using (WorkspaceFileLock.AcquireForRoot(root))
                        return new { path = _workspaces.WriteHandoff(root, _artifacts, new FieldworkService(_managementStore, _workspaces)) };
                case "layout":
                    return new { path = _layout.ConfigurationPath, layout = _layout.LoadForProject(root) };
                case "preview-directory":
                    var plan = new WorkareaDirectoryRenameService().Preview(root, id, value,
                        new UserContextService(_managementStore).StoragePath);
                    string previewId = Guid.NewGuid().ToString("N");
                    _directoryPreview = (previewId, _context, plan);
                    return new { previewId, plan.SourceRelativePath, plan.TargetRelativePath, plan.Blockers, plan.ChangedFiles, plan.CanApply };
                case "apply-directory":
                    if (_directoryPreview is not { } pending || pending.Id != id || pending.Context != _context)
                        throw new TieWebConflictException("目录更名预览已过期，请重新预览。");
                    _directoryPreview = null;
                    new WorkareaDirectoryRenameService().Apply(pending.Plan);
                    return new { workspace = ReopenRouteAfterDirectoryChange(pending.Plan.WorkareaId) };
                case "recover-directory":
                    string journal = WorkareaDirectoryRenameService.PendingTransactions(root)
                        .SingleOrDefault(path => Path.GetFileName(path).Equals(id, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("请选择当前项目尚未完成的更名事务。");
                    new WorkareaDirectoryRenameService().Recover(root, journal, new UserContextService(_managementStore).StoragePath);
                    return new { workspace = ChangeRoute(null, null) };
                default: throw new InvalidDataException("未知项目管理操作。");
            }
            return new { workspace = Describe() };
        }
    }

    private object ReopenRouteAfterDirectoryChange(string changedArea)
    {
        if (string.Equals(_areaId, changedArea, StringComparison.OrdinalIgnoreCase))
            return ChangeRoute(null, null);
        return Describe();
    }

    public object SaveTask(SaveWebTask request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var tasks = _workspaces.GetTasks(root);
            var previous = request.Id is null ? null : tasks.SingleOrDefault(item => item.TaskId == request.Id)
                ?? throw new InvalidDataException("任务已不存在。");
            if (previous is not null && previous.UpdatedAt != request.Revision)
                throw new TieWebConflictException("任务已修改，请重新读取后再编辑。");
            string workarea = request.WorkareaId is null ? previous?.Workarea ?? "" : request.WorkareaId.Length == 0 ? "" :
                _workspaces.GetWorkareas(root).SingleOrDefault(x => x.WorkareaId == request.WorkareaId)?.DisplayName
                ?? throw new InvalidDataException("请选择当前项目内已登记的工区。");
            var saved = previous is null
                ? _workspaces.AddTask(root, request.Title, workarea, request.Owner ?? "", request.Due ?? "", request.Priority, request.Notes ?? "")
                : _workspaces.UpdateTask(root, new TaskRecord
                {
                    TaskId = previous.TaskId, Title = request.Title, Workarea = workarea,
                    Owner = request.Owner ?? "", Due = request.Due ?? "", Priority = request.Priority,
                    Status = request.Status ?? previous.Status, Notes = request.Notes ?? ""
                });
            return new { id = saved.TaskId };
        }
    }
}
