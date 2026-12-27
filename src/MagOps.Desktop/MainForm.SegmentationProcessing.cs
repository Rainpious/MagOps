using MagOps.Core.Domain;
using MagOps.Core.Diurnal;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private readonly Panel _processingReviewHost = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Label _processingContextStatus = new()
    {
        Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
        Font = UiTheme.CaptionFont, ForeColor = UiTheme.TextSecondary, MinimumSize = new Size(0, 26)
    };
    private AutomaticSegmentationReviewDialog? _processingReview;
    private string _processingReviewContext = "";
    private bool _preserveProcessingReview;
    private IntermediateCsvSnapshot? _processingCsvInput;
    private readonly List<Control> _rawProcessingActions = [];
    private Button? _processingCsvExport;
    private Button? _processingLoadRaw;
    private Button? _processingImportRaw;
    private Button? _processingChooseRawFiles;
    private Button? _processingSelectRawFolder;
    private Button? _processingRawExport;
    private readonly CheckBox _processingShowOutputs = new()
    {
        Text = "处理参数与导出", AutoSize = true, Margin = new Padding(3, 7, 3, 2)
    };
    private readonly TableLayoutPanel _processingIdleActions = new()
    {
        Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Margin = Padding.Empty, ColumnCount = 1, RowCount = 3
    };
    private FlowLayoutPanel? _processingSourceActions;
    private FlowLayoutPanel? _processingOutputActions;

    private void BuildSegmentationProcessingTab()
    {
        _processingReviewHost.SizeChanged += (_, _) =>
        {
            if (_processingReview is { IsDisposed: false } review)
                review.Height = Math.Max(650, _processingReviewHost.ClientSize.Height);
        };
        var page = new TabPage("分线与处理");
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
            Padding = UiTheme.PagePadding };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(UiComponents.PageHeader("分线与处理"), 0, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        _processingSourceActions = actions;
        _processingLoadRaw = Button("载入原始数据核验", (_, _) => RunUi("载入分线核验", BeginProcessingReview), UiButtonRole.Primary);
        actions.Controls.Add(_processingLoadRaw);
        _processingImportRaw = Button("导入原始资料…", (_, _) => RunUi("导入外业数据并载入核验", () =>
        {
            if (ImportFieldDataFilesCore(null)) BeginProcessingReview();
        }), UiButtonRole.Primary);
        _processingSelectRawFolder = Button("选择已有外业目录…", (_, _) => RunUi("选择外业目录并载入核验", () =>
        {
            if (SelectFieldDataFolder()) BeginProcessingReview();
        }));
        actions.Controls.Add(_processingImportRaw);
        actions.Controls.Add(_processingSelectRawFolder);
        _processingChooseRawFiles = Button("选择具体文件…", (_, _) => RunUi("导入外业数据并载入核验", () =>
        {
            if (ImportFieldDataFilesCore(null, selectFiles: true)) BeginProcessingReview();
        }));
        actions.Controls.Add(_processingChooseRawFiles);
        actions.Controls.Add(Button("从中间 CSV 分线…", (_, _) => RunUi("中间 CSV 空间分线", BeginIntermediateCsvReview)));
        var dataTools = new ContextMenuStrip();
        dataTools.Items.Add("扫描 / 核对数据", null, (_, _) => RunUiBusy("核对数据",
            "正在核对当前工区数据，更新后重新载入分线核验…", AnalyzeSelectedFieldDataAndProgress));
        dataTools.Items.Add("查看日变质量", null, (_, _) => ShowDiurnalQuality());
        dataTools.Items.Add("打开外业数据与日变", null, (_, _) => NavigateFeature(FeatureIds.FieldOperations));
        dataTools.Items.Add("DEM 离地高度", null, (_, _) => RunUi("离地高度", ShowProcessingDemHeight));
        var moreData = Button("数据检查 ▾", (_, _) => { }, UiButtonRole.Subtle);
        moreData.Click += (_, _) => dataTools.Show(moreData, new Point(0, moreData.Height));
        moreData.ContextMenuStrip = dataTools;
        moreData.Disposed += (_, _) => dataTools.Dispose();
        actions.Controls.Add(moreData);
        _rawProcessingActions.Add(moreData);
        var outputActions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        _processingOutputActions = outputActions;
        _fieldProcessingT0Mode.DropDownStyle = ComboBoxStyle.DropDownList;
        _fieldProcessingT0Mode.Width = 154;
        _fieldProcessingT0Mode.Items.AddRange(new object[]
        {
            "全项目自动 T0",
            "按 UTC 日自动 T0（旧成果复现）",
            "手工固定 T0"
        });
        _fieldProcessingT0Mode.SelectedIndex = 0;
        _fieldProcessingT0Mode.SelectedIndexChanged += (_, _) =>
            _fieldProcessingT0Nt.Enabled = _processingCsvInput is null && _fieldProcessingT0Mode.SelectedIndex == 2;
        var t0ModeLabel = FieldToolbarLabel("T0 模式");
        outputActions.Controls.Add(t0ModeLabel); _rawProcessingActions.Add(t0ModeLabel);
        outputActions.Controls.Add(_fieldProcessingT0Mode);

        _fieldProcessingT0Nt.Minimum = -1000000m;
        _fieldProcessingT0Nt.Maximum = 1000000m;
        _fieldProcessingT0Nt.DecimalPlaces = 3;
        _fieldProcessingT0Nt.Increment = 1m;
        _fieldProcessingT0Nt.Value = 0m;
        _fieldProcessingT0Nt.Width = 96;
        _fieldProcessingT0Nt.Enabled = false;
        var t0ValueLabel = FieldToolbarLabel("固定 T0 nT");
        outputActions.Controls.Add(t0ValueLabel); _rawProcessingActions.Add(t0ValueLabel);
        outputActions.Controls.Add(_fieldProcessingT0Nt);
        _rawProcessingActions.AddRange([_fieldProcessingT0Mode, _fieldProcessingT0Nt]);

        _fieldSurveyLineSegmentation.AutoSize = true;
        _fieldSurveyLineSegmentation.Text = "自动分线核验";
        _fieldSurveyLineSegmentation.Checked = true;
        _fieldSurveyLineSegmentation.Margin = new Padding(10, 8, 4, 0);
        _toolTip.SetToolTip(
            _fieldSurveyLineSegmentation,
            "生成飞行窗口与整段测线匹配建议，并在图形界面中确认归属和 QC。未确认项会提醒但不阻止继续；未确认轨迹默认不进入生产选择，可在核验界面明确选择纳入待复核草稿。 ");
        _fieldSurveyLineSegmentation.Visible = false;

        var replacement = Button(
            "重测段替换…",
            (_, _) => RunUi(
                "配置重测段替换",
                ConfigureMagneticRepeatReplacement),
            UiButtonRole.Subtle);
        var export = Button("生成处理用 CSV（IGRF + dTgz）", (_, _) => RunUiBusy(
            "生成处理用 CSV", "正在按右侧航段选择核对日变、IGRF、T0、dTgz 和投影坐标…",
            ExportNativeDiurnalFieldData));
        _processingRawExport = export;
        outputActions.Controls.Add(export); _rawProcessingActions.Add(export);
        outputActions.Controls.SetChildIndex(export, 0);
        var preview=Button("日改总场检查", (_,_)=>RunUi("日改总场检查", ShowDiurnalPointMap),UiButtonRole.Subtle);
        outputActions.Controls.Add(preview);
        outputActions.Controls.SetChildIndex(preview,1);
        _rawProcessingActions.Add(preview);
        outputActions.Controls.Add(replacement); _rawProcessingActions.Add(replacement);
        var report = Button("准备报告正式测线数据", (_, _) => RunUi("准备报告正式测线数据", PrepareReportFormalSource), UiButtonRole.Subtle);
        outputActions.Controls.Add(report); _rawProcessingActions.Add(report);
        outputActions.Controls.Add(Button("前往 Oasis 成图", (_, _) =>
            NavigateFeature(FeatureIds.OasisProcessing), UiButtonRole.Subtle));
        _processingCsvExport = Button("导出空间分线 CSV", (_, _) => RunUi("导出空间分线 CSV", () => ExportCurrentIntermediateCsv(true)), UiButtonRole.Primary);
        outputActions.Controls.Add(_processingCsvExport);
        _processingIdleActions.ColumnStyles.Add(new(SizeType.Percent, 100));
        _processingIdleActions.RowStyles.Add(new(SizeType.AutoSize));
        _processingIdleActions.RowStyles.Add(new(SizeType.AutoSize));
        _processingIdleActions.RowStyles.Add(new(SizeType.AutoSize));
        _processingIdleActions.Controls.Add(actions, 0, 0);
        _processingIdleActions.Controls.Add(_processingShowOutputs, 0, 1);
        _processingIdleActions.Controls.Add(outputActions, 0, 2);
        _processingShowOutputs.CheckedChanged += (_, _) => outputActions.Visible = _processingShowOutputs.Checked;
        root.Controls.Add(_processingContextStatus, 0, 1);
        root.Controls.Add(_processingIdleActions, 0, 2);
        root.Controls.Add(_processingReviewHost, 0, 3);
        page.Controls.Add(root);
        _dirtyStateCoordinator.Register(new DirtyFeatureRegistration(
            FeatureIds.SegmentationProcessing, "分线与处理",
            () => _processingReview?.HasUnsavedWorkspaceReview == true,
            () => "当前航段选择、识别参数或飞行窗口尚未保存",
            () => _processingReview?.SaveWorkspaceReview() ?? true, ResetProcessingReview));
        ResetProcessingReview();
        RegisterFeaturePage(FeatureIds.SegmentationProcessing, page,
            activated: QueueActivation,
            contextChanged: _ =>
            {
                ResetProcessingReview();
                QueueActivation();
            });

        void QueueActivation() => QueueFeatureActivation(FeatureIds.SegmentationProcessing, () =>
        {
            if (_processingCsvInput is null) AutoAnalyzeFieldOperationsOnActivation();
            UpdateProcessingContextStatus();
        });
    }

    private string ProcessingContextKey() => string.Join("|", Root, CurrentWorkareaRelativePath,
        (_fieldMagRawAnalysis ?? _fieldMagDataAnalysis)?.Fingerprint ?? "",
        ResolveFieldOperationsRouteSnapshot()?.Fingerprint ?? "",
        _workspace.ReadWorkareaSpatialContext(Root, CurrentWorkareaRelativePath).CentralMeridian);
    private bool ProcessingReviewIsCurrent() => _processingCsvInput is null && _processingReview is not null &&
        !_processingReview.IsDisposed && _processingReviewContext == ProcessingContextKey();

    private void UpdateProcessingContextStatus()
    {
        bool spatial = _processingCsvInput is not null;
        bool reviewing = _processingReview is not null;
        bool hasWorkarea = IsProjectInitialized() && !string.IsNullOrWhiteSpace(CurrentWorkareaRelativePath);
        string directory = hasWorkarea ? ProcessingRawDirectory() : "";
        var analysis = _fieldMagRawAnalysis ?? _fieldMagDataAnalysis;
        bool hasDirectory = Directory.Exists(directory);
        bool usableTrack = analysis is not null && HasProcessingTrack(analysis);
        bool recoverSource = hasWorkarea && !reviewing && !usableTrack && (!hasDirectory || analysis is not null);
        foreach (var action in _rawProcessingActions)
        { action.Enabled = !spatial; action.Visible = !spatial; }
        if (_processingLoadRaw is not null)
        {
            _processingLoadRaw.Enabled = hasWorkarea && (hasDirectory || usableTrack);
            UiComponents.SetButtonRole(_processingLoadRaw, reviewing ? UiButtonRole.Neutral : UiButtonRole.Primary);
        }
        if (_processingImportRaw is not null) _processingImportRaw.Visible = recoverSource;
        if (_processingSelectRawFolder is not null) _processingSelectRawFolder.Visible = recoverSource;
        if (_processingChooseRawFiles is not null)
            _processingChooseRawFiles.Visible = hasWorkarea && !spatial && _fieldIntakeIssue.Length > 0;
        bool hasValidBase = _fieldMagDataAnalysis?.BaseSamples.Any(DiurnalBaseValidityGate.IsEligible) == true;
        if (_processingRawExport is not null)
        {
            _processingRawExport.Enabled = !spatial && hasWorkarea && usableTrack && hasValidBase;
            UiComponents.SetButtonRole(_processingRawExport, reviewing ? UiButtonRole.Primary : UiButtonRole.Neutral);
        }
        if (_processingCsvExport is not null)
        { _processingCsvExport.Visible = spatial; _processingCsvExport.Enabled = spatial; }
        _fieldProcessingT0Nt.Enabled = !spatial && _fieldProcessingT0Mode.SelectedIndex == 2;
        string rawSource = _fieldMagDataAnalysis is { } data
            ? $"已载入机载 {data.UavSamples.Count:N0} 点 · 日变站 {data.BaseSamples.Count:N0} 点"
            : _fieldScanSummary is { } summary
                ? $"上次扫描 · 机载 {summary.UavRecordCount:N0} 点 · 日变站 {summary.BaseRecordCount:N0} 点" +
                    (_fieldCacheRestore is not null ? " · 正在恢复数据" : "")
                : "尚未载入数据 · 可核验工区原始数据，或选用已有分线 CSV。";
        if (!hasWorkarea)
            rawSource = "请先打开项目并选择工区。";
        else if (!spatial && _fieldIntakeIssue.Length > 0)
            rawSource = _fieldIntakeIssue.Replace("\r\n", " · ");
        else if (!hasDirectory && !usableTrack)
            rawSource = $"外业目录不存在 · {directory}。请导入原始资料或选择已有目录。";
        else if (analysis is not null && !usableTrack)
            rawSource = $"目录内没有可用于核验的机载轨迹 · {directory}。";
        else if (usableTrack && !hasValidBase)
            rawSource += " · 可核验航段，正式日变须补充合格基站数据";
        string source = _processingCsvInput is { } input
            ? $"{Path.GetFileName(input.Path)} · {input.Analysis.UavSamples.Count:N0} 个有效点"
            : rawSource;
        string step = _processingReview?.WorkspaceStage ?? "选择数据来源";
        string date = _fieldDateSelector.SelectedItem is FieldDateChoice selected
            ? $" · 作业日 {selected.Display}"
            : "";
        string? state = _processingReview?.WorkspaceState;
        _processingContextStatus.Text = string.IsNullOrWhiteSpace(state)
            ? $"{step} · {source}{date}"
            : $"{step} · {state} · {source}{date}";
        string detail = _processingCsvInput is { } csv
            ? csv.Path + Environment.NewLine + "按空间和时间筛选，保留原字段。"
            : directory.Length == 0 ? "先选择项目与工区。"
                : directory + Environment.NewLine + "日变使用当前数据复核，处理范围取已纳入航段。";
        _toolTip.SetToolTip(_processingContextStatus, _processingContextStatus.Text + Environment.NewLine + detail);
    }

    private void ResetProcessingReview()
    {
        _pointMap=null;
        // Shared action controls belong to the main workspace, never to a disposable review session.
        if (_processingSourceActions is not null) _processingIdleActions.Controls.Add(_processingSourceActions, 0, 0);
        if (_processingOutputActions is not null)
        {
            _processingIdleActions.Controls.Add(_processingOutputActions, 0, 2);
            _processingOutputActions.Visible = _processingShowOutputs.Checked;
        }
        _processingIdleActions.Visible = true;
        if (_processingReview is not null)
        {
            _processingReview.WorkspaceStateChanged -= UpdateProcessingContextStatus;
            _processingReview.Dispose();
        }
        _processingReview = null;
        _processingReviewContext = "";
        _processingCsvInput = null;
        _processingReviewHost.Controls.Clear();
        UpdateProcessingContextStatus();
    }

    private void BeginProcessingReview() => BeginProcessingReviewCore(false);

    private string ProcessingRawDirectory() => string.IsNullOrWhiteSpace(_fieldDataFolderFullPath)
        ? ResolveDefaultFieldDataDirectory()
        : _fieldDataFolderFullPath;

    private static bool HasProcessingTrack(FieldMagFolderAnalysis analysis) =>
        analysis.UavSamples.Any(sample => sample.Longitude.HasValue && sample.Latitude.HasValue);

    private void BeginProcessingReviewCore(bool demFirst)
    {
        if (!IsProjectInitialized() || string.IsNullOrWhiteSpace(CurrentWorkareaRelativePath))
        {
            UpdateProcessingContextStatus();
            return;
        }
        RequireCurrentFieldClock();
        if (ProcessingReviewIsCurrent()) { _processingReview!.ActivateReviewWorkspace(); return; }
        if (_processingReview?.HasUnsavedWorkspaceReview == true &&
            !ConfirmContextSwitch("更新分线核验")) return;
        if (_fieldMagDataAnalysis is null)
        {
            string directory = ProcessingRawDirectory();
            if (!Directory.Exists(directory))
            {
                UpdateProcessingContextStatus();
                return;
            }
            if (string.IsNullOrWhiteSpace(_fieldDataFolderFullPath)) SetFieldDataFolderPath(directory);
            if (!AnalyzeFieldDataFolder(force: true, quietMissing: true))
            {
                UpdateProcessingContextStatus();
                return;
            }
        }
        var analysis = _fieldMagRawAnalysis ?? _fieldMagDataAnalysis;
        if (analysis is null || !HasProcessingTrack(analysis))
        {
            UpdateProcessingContextStatus();
            return;
        }
        if (ProcessingReviewIsCurrent()) { _processingReview!.ActivateReviewWorkspace(); return; }
        string output = EnsureManagedOutputDirectory("processing_diurnal", "分线与处理");
        var route = ResolveFieldOperationsRouteSnapshot();
        var input = ResolveWorkareaScreeningInput(analysis);
        var request = new AuditProductionRequest(analysis.Fingerprint, [], [], [], true)
            { RouteFingerprint = route?.Fingerprint ?? "", SpatialScreening = input,
                ScreeningFingerprint = new WorkareaSpatialService().Screen(analysis, input).Fingerprint };
        string defaults = SegmentationParameterStore.DefaultsPath(Root, CurrentWorkareaRelativePath);
        AuditProductionRequest? snapshot = null;
        string? snapshotPath = null;
        try
        {
            request = request with { TrackSegmentation = SegmentationParameterStore.LoadDefaults(defaults) };
            snapshotPath = SegmentationReviewStore.LatestPath(output);
            snapshot = snapshotPath is null ? null : SegmentationReviewStore.LoadFile(snapshotPath);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "原保存文件保留，本次重新核验：" + ex.Message, "核验记录", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        var projection = ResolveFieldProductionCentralMeridian(
            _workspace.ReadWorkareaSpatialContext(Root, CurrentWorkareaRelativePath), CurrentWorkareaRelativePath);
        var review = new AutomaticSegmentationReviewDialog(analysis, route?.SurveyLines ?? [], request,
            route?.Fingerprint ?? "", _projectTimeZone, projection.Value, deferInitialAnalysis: true)
            { EmbeddedWorkspace = true, ReviewOutputDirectory = output, ParameterDefaultsPath = defaults,
                SkipInitialRecognition = demFirst };
        review.ProcessingRequested += () => RunUiBusy("生成处理用 CSV",
            "正在使用当前右侧航段核对日变、IGRF 和 dTgz…", ExportNativeDiurnalFieldData);
        AttachProcessingReview(review, ProcessingContextKey());
        ConfigureProcessingDemHeight(review, output);
        if (snapshot is not null) review.OfferSavedSnapshot(snapshot, snapshotPath!);
    }

    private void AttachProcessingReview(AutomaticSegmentationReviewDialog review, string context,
        IntermediateCsvSnapshot? csvInput = null)
    {
        review.TopLevel = false;
        review.FormBorderStyle = FormBorderStyle.None;
        review.WindowState = FormWindowState.Normal;
        review.MinimumSize = Size.Empty;
        review.Dock = DockStyle.Top;
        review.Height = Math.Max(650, _processingReviewHost.ClientSize.Height);
        foreach (var button in DescendantButtons(review))
            if (button.DialogResult != DialogResult.None)
            { button.DialogResult = DialogResult.None; if (button.Text == "取消") button.Visible = false; }
        ResetProcessingReview();
        // Reset disposes the old session only after the replacement is constructed.
        foreach (Control empty in _processingReviewHost.Controls.Cast<Control>().ToArray()) empty.Dispose();
        _processingReviewHost.Controls.Clear();
        _processingReviewHost.Controls.Add(review);
        review.SetAssessmentOutputDirectory(Path.Combine(_folderLayout.ResolveWorkareaFolder(Root, CurrentWorkareaRelativePath, "workarea.processing"), "质量"));
        _processingReview = review;
        _processingReviewContext = context;
        _processingCsvInput = csvInput;
        review.WorkspaceStateChanged += UpdateProcessingContextStatus;
        review.ConfigureProcessingStages(_processingSourceActions!, _processingOutputActions!);
        _processingIdleActions.Visible = false;
        _processingOutputActions!.Visible = true;
        review.Show();
        if (NativeOwner is { } nativeOwner)
        {
            nativeOwner.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                if (ReferenceEquals(review, _processingReview) && !review.IsDisposed)
                    RunUi("初始化分线核验", review.InitializePresentedReview);
            }));
        }
        UpdateProcessingContextStatus();
    }

    private static IEnumerable<Button> DescendantButtons(Control control)
    {
        foreach (Control child in control.Controls)
        {
            if (child is Button button) yield return button;
            foreach (var nested in DescendantButtons(child)) yield return nested;
        }
    }

    private void ExportDiurnalOnlyFieldData()
    {
        EnsureInitialized();
        if (_fieldMagDataAnalysis is null)
        {
            EnsureDefaultFieldDataFolder();
            AnalyzeFieldDataFolder(force: true, quietMissing: false);
        }
        if (_fieldDiurnalDatumNt.Value != 0 && !_fieldDiurnalDatumConfirmed.Checked)
            throw new InvalidOperationException("请确认非零 Datum，或恢复为 0。");
        RequireCurrentFieldClock();
        var analysis = _fieldMagRawAnalysis ?? _fieldMagDataAnalysis ??
            throw new InvalidOperationException("请先扫描当前工区数据。");
        string output = EnsureManagedOutputDirectory("processing_diurnal", "生成完整日变");
        InvalidateDiurnalQuality();
        var exported = _diurnalCorrectionExport.WriteDiurnalOnlyWithQuality(output, analysis,
            new DiurnalCorrectionOptions(DatumNt: (double)_fieldDiurnalDatumNt.Value,
                GemLinkTenthsCompatibility: true, MaxInterpolationGapSeconds: 999,
                RejectInterpolationAcrossLargeGap: true),
            new GeneratedArtifactContext(_workspace.GetWorkspace(Root).ProjectId,
                ResolveManagedWorkareaId(CurrentWorkareaRelativePath)), Root);
        string path = exported.Path;
        ApplyDiurnalQuality(analysis,exported.Correction,"完整日变输入");
        RegisterGeneratedBusinessFiles(Directory.GetFiles(Path.GetDirectoryName(path)!)
            .Where(p => !p.EndsWith(GeneratedArtifactIdentity.Suffix)), "processing_diurnal");
        SetStatus("完整日变已生成：" + path);
        TransientNotice.Show(this, path, "日变生成完成");
    }
}

