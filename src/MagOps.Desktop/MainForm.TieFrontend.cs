using System.Diagnostics;
using MagOps.Core.Routes;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed record TieFrontendState(string FileName, string Status, bool CanSave, bool ShowBrowser, bool CanOpenBrowser);
internal sealed record TieFrontendActions(Func<TieFrontendState> Read, Action Save, Action OpenBrowser);

public sealed partial class MainForm
{
    private sealed record OpenedRouteProject(
        string Path, string Revision, string Root, string WorkareaId, string SourcePath, string PartitionManifestPath);

    private OpenedRouteProject? _openedRouteProject;

    private void RememberOpenedRouteProject(string path, string revision, string source, string? partitionManifest) =>
        _openedRouteProject = new(Path.GetFullPath(path), revision, Root, CurrentWorkareaId, source, partitionManifest ?? "");

    private OpenedRouteProject? CurrentOpenedRouteProject(RoutePlanResult? plan = null)
    {
        plan ??= _routePlan ?? _routePartitionContexts.Values.Select(part => part.Plan).FirstOrDefault(part => part is not null);
        var opened = _openedRouteProject;
        if (plan is null || opened is null ||
            !opened.Root.Equals(Root, StringComparison.OrdinalIgnoreCase) ||
            !opened.WorkareaId.Equals(CurrentWorkareaId, StringComparison.OrdinalIgnoreCase))
            return null;

        bool samePlan = !string.IsNullOrWhiteSpace(plan.PartitionManifestPath)
            ? opened.PartitionManifestPath.Equals(plan.PartitionManifestPath, StringComparison.OrdinalIgnoreCase)
            : opened.SourcePath.Equals(plan.SourcePath, StringComparison.OrdinalIgnoreCase);
        return samePlan && File.Exists(opened.Path) ? opened : null;
    }

    private TieFrontendActions MakeTieFrontendActions(TieLineDesigner editor, TieLineWorkspace context)
    {
        string? web = TieLineFrontend.FindWeb();
        return new(Read, Save, OpenBrowser);

        TieFrontendState Read()
        {
            var current = CurrentOpenedRouteProject();
            bool applied = RouteWorkspaceHasUnsavedChanges;
            bool draft = editor.HasUnsavedChanges;
            return new(current is null ? "" : Path.GetFileName(current.Path),
                draft ? "布设未保存" : applied ? "已应用，待保存工程" : current is null ? "尚未保存工程" : "工程已保存",
                draft || applied || current is null, web is not null, current is not null && !draft && !applied);
        }

        void Save() => RunUi("保存切割线工程", () =>
        {
            editor.SaveChanges();
            SaveRouteProject(preferOpenedPath: true);
        });

        void OpenBrowser() => RunUi("打开切割线网页版", () =>
        {
            var current = CurrentOpenedRouteProject();
            if (!Read().CanOpenBrowser || current is null)
                throw new InvalidOperationException("请先保存当前切割线工程。");
            if (_routePlanningWorkflow.OpenProjectSnapshot(current.Path).Revision != current.Revision)
                throw new InvalidOperationException("航线工程已有新版本，请重新载入后打开网页版。");
            var started = new ProcessStartInfo(web ?? throw new FileNotFoundException("此试用目录中没有网页版。"))
            { UseShellExecute = false, CreateNoWindow = true };
            started.ArgumentList.Add("--route-project");
            started.ArgumentList.Add(current.Path);
            started.ArgumentList.Add("--boundary");
            started.ArgumentList.Add(context.BoundaryPath);
            started.ArgumentList.Add("--background");
            using var host = Process.Start(started) ?? throw new InvalidOperationException("无法启动切割线网页版。");
            SetStatus("已启动当前航线工程的网页版。");
        });
    }

    internal void OpenNativeTieProject(string path, string? boundary, Action showRoutePage) =>
        RunUi("打开切割线工程", () =>
        {
            var snapshot = _routePlanningWorkflow.OpenProjectSnapshot(path);
            var (root, area) = RouteProjectLocation.Resolve(_workspace, path, snapshot.Project);
            if (root is null || area is null)
                throw new InvalidOperationException("请先为此航线工程选择已登记的项目和工区。");
            if (!OpenProjectRoot(root, remember: true) || !SetCurrentWorkareaRelativePath(area.Path))
                return;
            LoadRouteProject(path);
            if (CurrentOpenedRouteProject() is not { } current ||
                !current.Path.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                return;
            if (!NavigateNative(FeatureIds.RouteDesign))
                return;
            showRoutePage();
            ManageRouteCheckLines(boundary);
        });
}
