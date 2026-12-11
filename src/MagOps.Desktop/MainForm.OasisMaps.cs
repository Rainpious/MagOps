using System.Globalization;
using MagOps.Infrastructure.Services;
using MagOps.Desktop.NativeWpf.Oasis;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private string _latestOasisExport = "";
    private bool _oasisInputIsManual;
    private CancellationTokenSource? _oasisLookup;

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
        inputStatus.Text = "选择一份分线成果，或拖入 CSV / CSV.GZ。";
        var nextStep = Button("前往分线与处理", (_, _) =>
            NavigateFeature(FeatureIds.SegmentationProcessing), UiButtonRole.Subtle);
        nextStep.Visible = false;
        var resultStatus = UiComponents.HelpLabel("");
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
            results.Visible = Directory.Exists(mapsDirectory);
            resultStatus.Text = !results.Visible ? "" : current
                ? "本次已保存 · 单图、KMZ 和合并图"
                : $"当前工区已有图件 · {Directory.GetLastWriteTime(mapsDirectory):yyyy-MM-dd HH:mm}";
            _toolTip.SetToolTip(resultStatus, mapsDirectory);
        }
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 3,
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
        var draw = Button("生成图件与 KMZ…", (_, _) => RunUi("Oasis 航磁成图", () =>
        {
            if (DrawOasisMaps(InputPath()) is not { } result) return;
            ShowMapsResult(result, current: true);
        }), UiButtonRole.Primary);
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
            draw.Enabled = false;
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
                    draw.Enabled = header.Ready;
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
                    if (revision == inputRevision) inputStatus.Text = $"无法读取 {fileName} 的 CSV 表头。{ex.Message}";
                });
            }
        };
        FileDropSupport.EnableSingle(input, path => input.Text = path, OasisSurveyInput.IsSurveyFile,
            onError: _ => SetStatus("请拖入一份分线成果 .csv 或 .csv.gz 文件。"));
        row.Controls.Add(new Label { Text = "分线成果", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        row.Controls.Add(input, 1, 0);
        row.Controls.Add(browse, 2, 0);
        row.Controls.Add(draw, 3, 0);
        row.Controls.Add(inputStatus, 0, 1);
        row.SetColumnSpan(inputStatus, 4);
        row.Controls.Add(nextStep, 0, 2);
        row.SetColumnSpan(nextStep, 4);
        row.ClientSizeChanged += (_, _) =>
        {
            var maximum = new Size(Math.Max(1, row.ClientSize.Width - row.Padding.Horizontal - inputStatus.Margin.Horizontal), 0);
            if (inputStatus.MaximumSize != maximum) inputStatus.MaximumSize = maximum;
        };
        content.Controls.Add(row, 0, 1);
        content.Controls.Add(results, 0, 2);
        page.Controls.Add(content);
        async void RefreshInput()
        {
            _oasisLookup?.Cancel();
            if (_nativeOasisWorkspace is not null) return;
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
        RegisterFeaturePage(FeatureIds.OasisProcessing, page, activated: RefreshInput,
            deactivated: () => _oasisLookup?.Cancel(), contextChanged: _ =>
            {
                _oasisLookup?.Cancel();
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

    private string? DrawOasisMaps(string inputPath)
    {
        var prep = BusyOperationDialog.RunCancellable(this, "检查航磁测点",
            "读取测线、通道与坐标配准信息…", (_, token) => OasisPreparation.Inspect(inputPath, token));
        var (isLevelled, azimuth, spacing, firstCell) = prep;
        FileInteractions.For(this, "processing_oasis").InputSucceeded(inputPath);
        using var dialog = new Form
        {
            Text = "Oasis 航磁成图",
            StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi,
            Size = new Size(720, 520),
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
        Row("输入通道", new Label { AutoSize = true, Text = isLevelled ? "dT · 从成品网格化开始" : "dTgz · 先调用 Oasis 微调平" });
        var reduction = new Label { AutoSize = true, Text = prep.ReductionSummary(OasisMapOptions.DefaultReductionInclinationThreshold) };
        Row("自动化极／化赤", reduction);
        int firstEngineRow = layout.RowCount;
        var executable = Field("Oasis 程序（omscore.exe）", FindOasisEngine());
        var locate = new Button { Text = "选择 Oasis 安装程序…", AutoSize = true };
        locate.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "Oasis 原生程序|omscore.exe" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) executable.Text = picker.FileName;
        };
        Row("", locate);
        int firstAdvancedRow = layout.RowCount;
        var distance = Field("实测线距（m）", spacing.ToString(CultureInfo.InvariantCulture));
        var bearing = Field("测线方位（°，自格网北顺时针）", (Math.Round(azimuth, 2) % 180).ToString("F2", CultureInfo.InvariantCulture));
        var strip = Field("连续空隙判定长度（m）", spacing.ToString(CultureInfo.InvariantCulture));
        var first = Field("候选格距起点（m）", firstCell.ToString());
        var step = Field("候选格距步长（m）", "1");
        var last = Field("候选格距上限（m）", Math.Max(Math.Max(firstCell, 3), Math.Ceiling(spacing / 2)).ToString(CultureInfo.InvariantCulture));
        var hanning = Field("汉宁滤波遍数", "5");
        var threshold = Field("化极／化赤倾角阈值（°）", OasisMapOptions.DefaultReductionInclinationThreshold.ToString(CultureInfo.InvariantCulture));
        bool TryReductionThreshold(out double value) =>
            double.TryParse(threshold.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && OasisMapOptions.IsValidReductionThreshold(value);
        threshold.TextChanged += (_, _) => reduction.Text = TryReductionThreshold(out double value)
            ? prep.ReductionSummary(value) : "倾角阈值应为 0–90°。";
        var amplitude = Field("化极振幅校正倾角（°）", "20");
        var advancedFields = layout.Controls.Cast<Control>().Where(c => layout.GetRow(c) >= firstAdvancedRow).ToArray();
        var engineFields = layout.Controls.Cast<Control>()
            .Where(c => layout.GetRow(c) >= firstEngineRow && layout.GetRow(c) < firstAdvancedRow).ToArray();
        var presets = new CheckedListBox { CheckOnClick = true, Height = 64, Width = 300, IntegralHeight = false };
        foreach (int h in new[] { 0, 20, 50, 100 }) presets.Items.Add(h, h == 20);
        Row("上延距离（m，可多选）", presets);
        var heights = Field("其他上延距离（m）", "");
        heights.PlaceholderText = "可自定多个，例如 30, 75";
        var context = _projectWorkareaContext.Current;
        string area = !_oasisInputIsManual && context.HasWorkarea
            ? Path.GetFileName(context.WorkareaRelativePath) : Path.GetFileNameWithoutExtension(inputPath);
        var title = Field("图件名称", area);
        var scale = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        scale.Items.AddRange(["自动", "全量程", "手动锁定"]);
        scale.SelectedIndex = 0;
        Row("色标", scale);
        var hint = new Label { AutoSize = true, Text = "磁场用全量程，一阶、二阶垂导用 P99" };
        Row("", hint);
        int lockRow = layout.RowCount;
        var fieldLimit = Field("磁场上限（± nT）", "");
        var firstLimit = Field("一阶垂导上限（± nT/m）", "");
        var secondLimit = Field("二阶垂导上限（± nT/m²）", "");
        var lockFields = layout.Controls.Cast<Control>().Where(c => layout.GetRow(c) >= lockRow).ToArray();
        void UpdateScale()
        {
            foreach (var c in lockFields) c.Visible = scale.SelectedIndex == 2;
            hint.Text = scale.SelectedIndex switch { 1 => "三组色标均按最大绝对值向上圆整",
                2 => "各量纲使用填写值，多个高度共用范围", _ => "磁场用全量程，一阶、二阶垂导用 P99" };
        }
        UpdateScale();
        scale.SelectedIndexChanged += (_, _) => UpdateScale();
        var format = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }; format.Items.AddRange(["PNG", "JPG"]); format.SelectedIndex = 0;
        Row("成果图片（同时保存 KMZ）", format);
        var advanced = new CheckBox { Text = "高级设置", AutoSize = true };
        Row("", advanced);
        void RefreshAdvanced()
        {
            foreach (Control control in advancedFields) control.Visible = advanced.Checked;
            foreach (Control control in engineFields) control.Visible = advanced.Checked || !File.Exists(executable.Text.Trim());
        }
        advanced.CheckedChanged += (_, _) => RefreshAdvanced();
        RefreshAdvanced();
        var run = UiComponents.Button("生成成果", (_, _) => { }, UiButtonRole.Primary);
        run.DialogResult = DialogResult.OK;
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
            if (scale.SelectedIndex != 2) return;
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
        if (dialog.ShowDialog(this) != DialogResult.OK) return null;
        static double Number(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        var options = new OasisMapOptions(executable.Text.Trim(), Number(distance.Text), Number(bearing.Text),
            int.Parse(first.Text), int.Parse(step.Text), int.Parse(last.Text), Number(strip.Text),
            presets.CheckedItems.Cast<int>().Select(h => (double)h).Concat(
                heights.Text.Split([',', '，', ';', '；', ' '], StringSplitOptions.RemoveEmptyEntries).Select(Number)).Distinct().ToArray(), format.Text,
            int.Parse(hanning.Text), Number(amplitude.Text))
        {
            AreaTitle = title.Text,
            ReductionInclinationThreshold = Number(threshold.Text),
            Scale = scale.SelectedIndex == 2
                ? new(OasisScaleMode.Locked, Number(fieldLimit.Text), Number(firstLimit.Text), Number(secondLimit.Text))
                : new(scale.SelectedIndex == 1 ? OasisScaleMode.Full : OasisScaleMode.Auto)
        };
        var parent = ResolveToolOutputDirectory("processing_oasis", "Oasis 航磁成图");
        string result = BusyOperationDialog.RunCancellable(this, "Oasis 航磁成图", "正在准备成图作业…",
            (progress, token) => OasisMapJob.Run(inputPath, parent, options, OasisMapImage.Export, progress, token));
        RegisterOasisMapResult(result);
        FileInteractions.For(this, "processing_oasis", "output").OutputSucceeded(result, directory: true);
        return result;
    }

    private string RegisterOasisMapResult(string result)
    {
        var maps = Directory.GetFiles(Path.Combine(result, "maps")).Order().Append(Path.Combine(result, "result.json")).ToList();
        RegisterGeneratedBusinessFiles(maps, "oasis_magnetic_maps");
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(result, "result.json")));
        var limits = report.RootElement.GetProperty("palette").GetProperty("symmetricLimitsByUnit").EnumerateObject();
        string summary = string.Join("    ", limits.Select(p => $"±{p.Value.GetDouble():G7} {p.Name}"));
        SetStatus("成图完成    " + summary);
        return summary + Environment.NewLine + Path.Combine(result, "maps");
    }

    private static string FindOasisEngine() => OasisMapJob.FindEngine();
}
