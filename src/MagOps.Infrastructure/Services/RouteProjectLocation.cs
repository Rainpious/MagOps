using MagOps.Core.Domain;
using MagOps.Core.Routes;

namespace MagOps.Infrastructure.Services;

public sealed record RouteProjectLocation(string? Root, WorkareaRecord? Workarea)
{
    public static RouteProjectLocation Resolve(WorkspaceService workspace, string projectPath, RouteProjectFile project)
    {
        string? root = WorkspaceService.FindInitializedProjectRoot(projectPath);
        string? sourceRoot = WorkspaceService.FindInitializedProjectRoot(project.CsvPath);
        if (root is not null && sourceRoot is not null &&
            !root.Equals(sourceRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("端点 CSV 与航线工程分别位于不同项目，请核对并另存。");
        root ??= sourceRoot;
        if (root is null) return new(null, null);

        var areas = workspace.GetWorkareas(root);
        WorkareaRecord? ForPath(string path) => string.IsNullOrWhiteSpace(path) ? null :
            areas.Where(area => ContainsFile(Path.Combine(root, area.Path), path))
                .MaxBy(area => area.Path.Length);

        var projectArea = ForPath(projectPath);
        var sourceArea = ForPath(project.CsvPath);
        if (projectArea is not null && sourceArea is not null && projectArea.WorkareaId != sourceArea.WorkareaId)
            throw new InvalidDataException("工程文件与端点 CSV 所属工区不同。");
        return new(root, projectArea ?? sourceArea);
    }

    public static bool ContainsFile(string directory, string path) =>
        Path.GetFullPath(path).StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
}
