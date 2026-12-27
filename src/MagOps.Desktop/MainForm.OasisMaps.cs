using System.Globalization;
using MagOps.Infrastructure.Services;
using MagOps.Desktop.NativeWpf.Oasis;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private string _latestOasisExport = "";
    private bool _oasisInputIsManual;
    private CancellationTokenSource? _oasisLookup;
    private ProcessingWorkspace? _processingWorkspace;

    private void BuildOasisMapTab()
    {
        var page = new TabPage("Oasis成图");
        async Task UpdateInputUi(Action update)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try { await InvokeAsync(() => { if (!page.IsDisposed) update(); }); }
            catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
        }

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 3, Padding = UiTheme.PagePadding
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.Controls.Add(UiComponents.PageHeader("Oasis 成图"), 0, 0);
        var inputStatus = UiComponents.HelpLabel("");
        inputStatus.Name = "oasis.inputStatus";
        inputStatus.Text = "选择一份分线成果，或拖入 CSV / CSV.GZ。";
        var nextStep = Button("前往分线与处理", (_, _) =>
            NavigateFeature(FeatureIds.SegmentationProcessing), UiButtonRole.Subtle);
        nextStep.Visible = false;
        var resultStatus = UiComponents.HelpLabel("");
        resultStatus.AccessibleName = "Oasis 成图结果摘要";
        UiComponents.WrapDialogText(content, resultStatus);
        resultStatus.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : UiTheme.Success;
        string mapsDirectory = "";
        var results = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Visible = false };
        results.Controls.Add(resultStatus);
        results.Controls.Add(Button("查看图件", (_, _) => RunUi("查看 Oasis 图件", () =>
        {
            using var viewer = new OasisResultViewer(mapsDirectory);
            viewer.ShowDialog(this);
        })));
        results.Controls.Add(Button("打开图件目录", (_, _) => RunUi("打开图件目录", () =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(mapsDirectory) { UseShellExecute = true }))));
        void ShowMapsResult(string result, bool current)
        {
            mapsDirectory = Path.Combine(result, "maps");
            // The parent tab can still be hidden while restoring an earlier result.
            bool available = Directory.Exists(mapsDirectory);
            results.Visible = available;
            resultStatus.Text = !available ? "" : current
                ? "本次已保存 · 单图、KMZ 和合并图"
                : $"当前工区已有图件 · {Directory.GetLastWriteTime(mapsDirectory):yyyy-MM-dd HH:mm}";
            string summary = available ? OasisResultSummary.Read(result) : "";
            if (summary.Length > 0) resultStatus.Text += Environment.NewLine + summary;
            _toolTip.SetToolTip(resultStatus, mapsDirectory);
        }
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 5,
            BackColor = UiTheme.Surface, Padding = new Padding(8), Margin = new Padding(0, 0, 0, 6)
        };
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        const string inputHint = "拖入分线成果 CSV 或 CSV.GZ，或粘贴文件路径";
        var input = new TextBox
        {
            AccessibleName = "分线成果文件", Anchor = AnchorStyles.Left | AnchorStyles.Right,
            PlaceholderText = inputHint
        };
        string InputPath() => input.Text.Trim().Trim('"');
        bool filling = false;
        void Fill(string path)
        {
            filling = true;
            try { input.Text = path; }
            finally { filling = false; }
        }

        var browse = Button("选择 CSV…", (_, _) =>
        {
            using var open = new OpenFileDialog { Filter = "航磁测点 CSV|*.csv;*.csv.gz", Title = "选择含 dT、dTgz 或 rigai 的分线表" };
            FileInteractions.For(this, "processing_oasis").Prepare(open, InputPath());
            if (open.ShowDialog(this) == DialogResult.OK) input.Text = open.FileName;
        }, UiButtonRole.Primary);
        var projection = new ComboBox
        {
            Name = "oasis.projection", AccessibleName = "成图投影", DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 310, DropDownWidth = 420, Anchor = AnchorStyles.Left
        };
        projection.Items.AddRange(["自动识别（经纬度与 XY）", "高斯-克吕格（三度带）",
            "EPSG:3375 · GDM2000 RSO", "EPSG:3168 · Kertau RSO",
            MagOps.Core.Coordinates.CoordinateProjectionService.CustomRsoLabel, "WGS84 / UTM（核验带号与半球）"]);
        projection.SelectedIndex = 0;
        OasisProjectionMode Selection() => projection.SelectedIndex >= 0
            ? (OasisProjectionMode)projection.SelectedIndex : throw new InvalidDataException("请先选择成图投影。");
        var evidence = UiComponents.HelpLabel("");
        evidence.Name = "oasis.check";
        evidence.Visible = false;
        projection.SelectedIndexChanged += (_, _) => evidence.Visible = false;
        var verify = Button("核验坐标…", (_, _) => RunUi("核验成图坐标", () =>
        {
            evidence.Visible = false;
            var check = InspectOasisInput(InputPath(), Selection()).ProjectionCheck!;
            static double Rounded(double value) => Math.Abs(value) < .0005 ? 0 : value;
            evidence.Text = (Selection() == OasisProjectionMode.Auto ? "推荐 " : "已选 ") + check.Summary +
                $"\n原表 XY 减投影值，平均东差 {Rounded(check.MeanDeltaEastM):F3} m，北差 {Rounded(check.MeanDeltaNorthM):F3} m。" +
                (check.RequiresConfirmation ? "\n" + check.Note : "") +
                (check.Alternative == null ? "" : "\n" + check.Comparison);
            evidence.Visible = true;
        }), UiButtonRole.Subtle);
        verify.Enabled = false;
        var remember = Button("存为本工区默认", (_, _) => RunUi("工区成图投影", () =>
        {
            var scope = _projectWorkareaContext.Current;
            if (!scope.HasWorkarea || !scope.HasProject) return;
            _workspace.SaveOasisProjection(scope.ProjectRoot, scope.WorkareaRelativePath, Selection());
            SetStatus($"已保存 {scope.WorkareaId} 的成图投影设置：{projection.Text}");
        }), UiButtonRole.Subtle);
        remember.Enabled = false;
        _toolTip.SetToolTip(remember, "仅影响当前工区的 Oasis 成图。保存自动识别可取消固定投影，不修改航线中央经线。");
        (string, string)? currentScope = null;
        void RefreshProjection()
        {
            var scope = _projectWorkareaContext.Current;
            var key = (scope.ProjectRoot, scope.WorkareaRelativePath);
            if (currentScope == key) return;
            bool canSave = scope.HasWorkarea && scope.HasProject;
            remember.Enabled = canSave;
            projection.SelectedIndex = -1;
            RunUi("读取成图投影", () =>
            {
                projection.SelectedIndex = canSave
                    ? (int)_workspace.ReadOasisProjection(scope.ProjectRoot, scope.WorkareaRelativePath) : 0;
                currentScope = key;
            });
        }
        var draw = Button("生成图件与 KMZ…", (_, _) => RunUi("Oasis 航磁成图", () =>
        {
            if (DrawOasisMaps(InputPath(), Selection()) is not { } result) return;
            ShowMapsResult(result, current: true);
        }), UiButtonRole.Primary);
        draw.Name = "oasis.draw";
        draw.Enabled = false;
        int inputRevision = 0;
        input.TextChanged += async (_, _) =>
        {
            if (!filling)
            {
                _oasisLookup?.Cancel();
                _oasisInputIsManual = input.TextLength > 0;
            }
            string path = InputPath();
            int revision = ++inputRevision;
            draw.Enabled = verify.Enabled = evidence.Visible = false;
            UiComponents.SetButtonRole(browse, UiButtonRole.Primary);
            _toolTip.SetToolTip(input, path);
            var area = _projectWorkareaContext.Current;
            nextStep.Visible = area.HasWorkarea && path.Length == 0;
            if (path.Length == 0)
            {
                inputStatus.Text = area.HasWorkarea ? "当前工区尚未选用处理用 CSV。可从分线页生成，或手动拖入。"
                    : "选择工区以查找已有处理成果，也可以直接拖入 CSV。";
                return;
            }
            if (!OasisSurveyInput.IsSurveyFile(path) || !File.Exists(path))
            {
                inputStatus.Text = "文件不可用，请重新选择分线成果。";
                return;
            }
            string origin = !filling ? "手动选用"
                : path.Equals(_latestOasisExport, StringComparison.OrdinalIgnoreCase) ? "本次分线成果"
                : "当前工区已有成果";
            string fileName = Path.GetFileName(path);
            inputStatus.Text = $"正在检查表头 · {fileName}";
            try
            {
                var header = await Task.Run(() => OasisSurveyInput.InspectHeader(path)).ConfigureAwait(false);
                await UpdateInputUi(() =>
                {
                    if (revision != inputRevision) return;
                    draw.Enabled = verify.Enabled = header.Ready;
                    nextStep.Visible = area.HasWorkarea && !header.Ready && !header.HasLine;
                    UiComponents.SetButtonRole(browse, header.Ready ? UiButtonRole.Neutral : UiButtonRole.Primary);
                    inputStatus.Text = header.Ready ? $"{origin} · {fileName} · {header.Message}" : $"{fileName} · {header.Message}";
                });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or Microsoft.VisualBasic.FileIO.MalformedLineException or ArgumentException)
            {
                await UpdateInputUi(() =>
                {
                    if (revision == inputRevision) inputStatus.Text = $"{fileName} · {ex.Message}";
                });
            }
        };
        FileDropSupport.EnableSingle(input, path => input.Text = path, OasisSurveyInput.IsSurveyFile,
            onError: _ => SetStatus("请拖入一份分线成果 .csv 或 .csv.gz 文件。"));
        row.Controls.Add(new Label { Text = "分线成果", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        row.Controls.Add(input, 1, 0);
        row.Controls.Add(browse, 2, 0);
        row.Controls.Add(draw, 3, 0);
        row.RowCount = 5;
        row.Controls.Add(new Label { Text = "成图投影", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        var controls = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = Padding.Empty };
        controls.Controls.AddRange([projection, verify, remember]);
        row.Controls.Add(controls, 1, 1);
        row.SetColumnSpan(controls, 3);
        row.Controls.Add(inputStatus, 0, 2);
        row.SetColumnSpan(inputStatus, 4);
        row.Controls.Add(evidence, 0, 3);
        row.SetColumnSpan(evidence, 4);
        row.Controls.Add(nextStep, 0, 4);
        row.SetColumnSpan(nextStep, 4);
        row.ClientSizeChanged += (_, _) =>
        {
            var maximum = new Size(Math.Max(1, row.ClientSize.Width - row.Padding.Horizontal - inputStatus.Margin.Horizontal), 0);
            if (inputStatus.MaximumSize != maximum) inputStatus.MaximumSize = evidence.MaximumSize = maximum;
        };
        content.Controls.Add(row, 0, 1);
        content.Controls.Add(results, 0, 2);
        page.Controls.Add(content);
        async void RefreshInput()
        {
            _oasisLookup?.Cancel();
            if (_nativeOasisWorkspace is not null) return;
            RefreshProjection();
            var area = _projectWorkareaContext.Current;
            if (!area.HasProject || !area.HasWorkarea) return;
            if (mapsDirectory.Length == 0)
            {
                if (FindLocalOasisResult(area) is { } previous)
                    ShowMapsResult(previous, current: false);
            }
            if (_oasisInputIsManual && File.Exists(InputPath())) return;
            _oasisInputIsManual = false;
            if (input.TextLength == 0)
            {
                nextStep.Visible = true;
                inputStatus.Text = "当前工区尚未选用处理用 CSV。可从分线页生成，或手动拖入。";
            }
            Fill("");
            input.PlaceholderText = "正在查找当前工区的处理用 CSV…";
            using var lookup = new CancellationTokenSource();
            _oasisLookup = lookup;
            string recent = _latestOasisExport;
            try
            {
                string found = await Task.Run(() => FindOasisProcessingFile(area, recent, lookup.Token), lookup.Token).ConfigureAwait(false);
                await UpdateInputUi(() =>
                {
                    if (!lookup.IsCancellationRequested) Fill(found);
                });
            }
            catch (OperationCanceledException) when (lookup.IsCancellationRequested) { }
            catch (Exception ex)
            {
                await UpdateInputUi(() =>
                {
                    if (!lookup.IsCancellationRequested) SetStatus($"查找工区处理用 CSV 失败：{ex.Message}");
                });
            }
            finally
            {
                await UpdateInputUi(() =>
                {
                    if (!ReferenceEquals(_oasisLookup, lookup)) return;
                    _oasisLookup = null;
                    input.PlaceholderText = inputHint;
                });
            }
        }
        page.Disposed += (_, _) =>
        {
            _oasisLookup?.Cancel();
            _oasisLookup = null;
        };
        var processingPage = new TabPage { Padding = Padding.Empty };
        void ActivateProcessing() => QueueFeatureActivation(FeatureIds.ProcessingWorkspace,
            () => RunUi("数据处理与成图", ShowProcessing, message =>
            {
                if (processingPage.Controls.Count > 0) return;
                var retry = Button("重新打开数据处理与成图", (_, _) => ActivateProcessing());
                retry.Dock = DockStyle.Top;
                _toolTip.SetToolTip(retry, message);
                processingPage.Controls.Add(retry);
            }));
        void ShowProcessing()
        {
            // Restoring a remembered area can itself enqueue a new activation.
            long revision = _projectWorkareaContext.Current.Revision;
            EnsureRememberedWorkareaContextLoaded();
            if (revision != _projectWorkareaContext.Current.Revision) return;
            _oasisLookup?.Cancel();
            RefreshProjection();
            var scope = _projectWorkareaContext.Current;
            if (_statusLabel.Text.StartsWith("资料台账：", StringComparison.Ordinal))
                SetStatus("数据处理与成图 · F5 执行至选中步骤，Ctrl+S 保存方案");
            string recent = _latestOasisExport;
            string chosen = _oasisInputIsManual ? InputPath() : "";
            Func<CancellationToken, string>? lookup = scope.HasProject && scope.HasWorkarea
                ? token => FindOasisProcessingFile(scope, recent, token) : null;
            if (_processingWorkspace is { IsDisposed: false } active)
            {
                _ = active.UseInput(chosen, chosen.Length > 0, Selection(), lookup, recent);
                return;
            }
            string ResolveOutput() => ResolveToolOutputDirectory("processing_oasis", "数据处理与成图");
            var preferences = new GlobalWorkspaceService().Load();
            bool choose = _saveElsewhere || (preferences.Root.Length > 0
                ? !preferences.AutomaticOutput : !TryGetManagedOutputContext(out _, out _, out _));
            string output = choose ? "" : ResolveOutput();
            if (revision != _projectWorkareaContext.Current.Revision) return;
            string area = scope.HasWorkarea ? Path.GetFileName(scope.WorkareaRelativePath) : "";
            var workspace = new ProcessingWorkspace(output, area, chosen, Selection(), chosen.Length > 0,
                onOpened: (path, manual) =>
                {
                    if (revision != _projectWorkareaContext.Current.Revision) return;
                    if (IsFeatureActive(FeatureIds.OasisProcessing) && _oasisInputIsManual &&
                        !InputPath().Equals(path, StringComparison.OrdinalIgnoreCase)) return;
                    _oasisInputIsManual = manual;
                    if (manual) input.Text = path;
                    else Fill(path);
                    FileInteractions.For(this, "processing_oasis").InputSucceeded(path);
                },
                onAdopted: result =>
                {
                    if (revision != _projectWorkareaContext.Current.Revision)
                        throw new InvalidOperationException("工区已切换，请返回原工区复核后再采用图件。");
                    RegisterOasisMapResult(result);
                    FileInteractions.For(this, "processing_oasis", "output").OutputSucceeded(result, directory: true);
                    ShowMapsResult(result, current: true);
                },
                findInitialInput: lookup, chooseOutput: ResolveOutput);
            if (processingPage.Controls.Count > 0) processingPage.Controls[0].Dispose();
            _processingWorkspace = workspace;
            processingPage.Controls.Add(workspace);
        }
        RegisterFeaturePage(FeatureIds.ProcessingWorkspace, processingPage, activated: ActivateProcessing,
            contextChanged: _ =>
            {
                _processingWorkspace?.Dispose();
                _processingWorkspace = null;
                ActivateProcessing();
            });
        RegisterFeaturePage(FeatureIds.OasisProcessing, page, activated: RefreshInput,
            deactivated: () => _oasisLookup?.Cancel(), contextChanged: _ =>
            {
                _oasisLookup?.Cancel();
                currentScope = null;
                _latestOasisExport = "";
                _oasisInputIsManual = false;
                mapsDirectory = "";
                results.Visible = false;
                Fill("");
                if (IsFeatureActive(FeatureIds.OasisProcessing)) RefreshInput();
            });
    }

    private string? FindLocalOasisResult(ProjectWorkareaContextSnapshot area)
    {
        if (!area.HasProject || !area.HasWorkarea) return null;
        var scope = FileInteractionContext(projectLevel: false).Scope;
        var previous = new FileInteractionHistoryService().LastResult(scope, "processing_oasis");
        if (previous is { IsDirectory: true } && HasOasisMaps(previous.Path)) return previous.Path;

        string directory = ManagedOutputPreview("processing_oasis", area.WorkareaRelativePath);
        return Directory.Exists(directory) ? Directory.EnumerateDirectories(directory)
            .Where(HasOasisMaps).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault() : null;
    }

    private static bool HasOasisMaps(string directory) =>
        File.Exists(Path.Combine(directory, "result.json")) && Directory.Exists(Path.Combine(directory, "maps"));

    private OasisPreparation InspectOasisInput(string inputPath, OasisProjectionMode mode) =>
        BusyOperationDialog.RunCancellable(this, "检查航磁测点", "读取测线、通道与坐标配准信息…",
            (_, token) => OasisPreparation.InspectFile(inputPath, mode, token));

    private string? DrawOasisMaps(string inputPath, OasisProjectionMode projectionMode)
    {
        var prep = InspectOasisInput(inputPath, projectionMode);
        FileInteractions.For(this, "processing_oasis").InputSucceeded(inputPath);
        var context = _projectWorkareaContext.Current;
        string area = !_oasisInputIsManual && context.HasWorkarea
            ? Path.GetFileName(context.WorkareaRelativePath) : Path.GetFileNameWithoutExtension(inputPath);
        var defaults = DefaultOasisOptions(prep, projectionMode, area);
        if (EditOasisOptions(this, prep, defaults, workspace: false) is not { } options) return null;
        var parent = ResolveToolOutputDirectory("processing_oasis", "Oasis 航磁成图");
        string result = BusyOperationDialog.RunCancellable(this, "Oasis 航磁成图", "正在准备成图作业…",
            (progress, token) => OasisMapJob.Run(inputPath, parent, options, OasisMapImage.Export, progress, token));
        RegisterOasisMapResult(result);
        FileInteractions.For(this, "processing_oasis", "output").OutputSucceeded(result, directory: true);
        return result;
    }

    internal static OasisMapOptions DefaultOasisOptions(OasisPreparation prep, OasisProjectionMode mode, string area) =>
        new(FindOasisEngine(), prep.Spacing, Math.Round(prep.Azimuth, 2) % 180, prep.FirstCell, 1,
            (int)Math.Max(Math.Max(prep.FirstCell, 3), Math.Ceiling(prep.Spacing / 2)), prep.Spacing, [20], "PNG")
        {
            ProjectionMode = mode, ExpectedProjection = prep.ProjectionCheck, AreaTitle = area
        };

    internal static OasisMapOptions? EditOasisOptions(IWin32Window owner, OasisPreparation prep,
        OasisMapOptions settings, bool workspace)
    {
        var check = settings.ExpectedProjection ?? prep.ProjectionCheck!;
        var projectionMode = settings.ProjectionMode;
        static string Value(double number) => number.ToString("G", CultureInfo.InvariantCulture);
        static string Range(OasisColourRange? range) => range is null ? "" : $"{Value(range.Low)}, {Value(range.High)}";
        using var dialog = new Form
        {
            Text = workspace ? "成图设置 · 数据处理与成图" : "Oasis 航磁成图",
            StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi,
            Size = new Size(760, 630),
            MinimumSize = new Size(510, 380),
            MaximizeBox = false,
            MinimizeBox = false
        };
        var body = new Panel { AutoScroll = true };
        var layout = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2, Dock = DockStyle.Top, Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 214));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.Controls.Add(layout);
        void Row(string label, Control control)
        {
            int r = layout.RowCount++;
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, r);
            layout.Controls.Add(control, 1, r);
        }
        TextBox Field(string label, string initial)
        {
            var control = new TextBox { Text = initial, Dock = DockStyle.Top };
            Row(label, control);
            return control;
        }
        var crs = UiComponents.HelpLabel(check.Label + $"\n{check.PointCount:N0} 点，最大残差 {check.MaxErrorM:0.000###} m");
        Row(projectionMode == OasisProjectionMode.Auto ? "识别投影" : "成图投影", crs);
        CheckBox? acknowledge = null, channelCheck = null;
        if (check.RequiresConfirmation)
        {
            if (check.Alternative != null) Row("其他候选", UiComponents.HelpLabel(check.Comparison));
            Row("", UiComponents.HelpLabel(check.Note));
            acknowledge = new CheckBox { Name = "oasis.confirmProjection", AutoSize = true, Text = check.Epsg is int code ? $"确认使用 EPSG:{code}，沿用原表 XY" : "确认使用上述投影，沿用原表 XY" };
            Row("", acknowledge);
        }
        layout.ClientSizeChanged += (_, _) =>
        {
            int width = Math.Max(160, layout.ClientSize.Width - layout.GetColumnWidths().FirstOrDefault() - 16);
            foreach (var text in layout.Controls.Cast<Control>().Where(l => (l is Label || l == acknowledge || l == channelCheck) && layout.GetColumn(l) == 1))
                if (text.MaximumSize.Width != width) text.MaximumSize = new Size(width, 0);
        };
        string route = prep.IsLevelled ? "已调平异常，直接网格化" :
            prep.FromRigai ? "站差，求 IGRF 与 T0 后微调平" : "调平前异常，先微调平";
        Row("输入通道", new Label { Name = "oasis.inputField", AutoSize = true, Text = workspace ?
            "通道与处理顺序以当前方案的步骤为准。" : $"{prep.InputField} · {route}" });
        if (!workspace && prep.ConfirmLegacyField)
        {
            channelCheck = new CheckBox { Name = "oasis.confirmField", AutoSize = true,
                Text = "已核实上述含义，排除网格回采值" };
            Row("旧表通道核对",channelCheck);
        }
        if (workspace) Row("方案参数", UiComponents.HelpLabel(
            "此处为成图默认值。仅将本次修改的公共参数同步至现有步骤。更换上延高度将另建模板方案。"));
        var reduction = new Label { AutoSize = true, Text = prep.ReductionSummary(settings.ReductionInclinationThreshold) };
        Row("自动化极／化赤", reduction);
        int firstEngineRow = layout.RowCount;
        var executable = Field("Oasis 程序（omscore.exe）", settings.Executable);
        var locate = new Button { Text = "选择 Oasis 安装程序…", AutoSize = true };
        locate.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "Oasis 原生程序|omscore.exe" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) executable.Text = picker.FileName;
        };
        Row("", locate);
        int firstAdvancedRow = layout.RowCount;
        var distance = Field("实测线距（m）", Value(settings.Spacing));
        var bearing = Field("测线方位（°，自格网北顺时针）", settings.Azimuth.ToString("F2", CultureInfo.InvariantCulture));
        var strip = Field("连续空隙判定长度（m）", Value(settings.StripLength));
        var first = Field("候选格距起点（m）", settings.FirstCell.ToString());
        var step = Field("候选格距步长（m）", settings.CellStep.ToString());
        var last = Field("候选格距上限（m）", settings.LastCell.ToString());
        var hanning = Field("汉宁滤波遍数", settings.HanningPasses.ToString(CultureInfo.InvariantCulture));
        var threshold = Field("化极／化赤倾角阈值（°）", Value(settings.ReductionInclinationThreshold));
        bool TryReductionThreshold(out double value) =>
            double.TryParse(threshold.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && OasisMapOptions.IsValidReductionThreshold(value);
        threshold.TextChanged += (_, _) => reduction.Text = TryReductionThreshold(out double value)
            ? prep.ReductionSummary(value) : "倾角阈值应为 0–90°。";
        var amplitude = Field("化极振幅校正倾角（°）", Value(settings.RtpAmplitudeInclination));
        var advancedFields = layout.Controls.Cast<Control>().Where(c => layout.GetRow(c) >= firstAdvancedRow).ToArray();
        var engineFields = layout.Controls.Cast<Control>()
            .Where(c => layout.GetRow(c) >= firstEngineRow && layout.GetRow(c) < firstAdvancedRow).ToArray();
        var presets = new CheckedListBox { CheckOnClick = true, Height = 64, Width = 300, IntegralHeight = false };
        int[] presetValues = [0, 20, 50, 100];
        foreach (int h in presetValues) presets.Items.Add(h, settings.Heights.Contains((double)h));
        Row("上延距离（m，可多选）", presets);
        var heights = Field("其他上延距离（m）", string.Join(", ",
            settings.Heights.Where(h => !presetValues.Any(p => p == h)).Select(Value)));
        heights.PlaceholderText = "可自定多个，例如 30, 75";
        var title = Field("图件名称", settings.AreaTitle);
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        mode.Items.AddRange(["Oasis 原生（默认）", "统一色标", "自定义色标"]);
        mode.SelectedIndex = settings.Scale.Mode switch { OasisScaleMode.Native => 0, OasisScaleMode.Custom => 2, _ => 1 };
        Row("成图模式", mode);
        var hint = new Label { AutoSize = true };
        Row("", hint);
        int commonRow = layout.RowCount;
        var scale = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        scale.Items.AddRange(["自动", "全量程", "手动锁定"]);
        scale.SelectedIndex = settings.Scale.Mode switch { OasisScaleMode.Full => 1, OasisScaleMode.Locked => 2, _ => 0 };
        Row("统一范围", scale);
        var commonFields = layout.Controls.Cast<Control>().Where(c => layout.GetRow(c) == commonRow).ToArray();
        int lockRow = layout.RowCount;
        string Limit(double limit) => settings.Scale.Mode == OasisScaleMode.Locked ? Value(limit) : "";
        var fieldLimit = Field("磁场上限（± nT）", Limit(settings.Scale.Field));
        var firstLimit = Field("一阶垂导上限（± nT/m）", Limit(settings.Scale.FirstDerivative));
        var secondLimit = Field("二阶垂导上限（± nT/m²）", Limit(settings.Scale.SecondDerivative));
        var lockFields = layout.Controls.Cast<Control>().Where(c => layout.GetRow(c) >= lockRow).ToArray();
        int customRow = layout.RowCount;
        var colours = settings.Scale.Custom;
        var table = Field("Oasis 色卡（.tbl）", colours?.Table ?? "");
        var browse = UiComponents.Button("选择色卡…", (_, _) =>
        {
            using var file = new OpenFileDialog { Filter = "Oasis 色卡|*.tbl" };
            if (File.Exists(executable.Text.Trim())) file.InitialDirectory = OasisColourTable.Folder(executable.Text.Trim());
            if (file.ShowDialog(dialog) == DialogResult.OK) table.Text = file.FileName;
        }, UiButtonRole.Subtle);
        Row("", browse);
        var fieldRange = Field("磁场下限、上限（nT）", Range(colours?.Field));
        var firstRange = Field("一阶下限、上限（nT/m）", Range(colours?.First));
        var secondRange = Field("二阶下限、上限（nT/m²）", Range(colours?.Second));
        foreach (var box in new[] { fieldRange, firstRange, secondRange }) box.PlaceholderText = "下限, 上限";
        var gamma = Field("异常增强 γ（0.2–5）", Value(colours?.Gamma ?? 1));
        var customFields = layout.Controls.Cast<Control>().Where(c => layout.GetRow(c) >= customRow).ToArray();
        void UpdateScale()
        {
            foreach (var c in commonFields) c.Visible = mode.SelectedIndex == 1;
            foreach (var c in lockFields) c.Visible = mode.SelectedIndex == 1 && scale.SelectedIndex == 2;
            foreach (var c in customFields) c.Visible = mode.SelectedIndex == 2;
            hint.Text = mode.SelectedIndex switch
            {
                0 => "使用当前 Oasis 默认色卡，每张图独立分级。",
                2 => "输入下限和上限。γ 小于 1 增强弱异常，1 为线性。",
                _ => scale.SelectedIndex switch { 1 => "按量纲共用最大绝对值，向上圆整。",
                    2 => "跨日期、工区对比时，请填相同的上限。", _ => "磁场用全量程，一阶、二阶垂导用 P99。" }
            };
        }
        UpdateScale();
        mode.SelectedIndexChanged += (_, _) => UpdateScale();
        scale.SelectedIndexChanged += (_, _) => UpdateScale();
        OasisCustomColours? custom = null;
        OasisColourRange ParseRange(TextBox box)
        {
            string[] pair = box.Text.Split([',', '，', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (pair.Length != 2) throw new InvalidDataException("请按“下限, 上限”填写各量纲范围。");
            return new(Number(pair[0]), Number(pair[1]));
        }
        var format = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }; format.Items.AddRange(["PNG", "JPG"]); format.SelectedIndex = settings.Format == "JPG" ? 1 : 0;
        Row("图片格式", format);
        ComboBox Multiplier(string name, int value)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 86, AccessibleName = name };
            foreach (int n in OasisDisplayResolution.Choices) box.Items.Add($"{n}×");
            box.SelectedItem = $"{value}×";
            return box;
        }
        var defaults = settings.Resolution;
        var pictureScale = Multiplier("图片显示倍率", defaults.ImageMultiplier);
        var overlayScale = Multiplier("KMZ 显示倍率", defaults.KmzMultiplier);
        var resolution = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        resolution.Controls.AddRange([new Label { Text = "图片", AutoSize = true, Anchor = AnchorStyles.Left },
            pictureScale, new Label { Text = "KMZ", AutoSize = true, Anchor = AnchorStyles.Left }, overlayScale]);
        var contours = new CheckBox
        {
            Name = "oasis.contours", Text = "添加等值线", AccessibleName = "添加等值线",
            AutoSize = true, Anchor = AnchorStyles.Left, Checked = settings.ShowContours
        };
        resolution.Controls.Add(contours);
        Row("显示倍率", resolution);
        Row("", new Label { AutoSize = true, Text = "等值距按网格自动选取，适用于图片和 KMZ。" });
        var advanced = new CheckBox { Text = "高级设置", AutoSize = true };
        Row("", advanced);
        void RefreshAdvanced()
        {
            foreach (Control control in advancedFields) control.Visible = advanced.Checked;
            foreach (Control control in engineFields) control.Visible = advanced.Checked || !File.Exists(executable.Text.Trim());
        }
        advanced.CheckedChanged += (_, _) => RefreshAdvanced();
        RefreshAdvanced();
        var run = UiComponents.Button(workspace ? "应用设置" : "生成成果", (_, _) => { }, UiButtonRole.Primary);
        run.DialogResult = DialogResult.OK;
        void CheckInputs() => run.Enabled = acknowledge?.Checked != false && channelCheck?.Checked != false;
        if (acknowledge != null) acknowledge.CheckedChanged += (_, _) => CheckInputs();
        if (channelCheck != null) channelCheck.CheckedChanged += (_, _) => CheckInputs();
        CheckInputs();
        var cancel = UiComponents.Button("取消", (_, _) => { }, UiButtonRole.Subtle);
        cancel.DialogResult = DialogResult.Cancel;
        var actions = new FlowLayoutPanel { Margin = new Padding(0, 8, 0, 0) };
        actions.Controls.AddRange([run, cancel]);
        UiComponents.SetDialogContent(dialog, body, actions, new Padding(14));
        dialog.AcceptButton = run;
        dialog.CancelButton = cancel;
        dialog.FormClosing += (sender, e) =>
        {
            if (dialog.DialogResult != DialogResult.OK) return;
            if (!TryReductionThreshold(out _))
            {
                e.Cancel = true;
                MessageBox.Show(dialog, "化极／化赤倾角阈值应为 0–90°。", "倾角阈值");
                advanced.Checked = true;
                threshold.Focus();
                return;
            }
            if (mode.SelectedIndex == 2)
            {
                try
                {
                    custom = new(table.Text.Trim(), ParseRange(fieldRange), ParseRange(firstRange), ParseRange(secondRange), Number(gamma.Text));
                    custom.Validate();
                }
                catch (Exception ex) when (ex is InvalidDataException or FormatException or OverflowException)
                {
                    e.Cancel = true;
                    MessageBox.Show(dialog, ex is InvalidDataException ? ex.Message : "请核对三个范围及 γ 的数值。", "自定义色标");
                }
                return;
            }
            if (mode.SelectedIndex != 1 || scale.SelectedIndex != 2) return;
            foreach (var box in new[] { fieldLimit, firstLimit, secondLimit })
            {
                if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                    double.IsFinite(value) && value > 0) continue;
                e.Cancel = true;
                MessageBox.Show(dialog, "请填写大于零的有限色标上限。", "锁定色标");
                box.Focus();
                break;
            }
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
        static double Number(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        var options = new OasisMapOptions(executable.Text.Trim(), Number(distance.Text), Number(bearing.Text),
            int.Parse(first.Text), int.Parse(step.Text), int.Parse(last.Text), Number(strip.Text),
            presets.CheckedItems.Cast<int>().Select(h => (double)h).Concat(
                heights.Text.Split([',', '，', ';', '；', ' '], StringSplitOptions.RemoveEmptyEntries).Select(Number)).Distinct().ToArray(), format.Text,
            int.Parse(hanning.Text), Number(amplitude.Text))
        {
            ProjectionMode = projectionMode,
            ExpectedProjection = check,
            ExpectedInputSha256 = workspace ? null : prep.InputSha256,
            AreaTitle = title.Text,
            ShowContours = contours.Checked,
            Resolution = new(OasisDisplayResolution.Choices[pictureScale.SelectedIndex],
                OasisDisplayResolution.Choices[overlayScale.SelectedIndex]),
            ReductionInclinationThreshold = Number(threshold.Text),
            Scale = mode.SelectedIndex == 0 ? new(OasisScaleMode.Native)
                : mode.SelectedIndex == 2 ? new(OasisScaleMode.Custom) { Custom = custom }
                : scale.SelectedIndex == 2
                ? new(OasisScaleMode.Locked, Number(fieldLimit.Text), Number(firstLimit.Text), Number(secondLimit.Text))
                : new(scale.SelectedIndex == 1 ? OasisScaleMode.Full : OasisScaleMode.Auto)
        };
        return options;
    }

    private string RegisterOasisMapResult(string result)
    {
        var maps = ProcessingSession.MapFilesForRegistration(result);
        RegisterGeneratedBusinessFiles(maps, "oasis_magnetic_maps");
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(result, "result.json")));
        var palette = report.RootElement.GetProperty("palette");
        string summary = $"{palette.GetProperty("mode").GetString()} · {palette.GetProperty("name").GetString()}";
        if (palette.TryGetProperty("symmetricLimitsByUnit", out var limits))
            summary += "    " + string.Join("    ", limits.EnumerateObject().Select(p => $"±{p.Value.GetDouble():G7} {p.Name}"));
        else
            summary += " · " + string.Join("、", palette.GetProperty("distribution").EnumerateArray().Select(p => p.GetString()));
        SetStatus("成图完成    " + summary);
        return summary + Environment.NewLine + Path.Combine(result, "maps");
    }

    private static string FindOasisEngine() => OasisMapJob.FindEngine();
}
