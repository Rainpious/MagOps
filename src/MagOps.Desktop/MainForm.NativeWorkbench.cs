using MagOps.Desktop.NativeWpf;
using Wpf = System.Windows;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    internal Wpf.Window? NativeOwner { get; private set; }
    internal event EventHandler? NativeStateChanged;
    internal string NativeActiveFeature => _featureHost.ActiveFeatureId;
    internal bool NativeHasProject => IsProjectInitialized();

    internal Dictionary<string, Func<NativePage>> NativePageFactories() => new(StringComparer.Ordinal)
    {
        [FeatureIds.ProjectDashboard] = CreateNativeProjectPage,
        [FeatureIds.ArtifactWorkspace] = CreateNativeArtifactsPage,
        [FeatureIds.DepartureReadiness] = CreateNativeDeparturePage,
        [FeatureIds.Coordinates] = CreateNativeCoordinatesPage,
        [FeatureIds.RouteDesign] = CreateNativeRoutePage,
        [FeatureIds.FieldOperations] = () => CreateNativeOperationsPage(FeatureIds.FieldOperations),
        [FeatureIds.SegmentationProcessing] = () => CreateNativeOperationsPage(FeatureIds.SegmentationProcessing),
        [FeatureIds.OasisProcessing] = CreateNativeOasisPage,
        [FeatureIds.QualityChecks] = () => CreateNativeOperationsPage(FeatureIds.QualityChecks),
        [FeatureIds.ReportCompilation] = CreateNativeReportPage
    };

    internal void AttachNativeWorkbench(Wpf.Window owner)
    {
        if (NativeOwner is not null)
            return;
        NativeOwner = owner;
        ShowInTaskbar = false;
        _ = Handle;
        _ = _mainTabs.Handle;
        _statusLabel.TextChanged += NotifyNativeText;
        _featureHost.ActiveFeatureChanged += NotifyNativeText;
        _dirtyStateCoordinator.Changed += NotifyNativeText;
        _projectWorkareaContext.Changed += NotifyNativeContext;
    }

    internal void RestoreNativeWorkbench()
    {
        TryRestoreLastProjectAndRoute();
        RefreshWorkareaContextSelectors();
        NotifyNativeText(this, EventArgs.Empty);
    }

    internal void DetachNativeWorkbench()
    {
        _statusLabel.TextChanged -= NotifyNativeText;
        _featureHost.ActiveFeatureChanged -= NotifyNativeText;
        _dirtyStateCoordinator.Changed -= NotifyNativeText;
        _projectWorkareaContext.Changed -= NotifyNativeContext;
        NativeOwner = null;
    }

    private void NotifyNativeText(object? sender, EventArgs e) => NativeStateChanged?.Invoke(this, EventArgs.Empty);
    private void NotifyNativeContext(object? sender, ProjectWorkareaContextChangedEventArgs e) => NotifyNativeText(sender, e);

    internal NativeShellState ReadNativeShell()
    {
        var projects = _projectSelector.Items.OfType<ProjectChoice>()
            .Select(choice => new NativeChoice(choice.Root, choice.Label)).ToArray();
        var workareas = _headerWorkareaSelector.Items.OfType<WorkareaChoice>()
            .Select(choice => new NativeChoice(choice.Path, choice.Label)).ToArray();
        string project = projects.FirstOrDefault(option => option.Key.Equals(Root, StringComparison.OrdinalIgnoreCase))?.Key ?? "";
        string workarea = workareas.FirstOrDefault(option => option.Key.Equals(CurrentWorkareaRelativePath, StringComparison.OrdinalIgnoreCase))?.Key ?? "";
        var state = new[] { _dirtyStateStatus.Text, _centralMeridianStatus.Text };
        return new NativeShellState(projects, project, workareas, workarea, _statusLabel.Text,
            string.Join("    ", state.Where(text => !string.IsNullOrWhiteSpace(text))), _saveElsewhere);
    }

    internal bool NavigateNative(string featureId) => NavigateFeature(featureId);
    internal bool CloseNativeWorkbench() => ConfirmContextSwitch("关闭 MagOps");
    internal void NativeSaveElsewhere(bool value) => _saveElsewhere = value;

    internal void SelectNativeProject(string path) => RunUi("切换项目", () => OpenProjectRoot(path, remember: true));

    internal void SelectNativeWorkarea(string path) => RunUi("切换工区", () =>
    {
        if (SetCurrentWorkareaRelativePath(path) && IsProjectInitialized())
            ApplyArtifactFilters();
    });

    internal Task NativeScan(bool hash) => RunUiAsync(hash ? "完整哈希扫描" : "扫描资料", () => ScanArtifactsAsync(hash));

    internal void NativeCommand(string key)
    {
        switch (key)
        {
            case "open":
                var picker = new Microsoft.Win32.OpenFolderDialog { Title = "选择项目根目录" };
                if (Directory.Exists(Root)) picker.InitialDirectory = Root;
                if (picker.ShowDialog(NativeOwner) == true)
                    SelectNativeProject(picker.FolderName);
                break;
            case "initialize": RunUi("初始化项目", InitializeProject); break;
            case "refresh": RunUi("刷新", RefreshAll); break;
            case "new-project": RunUi("新建项目", CreateNewProject); break;
            case "new-workarea": RunUi("新建工区", CreateNewWorkarea); break;
            case "open-workarea": RunUi("打开工区文件夹", OpenExistingWorkareaFolder); break;
            case "settings": RunUi("工作目录设置", () => WorkbenchDialogs.Settings(NativeOwner)); break;
            case "rename-project": RunUi("修改项目显示名称", RenameCurrentProjectDisplayName); break;
            case "rename-workarea": RunUi("修改工区显示名称", RenameCurrentWorkareaDisplayName); break;
            case "meridian": RunUi("修改工区中央经线", EditWorkareaCentralMeridian); break;
            case "latest": RunUi("定位最近成果", OpenLatestGeneratedArtifact); break;
            case "workarea-directory": RunUi("打开当前工区目录", OpenCurrentWorkareaDirectory); break;
            case "import-route": RunUi("导入航线结果", () => ImportRouteResult()); break;
            case "handoff": RunUi("生成交接摘要", WriteHandoff); break;
            default: throw new ArgumentOutOfRangeException(nameof(key), key, "未知项目命令。");
        }
    }
}
