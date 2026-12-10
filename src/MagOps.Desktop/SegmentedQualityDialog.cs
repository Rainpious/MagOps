using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using MagOps.Core;
using MagOps.Core.Analysis;
using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed class SegmentedQualityDialog : Form
{
    private readonly ComboBox _metric = Choice("验算指标"), _crs = Choice("实飞坐标系"), _mag = Choice("磁场列");
    private readonly TextBox _csv = PathBox("实飞 CSV"), _zip = PathBox("设计航线 ZIP");
    private readonly CheckBox _confirmNt = new() { Text = "已核对所用磁场列，单位为 nT", AutoSize = true };
    private readonly CheckBox _filter = new() { Text = "按水平梯度筛选", AutoSize = true };
    private readonly NumericUpDown _limit = new() { Minimum = .01m, Maximum = 1000000, Value = 600, DecimalPlaces = 2, Width = 104 };
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly DataGridView _matches = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false,
        AccessibleName = "实飞测线与设计测线对应"
    };
    private readonly Control _zipRow, _magRow, _gradientRow, _crsLabel;
    private readonly Button _previewButton, _useSuggestedCrs, _runButton, _open;
    private OffsetImportPreview? _preview;
    private int? _suggestedEpsg;
    private string? _output;
    private string? _csvIssue;
    private bool _loadingDrop;

    public SegmentedQualityDialog(string? csv = null, bool offset = false, string? zip = null, bool filter = false, bool confirmNt = false)
    {
        Text = "已分线 CSV 验算";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(850, 560);
        MinimumSize = new Size(620, 440);
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _metric.Items.AddRange(["动态噪声", "设计偏航距"]);
        _metric.SelectedIndex = offset ? 1 : 0;
        var dropLabel = new Label
        {
            Text = "拖入实飞 CSV 和航线 ZIP，也可分开拖入",
            AccessibleName = "拖入实飞 CSV 和航线 ZIP",
            AutoSize = true,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = UiTheme.AccentSoft,
            ForeColor = UiTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            MinimumSize = new Size(0, 38),
            Margin = new Padding(3, 6, 3, 6)
        };
        Wide(dropLabel);
        Add("验算指标", _metric);
        Add("实飞 CSV", FileRow(_csv, "CSV|*.csv"));
        _zipRow = FileRow(_zip, "ZIP|*.zip");
        var zipLabel = Add("设计航线", _zipRow);
        var magColumnLabel = Add("磁场列", _mag);
        _magRow = Flow(_confirmNt);
        var magLabel = Add("磁值确认", _magRow);
        _gradientRow = Flow(_filter, _limit, new Label { Text = "nT/km", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
        var gradientLabel = Add("梯度筛选", _gradientRow);
        _crs.Items.AddRange(["请选择", "EPSG:3375  GDM2000 / Peninsula RSO", "EPSG:3168  Kertau / RSO Malaya", "EPSG:4326  WGS84 经纬度"]);
        _crs.SelectedIndex = 0;
        _crsLabel = Add("实飞坐标系", _crs);

        _previewButton = UiComponents.Button("预览对应", (_, _) => Safe(Preview));
        _useSuggestedCrs = UiComponents.Button("使用候选坐标系并预览", (_, _) => Safe(UseSuggestedCrs));
        _useSuggestedCrs.Visible = false;
        _runButton = UiComponents.Button("计算并导出…", (_, _) => Safe(ChooseOutput), UiButtonRole.Primary);
        _open = UiComponents.Button("打开成果目录", (_, _) => Safe(() =>
        {
            if (_output is { } path) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }));
        var close = UiComponents.Button("关闭", (_, _) => Close(), UiButtonRole.Subtle);
        Wide(_status);
        Wide(_matches, SizeType.Percent);
        Wide(Flow(_previewButton, _useSuggestedCrs, _runButton, _open, close));
        Controls.Add(root);
        root.SizeChanged += (_, _) => _status.MaximumSize = new Size(Math.Max(240, root.ClientSize.Width - root.Padding.Horizontal - 12), 0);
        CancelButton = close;

        if (string.Equals(Path.GetExtension(csv), ".csv", StringComparison.OrdinalIgnoreCase)) _csv.Text = csv;
        if (string.Equals(Path.GetExtension(zip), ".zip", StringComparison.OrdinalIgnoreCase)) _zip.Text = zip;
        _filter.Checked = filter;
        ReadCsvColumns();
        _confirmNt.Checked = confirmNt;
        _csv.TextChanged += (_, _) => { if (!_loadingDrop) { ReadCsvColumns(); InputsChanged(); } };
        _zip.TextChanged += (_, _) => { if (!_loadingDrop) InputsChanged(); };
        _metric.SelectedIndexChanged += (_, _) => { if (!_loadingDrop) InputsChanged(); };
        _crs.SelectedIndexChanged += (_, _) => InputsChanged();
        _filter.CheckedChanged += (_, _) => InputsChanged();
        _confirmNt.CheckedChanged += (_, _) => UpdateReadiness();
        _mag.SelectedIndexChanged += (_, _) => { _confirmNt.Checked = false; UpdateReadiness(); };
        foreach (Control target in new Control[] { this, root, dropLabel, _csv, _csv.Parent!, _zip, _zipRow, _matches })
            FileDropSupport.EnableMultiple(target, files =>
            {
                var (observed, design) = IdentifyDroppedFiles(files);
                _loadingDrop = true;
                BeginInvoke((Action)(() =>
                {
                    try
                    {
                        if (design is not null)
                        {
                            _zip.Text = design;
                            _metric.SelectedIndex = 1;
                        }
                        if (observed is not null)
                        {
                            _csv.Text = observed;
                            ReadCsvColumns();
                        }
                    }
                    finally { _loadingDrop = false; }
                    InputsChanged();
                }));
            }, IsSegmentedInputFile, canImport: () => !_loadingDrop, onError: message => _status.Text = message);
        InputsChanged();
        UiTheme.Apply(this);
        UiLayout.FitFormToWorkingArea(this);

        void InputsChanged()
        {
            zipLabel.Visible = _zipRow.Visible = Offset;
            magColumnLabel.Visible = _mag.Visible = !Offset;
            magLabel.Visible = _magRow.Visible = !Offset;
            gradientLabel.Visible = _gradientRow.Visible = !Offset;
            _crsLabel.Visible = _crs.Visible = Offset || _filter.Checked;
            dropLabel.Text = Offset ? "拖入实飞 CSV 和航线 ZIP，也可分开拖入" : "拖入实飞 CSV";
            _matches.Visible = Offset;
            _limit.Enabled = _filter.Checked;
            _preview = null;
            _suggestedEpsg = null;
            _useSuggestedCrs.Visible = false;
            _matches.DataSource = null;
            UpdateReadiness();
        }

        Label Add(string title, Control field)
        {
            int row = root.RowCount++;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label = new Label { Text = title, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
            root.Controls.Add(label, 0, row);
            root.Controls.Add(field, 1, row);
            return label;
        }

        void Wide(Control field, SizeType size = SizeType.AutoSize)
        {
            int row = root.RowCount++;
            root.RowStyles.Add(size == SizeType.Percent ? new RowStyle(size, 100) : new RowStyle(size));
            root.Controls.Add(field, 0, row);
            root.SetColumnSpan(field, 2);
        }
    }

    private bool Offset => _metric.SelectedIndex == 1;
    private int? Epsg => _crs.SelectedIndex switch { 1 => 3375, 2 => 3168, 3 => 4326, _ => null };

    private void ReadCsvColumns()
    {
        _mag.Items.Clear();
        _confirmNt.Checked = false;
        _csvIssue = null;
        if (string.IsNullOrWhiteSpace(_csv.Text)) return;
        try
        {
            string path = _csv.Text.Trim();
            string[] headers = BusyOperationDialog.Run(this, "实飞 CSV", "正在识别磁场列…",
                () => new TextTableAnalysisService().Read(path).Headers);
            _mag.Items.AddRange(headers);
            if (QualityHeaderRecognition.Suggest(headers).Single(item => item.Field == "mag").Column is { } index)
                _mag.SelectedIndex = index;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { _csvIssue = "实飞 CSV 无法读取：" + ex.Message; }
    }

    private string? MagneticColumn => _mag.SelectedItem as string;
    private bool ExplicitNt => MagneticColumn is { } name && QualityHeaderRecognition.HasExplicitNtUnit(name);

    private string? InputIssue(bool requireOffsetCrs = true)
    {
        if (string.IsNullOrWhiteSpace(_csv.Text)) return "请选择实飞 CSV。";
        if (_csvIssue is not null) return _csvIssue;
        if (!File.Exists(_csv.Text.Trim())) return "实飞 CSV 已移动或不可访问，请重新选择。";
        if (Offset)
        {
            if (!File.Exists(_zip.Text.Trim())) return "请选择包含 GPX 测线两端点的设计航线 ZIP。";
            if (requireOffsetCrs && Epsg is null) return "请选择实飞坐标系，也可以点击“查找坐标系候选”。";
            return null;
        }
        if (MagneticColumn is null) return "请选择要计算的磁场列。";
        if (!ExplicitNt && !_confirmNt.Checked) return $"请核对“{MagneticColumn}”的单位并勾选 nT 确认。";
        if (_filter.Checked && Epsg is null) return "梯度筛选需要实飞坐标系。请选择坐标系，或取消梯度筛选继续计算。";
        return null;
    }

    private void UpdateReadiness()
    {
        _confirmNt.Enabled = MagneticColumn is not null && !ExplicitNt;
        _confirmNt.Text = ExplicitNt ? "已从磁场列表头识别单位 nT" : "已核对所用磁场列，单位为 nT";
        string? issue = InputIssue();
        _previewButton.AccessibleName = _previewButton.Text = Epsg is null ? "查找坐标系候选" : "预览对应";
        _previewButton.Visible = _previewButton.Enabled = Offset && InputIssue(requireOffsetCrs: false) is null;
        _runButton.Visible = _runButton.Enabled = issue is null && (!Offset || _preview?.ConfirmationId is not null);
        _open.Visible = _open.Enabled = _output is not null;
        ShowNextAction();
        _status.Text = issue ?? (Offset ? "输入已齐备，请预览并核对测线对应。" : "输入已齐备，可以计算并导出。");
    }

    private void Preview()
    {
        if (InputIssue(requireOffsetCrs: false) is { } issue) throw new InvalidDataException(issue);
        string csv = _csv.Text.Trim(), zip = _zip.Text.Trim();
        int? selectedEpsg = Epsg;
        var assessment = BusyOperationDialog.Run(this, "偏航距", "正在核对坐标系和测线对应…",
            () => new QualityOffsetImport().AssessCoordinates(csv, zip, selectedEpsg));
        var preview = assessment.Selected;
        _preview = preview;
        _matches.DataSource = preview?.Matches.OrderBy(m => m.ObservedLine, SurveyLineNameOrder.Comparer).Select(m => new
        {
            实飞测线 = m.ObservedLine,
            设计测线 = m.Proposed?.DesignLine,
            设计端点来源 = m.Proposed?.ArchiveEntry,
            记录数 = m.Records,
            状态 = m.Proposed is not null ? "可确认" : "待核对"
        }).ToArray();
        _suggestedEpsg = assessment.SuggestedEpsg;
        _useSuggestedCrs.Visible = _suggestedEpsg is not null;
        if (_suggestedEpsg is { } suggested)
            _useSuggestedCrs.AccessibleName = _useSuggestedCrs.Text = $"使用 EPSG:{suggested} 并预览";

        int matches = preview?.Matches.Count(m => m.Proposed is not null) ?? 0;
        string status = preview switch
        {
            null when selectedEpsg is null => "请选择实飞坐标系。",
            null => $"实飞 CSV 缺少 EPSG:{selectedEpsg} 需要的坐标列。",
            _ when preview.InvalidCoordinates == preview.Records =>
                $"EPSG:{selectedEpsg} 无法解释这 {preview.Records:N0} 条记录的坐标。" +
                (selectedEpsg == 4326 ? "请核对 X/Y 是否为米制平面坐标。" : "请核对坐标系、坐标列和数值。"),
            _ when matches == 0 => $"EPSG:{selectedEpsg} 下暂未找到唯一对应，请核对实飞坐标系和设计航线版本。",
            _ => $"已读取 {preview.ObservedLines} 条实飞线，其中 {matches} 条有唯一对应。核对下表后计算并导出。"
        };
        if (_suggestedEpsg is { } code)
        {
            var trial = assessment.Candidates.Single(candidate => candidate.Epsg == code);
            status += $" 候选 EPSG:{code} 可唯一对应 {trial.CorrespondingLines}/{trial.ObservedLines} 条线。";
        }
        else if (selectedEpsg is null || matches == 0)
        {
            var candidates = assessment.Candidates.Where(candidate => candidate.CorrespondingLines > 0);
            string counts = string.Join("，", candidates.Select(candidate =>
                $"EPSG:{candidate.Epsg} {candidate.CorrespondingLines}/{candidate.ObservedLines} 条"));
            status += counts.Length > 0 ? $" 试配结果为 {counts}。" : " 现有坐标系未给出可用候选。";
        }
        _status.Text = status;
        _runButton.Visible = _runButton.Enabled = preview?.ConfirmationId is not null;
        ShowNextAction();
    }

    private void ShowNextAction(bool exported = false)
    {
        UiComponents.SetButtonRole(_previewButton, Offset && !_runButton.Enabled && _suggestedEpsg is null
            ? UiButtonRole.Primary : UiButtonRole.Neutral);
        UiComponents.SetButtonRole(_useSuggestedCrs, _suggestedEpsg is not null ? UiButtonRole.Primary : UiButtonRole.Neutral);
        UiComponents.SetButtonRole(_runButton, !exported && _runButton.Enabled && _suggestedEpsg is null
            ? UiButtonRole.Primary : UiButtonRole.Neutral);
        UiComponents.SetButtonRole(_open, exported ? UiButtonRole.Primary : UiButtonRole.Neutral);
    }

    private void UseSuggestedCrs()
    {
        if (_suggestedEpsg is not { } code) return;
        _crs.SelectedIndex = code switch { 3375 => 1, 3168 => 2, 4326 => 3, _ => 0 };
        Preview();
    }

    private (string Csv, string Zip, int Code) OffsetInput() =>
        (_csv.Text.Trim(), _zip.Text.Trim(), Epsg ?? throw new InvalidDataException("请先确认实飞坐标系。"));

    private void ChooseOutput()
    {
        if (InputIssue() is { } issue) throw new InvalidDataException(issue);
        if (Offset && _preview?.ConfirmationId is null) throw new InvalidDataException("请先预览测线对应。");
        if (Offset && _preview is { } preview)
        {
            int matches = preview.Matches.Count(match => match.Proposed is not null);
            if (matches < preview.ObservedLines &&
                MessageBox.Show(this, $"本次仅导出已对应的 {matches} 条测线，其余 {preview.ObservedLines - matches} 条不参与统计。继续导出？",
                    Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
        }
        using var picker = new FolderBrowserDialog { Description = "选择质量验算成果目录", ShowNewFolderButton = true };
        var files = FileInteractions.For(this, "quality-output", "output");
        files.Prepare(picker, _output is null ? "" : Path.GetDirectoryName(_output) ?? "");
        if (picker.ShowDialog(this) == DialogResult.OK)
        {
            ExportTo(picker.SelectedPath);
            if (_output is { } path) files.OutputSucceeded(path, directory: true);
        }
    }

    private void ExportTo(string parent)
    {
        if (InputIssue() is { } issue) throw new InvalidDataException(issue);
        if (Offset)
        {
            var (csv, zip, epsg) = OffsetInput();
            string confirmation = _preview?.ConfirmationId ?? throw new InvalidDataException("请先预览测线对应。");
            var result = BusyOperationDialog.Run(this, "偏航距", "正在计算并导出偏航距…",
                () => new QualityOffsetImport().Run(csv, zip, epsg, confirmation, parent));
            _output = result.Directory;
            _status.Text = $"已导出 {result.MatchedLines} 条对应测线，{result.Metric.ValidCount:N0} 个有效点，{result.EndOutsidePoints} 个端外点。平均偏航距 {Format(result.Metric.Value)} m。";
        }
        else
        {
            string csv = _csv.Text.Trim();
            var options = new DynamicNoiseImportOptions(MagneticColumn: MagneticColumn, ConfirmNt: _confirmNt.Checked, Epsg: Epsg,
                GradientLimitNtKm: _filter.Checked ? (double)_limit.Value : null);
            var result = BusyOperationDialog.Run(this, "动态噪声", "正在计算并导出动态噪声…",
                () => new QualityDynamicNoiseImport().Run(csv, parent, options));
            _output = result.Directory;
            _status.Text = $"已导出 {result.ValidLines} 条有效线，{result.Metric.ValidCount:N0} 个有效窗口。全表 Sv {Format(result.Metric.Value)} nT，逐线等权均值 {Format(result.EqualLineMeanNt)} nT。";
        }
        _open.Visible = _open.Enabled = true;
        ShowNextAction(exported: true);
    }

    private void Safe(Action work)
    {
        try { work(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or IOException or
            UnauthorizedAccessException or CryptographicException or System.Xml.XmlException or System.ComponentModel.Win32Exception)
        {
            _status.Text = ex.Message;
        }
    }

    private Control FileRow(TextBox box, string filter)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, AutoSize = true };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(box, 0, 0);
        row.Controls.Add(UiComponents.Button("选择…", (_, _) => Safe(() =>
        {
            using var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
            FileInteractions.For(this, box == _csv ? "quality-source" : "quality-kml").Prepare(dialog, box.Text);
            if (dialog.ShowDialog(this) == DialogResult.OK) box.Text = dialog.FileName;
        })), 1, 0);
        return row;
    }

    internal static bool IsSegmentedInputFile(string path) => FileDropSupport.HasExtension(path, ".csv", ".zip");

    internal static (string? Csv, string? Zip) IdentifyDroppedFiles(IReadOnlyList<string> files)
    {
        var observed = files.Where(path => FileDropSupport.HasExtension(path, ".csv")).ToArray();
        var design = files.Where(path => FileDropSupport.HasExtension(path, ".zip")).ToArray();
        if (files.Count == 0 || observed.Length + design.Length != files.Count || observed.Length > 1 || design.Length > 1)
            throw new InvalidDataException("一次最多拖入一份实飞 CSV 和一份设计航线 ZIP。请分别选择正确的文件。");
        return (observed.SingleOrDefault(), design.SingleOrDefault());
    }

    private static string Format(double? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "—";
    private static ComboBox Choice(string name) => new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = name };
    private static TextBox PathBox(string name) => new() { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = name };
    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        row.Controls.AddRange(controls);
        return row;
    }
}
