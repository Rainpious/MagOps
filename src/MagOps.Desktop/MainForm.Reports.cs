using System.Diagnostics;
using MagOps.Reporting;
using MagOps.Infrastructure.Services;
using MagOps.Desktop.NativeWpf;
using MagOps.Desktop.NativeWpf.Reports;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private ReportWorkspaceControl? _reportWorkspace;
    private IReportWorkspaceState? ReportState => _nativeReportWorkspace is { } native ? native : _reportWorkspace;
    private string _reportContext = "";
    private bool _reportContextNeedsLoad = true;
    private bool _reportLoadFailed;

    private void PrepareReportFormalSource()
    {
        if (!ProcessingReviewIsCurrent()) throw new InvalidOperationException("请先载入当前工区分线核验，确认右侧正式测线选择。");
        var selection = _processingReview!.CaptureReportSelection();
        string directory = EnsureManagedOutputDirectory("processing_diurnal", "报告正式测线");
        var context = new GeneratedArtifactContext(_workspace.GetWorkspace(Root).ProjectId, CurrentWorkareaId);
        string csv = RunReportOperation("准备报告正式测线数据", "正在按核验选择导出正式测线原始磁通道与逐点追溯；无需日变或调平…",
            () => ReportFormalSourceWriter.Write(directory, selection.Audit, selection.Samples, selection.Tasks, context, selection.SelectionFile));
        RegisterGeneratedBusinessFile(csv, "report_formal_source");
        LoadReportContext();
        if (_reportLoadFailed || ReportState is null) throw new InvalidOperationException("正式测线数据已生成，但原报告资料读取失败，请修复后手动选择：" + csv);
        var inputs = ReportState.ReadInputs() with { ProductionCsv = csv, AutoProductionCsv = "" };
        ReportState.LoadInputs(inputs, "已选用当前核验的正式测线原始磁数据：" + csv, changed: true);
        NavigateFeature(FeatureIds.ReportCompilation);
        SetStatus("报告正式测线数据已准备；请引用并确认母线设计和KML高度依据，然后检查与统计。");
    }

    private void BuildReportTab()
    {
        _reportWorkspace = new ReportWorkspaceControl(
            () => RunUi("保存报告资料", () => SaveReportInputs()),
            () => RunUi("检查报告资料", () => BuildReport(false)),
            () => RunUi("生成报告草稿", () => BuildReport(true)),
            () => RunUi("另存报告模板", ExportReportTemplate),
            () => RunUi("打开报告目录", OpenReportOutputDirectory),
            () => RunUi("重新识别已有成果", () => DiscoverReportSources(true)),
            () => RunUi("引用当前设计身份", ImportReportDesign),
            () => NavigateFeature(FeatureIds.QualityChecks),
            () => RunUi("引用共用资料", EditReportSharedSources),
            () => RunUi("生成审阅与交付文件", () => BuildReport(true,true)),
            label => RunUi(label, () =>
            {
                if (label.Contains("塔尔曼")) ManageTarmanReport(label);
                else ManagePingquanReport(label);
            }),
            () => RunUi("项目报告资料字典", EditProjectReportProfile),
            () => RunUi("基础成果报告", EditBasicReport));
        _reportWorkspace.Changed += (_, _) => UpdateDirtyStateIndicator();
        _dirtyStateCoordinator.Register(new DirtyFeatureRegistration(FeatureIds.ReportCompilation, "报告编写",
            () => ReportState?.HasChanges == true, () => "报告资料或人工章节尚未保存", SaveReportInputs, () => LoadReportContext(true)));
        RegisterFeatureControl(FeatureIds.ReportCompilation, _reportWorkspace,
            activated: () => { if (NativeOwner is null) LoadReportContext(); },
            contextChanged: _ =>
            {
                _reportContextNeedsLoad = true;
                if (NativeOwner is null && IsFeatureActive(FeatureIds.ReportCompilation))
                    LoadReportContext();
            });
    }

    private void ExportCheckedWorkfile(string path, Action<string,string> copy)
    {
        var report = ReportExportReview.Inspect(path);
        if (report.ReviewOnly && MessageBox.Show(this,
            report.Summary + "\n\n工作稿尚未完成。是否另存供内部核对的审阅稿？", "交付前检查",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            SetStatus("已取消交付导出，工作稿保持不变。");
            return;
        }
        string kind = report.ReviewOnly ? "审阅稿" : "交付稿";
        string? destination = ChooseReportWorkfile(Path.GetDirectoryName(path)!,
            Path.GetFileNameWithoutExtension(path) + "_" + kind + ".docx", "另存" + kind);
        if (destination == null) return;
        if (report.ReviewOnly && !Path.GetFileNameWithoutExtension(destination).Contains("审阅", StringComparison.Ordinal))
            throw new InvalidDataException("待核工作稿的文件名请保留“审阅”标记。");
        report.Export(destination, copy, report.ReviewOnly);
        FileInteractions.For(this, "report_workfile_delivery", "output").OutputSucceeded(destination);
        SetStatus((report.ReviewOnly ? "已另存内部审阅稿 " : "已导出，内容仍需人工签审 ") + destination);
    }

    private void EditBasicReport()
    {
        if (string.IsNullOrWhiteSpace(Root) || string.IsNullOrWhiteSpace(CurrentWorkareaRelativePath)
            || string.IsNullOrWhiteSpace(CurrentWorkareaId) || _reportWorkspace == null)
            throw new InvalidOperationException("请先选择项目和工区。");
        if (_reportLoadFailed) throw new InvalidDataException("工区报告资料未正确载入，请先检查资料，再打开基础成果报告。");
        using var dialog = new BasicReportDialog(Root, CurrentWorkareaRelativePath, CurrentWorkareaId,
            _reportWorkspace.ReadInputs());
        dialog.ShowDialog(this);
        if (dialog.LastSaved != null) SetStatus("已装配基础成果报告，工作稿位于 " + dialog.LastSaved.Workfile);
    }

    private void EditProjectReportProfile()
    {
        if (string.IsNullOrWhiteSpace(Root)) throw new InvalidOperationException("请先打开项目。");
        using var dialog = new ProjectReportProfileDialog(Root);
        if (dialog.ShowDialog(this) == DialogResult.OK) SetStatus("报告资料字典已保存，可在报告编写中引用。");
    }

    private void EditReportSharedSources()
    {
        if (ReportState is null || _reportLoadFailed) throw new InvalidOperationException("请先打开有效的工区报告资料。");
        var inputs = ReportState.ReadInputs();
        var candidates = ReportSharedSources.Read(Root, CurrentWorkareaRelativePath, CurrentWorkareaId, inputs.ReportDate);
        ReportSharedItem[]? selected;
        if (_nativeReportWorkspace is { } native)
            selected = NativeReportDialogs.SelectShared(native, candidates, inputs.SharedItems);
        else
        {
            using var dialog = new ReportSharedSourcesDialog(candidates, inputs.SharedItems);
            selected = dialog.ShowDialog(this) == DialogResult.OK ? dialog.Selection : null;
        }
        if (selected is not null)
            ReportState.LoadInputs(inputs with { SharedItems = selected, SharedSelectionReviewed = true },
                $"已引用 {selected.Length} 条共用资料，可继续编辑并保存。", changed: true);
    }

    private void OpenReportOutputDirectory()
    {
        string directory = ReportInputStore.DirectoryFor(Root, CurrentWorkareaRelativePath);
        if (!Directory.Exists(directory))
        {
            SetStatus("当前工区尚无报告目录；保存报告资料或生成 Word 草稿后可从此处打开。");
            return;
        }
        Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
    }

    private void ImportReportDesign()
    {
        var route = ResolveFieldOperationsRouteSnapshot() ?? throw new InvalidOperationException("当前工区没有可引用的设计，请先载入航线或在母测线资料中人工映射。");
        var sourceFiles = route.Sorties.Select(s => s.SourceFile).Append(route.SourcePath).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var sources = sourceFiles.Select(p => new ReportSource("survey-design", Path.GetFullPath(p), ReportSnapshotBuilder.Hash(p))).ToArray();
        ReportState?.AddDesignTasks(route.SurveyLines.Where(t => !string.IsNullOrWhiteSpace(t.SurveyTaskStableId) && t.GeometryOrigin != "ACTUAL_TRACK").Select(t => new ReportSurveyTask
        {
            TaskId = t.SurveyTaskStableId, MotherId = !string.IsNullOrWhiteSpace(t.MotherLineStableId) ? t.MotherLineStableId : t.MotherLineTaskId,
            MotherName = t.LineName, Role = t.IsQualityRepeat ? "CHECK" : "SURVEY",
            DesignStartLon = t.Start.Longitude, DesignStartLat = t.Start.Latitude, DesignEndLon = t.End.Longitude, DesignEndLat = t.End.Latitude,
            Evidence = route.SourceLabel + "；设计指纹 " + route.Fingerprint + "；待人工核对母线身份和用途", DesignSources = sources
        }));
        SetStatus("已引用当前设计稳定身份与几何作为候选，请核对并确认；实际飞高仍需对应KML及设计AGL依据。");
    }

    private static string WorkfileReferenceKey(string template) => "report-workfile:" + template;

    private string? CurrentReportWorkfile(string template)
    {
        if (_nativeReportWorkspace is not null || !_projectWorkareaContext.Current.HasWorkarea)
            return null;
        var record = new FileInteractionHistoryService().LastResult(FileInteractionContext(false).Scope, WorkfileReferenceKey(template));
        return record is { IsDirectory: false } && File.Exists(record.Path) ? record.Path : null;
    }

    private void RememberReportWorkfile(string template, string path)
    {
        if (_nativeReportWorkspace is not null || !_projectWorkareaContext.Current.HasWorkarea)
            return;
        var history = new FileInteractionHistoryService();
        history.RememberReference(FileInteractionContext(false).Scope, WorkfileReferenceKey(template), path, out string? warning);
        if (warning is not null) FileHistoryWarning(warning);
        RefreshReportWorkfiles();
    }

    private void RefreshReportWorkfiles()
    {
        if (_nativeReportWorkspace is null)
            _reportWorkspace?.ShowWorkfiles(CurrentReportWorkfile("平泉"), CurrentReportWorkfile("塔尔曼"));
    }

    private void LoadReportContext(bool force = false)
    {
        if (ReportState is null) return;
        RefreshReportWorkfiles();
        string key = Root + "|" + CurrentWorkareaId + "|" + CurrentWorkareaRelativePath;
        if (!force && !_reportContextNeedsLoad && key == _reportContext) { DiscoverReportSources(false); return; }
        _reportContextNeedsLoad = false;
        _reportContext = key;
        _reportLoadFailed = false;
        if (string.IsNullOrWhiteSpace(Root) || string.IsNullOrWhiteSpace(CurrentWorkareaRelativePath))
        { ReportState.LoadInputs(new(), "请先选择项目和工区。"); return; }
        try
        {
            var inputs = ReportInputStore.Load(Root, CurrentWorkareaRelativePath);
            var discovered = ReportSourceDiscovery.Resolve(Root, CurrentWorkareaRelativePath, CurrentWorkareaId, inputs);
            ReportState.LoadInputs(discovered.Inputs, "当前工区：" + CurrentWorkareaRelativePath + Environment.NewLine + discovered.Explanation);
            RefreshReportFreshness(discovered.Inputs);
        }
        catch (Exception ex)
        { _reportLoadFailed = true; ReportState.LoadInputs(new(), "无法读取报告资料：" + ex.Message); }
    }

    private void DiscoverReportSources(bool showStatus)
    {
        if (ReportState is null || _reportLoadFailed || string.IsNullOrWhiteSpace(Root) || string.IsNullOrWhiteSpace(CurrentWorkareaRelativePath)) return;
        var current = ReportState.ReadInputs();
        var discovered = ReportSourceDiscovery.Resolve(Root, CurrentWorkareaRelativePath, CurrentWorkareaId, current);
        bool changed = ReportState.HasChanges || current != discovered.Inputs;
        ReportState.LoadInputs(discovered.Inputs, "当前工区：" + CurrentWorkareaRelativePath + Environment.NewLine + discovered.Explanation, changed);
        RefreshReportFreshness(discovered.Inputs);
        if (showStatus && ReportSharedSources.Changes(Root, CurrentWorkareaRelativePath, CurrentWorkareaId, current.SharedItems, current.ReportDate).Count > 0)
        { EditReportSharedSources(); return; }
        if (showStatus) SetStatus("已重新识别报告资料、处理成果和飞行评估来源；请检查后保存资料。");
    }

    private void RefreshReportFreshness(ReportInputs inputs)
    {
        string root = Root, area = CurrentWorkareaRelativePath;
        string message = RunReportOperation("核对已有报告", "正在核对最近报告的选用来源；旧报告保持不变…",
            () => ReportFreshness.CheckLatest(root, area, inputs));
        ReportState?.ShowFreshness(message);
    }

    private bool SaveReportInputs()
    {
        if (ReportState is null) return false;
        if (_reportLoadFailed) throw new InvalidOperationException("原报告资料读取失败，已禁止覆盖；请先检查report-inputs.json并重新打开工区。");
        ReportInputStore.Save(Root, CurrentWorkareaRelativePath, ReportState.ReadInputs());
        RememberLatestGeneratedBusinessFile(Path.Combine(ReportInputStore.DirectoryFor(Root, CurrentWorkareaRelativePath), "report-inputs.json"));
        ReportState.MarkSaved(); SetStatus("报告资料与人工章节已保存。");
        RefreshReportFreshness(ReportState.ReadInputs());
        return true;
    }

    private void BuildReport(bool generate, bool delivery = false)
    {
        if (ReportState is null) return;
        string root = Root, area = CurrentWorkareaRelativePath, areaId = CurrentWorkareaId;
        ReportInputs inputs;
        ReportSnapshot snapshot;
        ReportState.ShowChecks("正在检查当前报告资料与统计来源…");
        try
        {
            inputs = ReportState.ReadInputs();
            RefreshReportFreshness(inputs);
            if (generate && ReportSharedSources.Changes(root, area, areaId, inputs.SharedItems, inputs.ReportDate).Count > 0)
            {
                EditReportSharedSources();
                inputs = ReportState.ReadInputs();
                if (ReportSharedSources.Changes(root, area, areaId, inputs.SharedItems, inputs.ReportDate).Count > 0)
                { ReportState.ShowChecks("共用资料的取值尚待确认。"); return; }
            }
            snapshot = RunReportOperation("检查报告资料", "正在逐行统计最终 CSV，并核对所选评估批次的完整性…",
                () => new ReportSnapshotBuilder().Build(root, area, areaId, inputs));
        }
        catch (Exception ex)
        {
            ReportState.ShowChecks("本次报告检查未完成：" + ex.Message + Environment.NewLine + "请修正资料或来源后重新执行检查与统计。");
            throw;
        }
        ReportState.ShowChecks(string.Join(Environment.NewLine,
            snapshot.Facts.Select(f => $"{f.Id}：{f.Value} {f.Unit} [{f.Status}] — {f.Method}")) +
            Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, snapshot.Warnings));
        if (!generate) { SetStatus("报告数据检查完成；缺项见报告编写的检查结果。"); return; }
        string? external = null;
        if (delivery)
        {
            var preferences = new GlobalWorkspaceService().Load();
            if (_saveElsewhere || (preferences.Root.Length > 0 && !preferences.AutomaticOutput))
            {
                try { external = ChooseNativeReportOutputDirectory("report_export", "保存交付压缩包"); }
                catch (OperationCanceledException) { SetStatus("已取消本次出稿。"); return; }
            }
        }
        SaveReportInputs();
        var result = RunReportOperation("生成 Word 草稿", "正在填充模板、生成轨迹图并检查文档结构…",
            () => new ReportCompiler().Build(root, area, snapshot, ReportTrackFigure.Render(snapshot.Track), ReportQualityFigures.Render(snapshot),delivery));
        string? archive = external == null ? null : ReportDelivery.ExportArchive(result.Directory,external);
        RememberLatestGeneratedBusinessFile(result.DocumentPath);
        string registration = "";
        try { RegisterGeneratedBusinessFile(result.DocumentPath, "generated_report"); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        { registration = Environment.NewLine + "草稿已生成，但成果登记未完成，可通过资料与归档重新扫描：" + ex.Message; }
        ReportState.ShowChecks("草稿已保存：" + result.DocumentPath + Environment.NewLine +
            "请用 Word 检查中文字体、分页、表格和图件。当前为草稿，尚未通过正式报告验收。" + Environment.NewLine +
            string.Join(Environment.NewLine, snapshot.Warnings) + registration);
        SetStatus(delivery ? "审阅稿、检查清单与交付候选稿已生成：" + (archive ?? result.Directory) : "Word 草稿已生成：" + result.DocumentPath);
        RefreshReportFreshness(inputs);
        Process.Start(new ProcessStartInfo(result.Directory) { UseShellExecute = true });
    }

    private void ExportReportTemplate()
    {
        const string filter = "Word模板|*.docx", fileName = "MagOps_小结模板.docx";
        string destination;
        if (_nativeReportWorkspace is { } native)
        {
            var preferences = new GlobalWorkspaceService().Load();
            if (preferences.Root.Length > 0 && preferences.AutomaticOutput && !_saveElsewhere)
                destination = ResolveToolOutputFilePath("report_export", "另存内置模板", fileName, filter, ".docx");
            else
            {
                var picker = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = fileName, OverwritePrompt = true };
                if (!NativeOwnedUi.ShowFile(native, picker)) return;
                destination = picker.FileName;
            }
        }
        else
        {
            using var legacy = new SaveFileDialog { Filter = filter, FileName = fileName, OverwritePrompt = true };
            if (PrepareAutomaticSave(legacy, "report_export") != DialogResult.OK) return;
            destination = legacy.FileName;
        }
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { ReportTemplate.Create(temporary); File.Move(temporary, destination, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        RememberLatestGeneratedBusinessFile(destination);
    }
}
