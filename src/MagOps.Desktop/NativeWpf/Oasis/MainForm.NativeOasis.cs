using MagOps.Desktop.NativeWpf;
using MagOps.Desktop.NativeWpf.Oasis;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private NativeOasisWorkspace? _nativeOasisWorkspace;

    internal void OpenNativeOasisProject(NativeOasisLaunch launch, Action opened)
    {
        RunUi("打开 Oasis 成图", () =>
        {
            var area = _workspace.GetWorkareas(launch.Project).SingleOrDefault(row => row.WorkareaId == launch.Area)
                ?? throw new InvalidDataException("请从网页重新选择成图工区。");
            string directory = _folderLayout.ResolveOperationDirectory(launch.Project, "processing_diurnal", area.Path);
            string path = Path.GetFullPath(launch.Csv);
            if (!string.Equals(Path.GetDirectoryName(path), Path.GetFullPath(directory), StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(path) || !GeneratedArtifactIdentity.Hash(path).Equals(launch.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("成图文件已变化，请从网页重新打开。");
            if (!OpenProjectRoot(launch.Project, remember: true)) return;
            if (!CurrentWorkareaRelativePath.Equals(area.Path, StringComparison.OrdinalIgnoreCase) &&
                !SetCurrentWorkareaRelativePath(area.Path, confirmContextSwitch: false)) return;
            _latestOasisExport = path;
            opened();
        });
    }

    internal NativePage CreateNativeOasisPage()
    {
        var view = new NativeOasisWorkspace(() => _projectWorkareaContext.Current,
            (context, token) =>
            {
                string recent = _latestOasisExport;
                return Task.Run(() => FindOasisProcessingFile(context, recent, token), token);
            },
            current => FileInteractions.For(this, "processing_oasis").Initial(current),
            (input, manual) => DrawNativeOasisMaps(input, manual));
        _nativeOasisWorkspace = view;
        return new NativePage(view, view.RefreshInput, view.Deactivate);
    }

    private string FindOasisProcessingFile(ProjectWorkareaContextSnapshot area, string recent, CancellationToken token)
    {
        string directory = _folderLayout.ResolveOperationDirectory(area.ProjectRoot, "processing_diurnal", area.WorkareaRelativePath);
        var context = new GeneratedArtifactContext(_workspace.GetWorkspaceReadOnly(area.ProjectRoot).ProjectId, area.WorkareaId);
        return OasisSurveyInput.FindProcessingFile(directory, context, recent, token);
    }

    private void DrawNativeOasisMaps(string inputPath, bool manual)
    {
        var view = _nativeOasisWorkspace!;
        const string title = "Oasis 航磁成图";
        try
        {
            if (!ResolveSiteDraft(title)) return;
            var initial = _projectWorkareaContext.Current;
            var prep = NativeOwnedUi.Run(view, "检查航磁测点", "读取测线、通道与坐标配准信息…",
                (_, token) => OasisPreparation.Inspect(inputPath, token), true);
            FileInteractions.For(this, "processing_oasis").InputSucceeded(inputPath);
            string name = !manual && initial.HasWorkarea ? Path.GetFileName(initial.WorkareaRelativePath) :
                Path.GetFileNameWithoutExtension(inputPath);
            var options = NativeOasisOptionsDialog.Show(view, prep, FindOasisEngine(), name);
            if (options is null) return;
            if (_projectWorkareaContext.Current.Revision != initial.Revision)
                throw new InvalidOperationException("工区已变更，请重新选择分线成果。");
            string parent = ResolveNativeOasisOutput(view);
            string result = NativeOwnedUi.Run(view, title, "正在准备成图作业…",
                (progress, token) => OasisMapJob.Run(inputPath, parent, options, OasisMapImage.Export, progress, token), true);
            var receipt = RegisterOasisMapResult(result);
            NativeOwnedUi.Alert(view, "航磁成果已保存", receipt);
        }
        catch (OperationCanceledException) { SetStatus("操作已取消。"); }
        catch (Exception ex)
        {
            string log = LogService.LogException(Directory.Exists(Root) ? Root : null, ex, title);
            SetStatus($"操作失败：{ex.Message}");
            NativeOwnedUi.Alert(view, title, $"{ex.Message}\n\n{DescribeErrorLog(log)}");
        }
    }

    private string ResolveNativeOasisOutput(NativeOasisWorkspace view)
    {
        const string key = "processing_oasis", name = "Oasis 航磁成图";
        var prefs = new GlobalWorkspaceService().Load();
        if (_saveElsewhere || prefs.Root.Length > 0 && !prefs.AutomaticOutput)
            return ChooseNativeOwnedOutputDirectory(view, key, name);
        var scope = _folderLayout.GetOperation(key).Scope;
        if (prefs.Root.Length > 0 ||
            scope.Equals("project", StringComparison.OrdinalIgnoreCase) && IsProjectInitialized() ||
            scope.Equals("workarea", StringComparison.OrdinalIgnoreCase) && TryGetManagedOutputContext(out _, out _, out _))
            return ResolveToolOutputDirectory(key, name);
        return ChooseNativeOwnedOutputDirectory(view, key, name);
    }
}
