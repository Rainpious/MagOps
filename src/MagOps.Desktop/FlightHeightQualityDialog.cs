using System.Diagnostics;
using MagOps.Core.Analysis;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed record FlightHeightDefaults(string Csv, string Dem, string Output);

internal sealed class FlightHeightQualityDialog : Form
{
    private readonly TextBox _csv = PathBox("实飞 CSV"), _dem = PathBox("DEM");
    private readonly TextBox _observedDatum = new() { PlaceholderText = "实测海拔基准", Width = 130, AccessibleName = "实测海拔基准" };
    private readonly TextBox _demDatum = new() { PlaceholderText = "DEM 高程基准", Width = 130, AccessibleName = "DEM 高程基准" };
    private readonly TextBox _evidence = new() { PlaceholderText = "输入高程基准的依据", Dock = DockStyle.Fill, AccessibleName = "高程基准依据" };
    private readonly CheckBox _basis = new() { Text = "已核实两项高程基准相容，单位均为米", AutoSize = true };
    private readonly ComboBox _crs = Choice("实飞坐标系");
    private readonly ComboBox[] _columns = [Choice("测线号列"), Choice("经度或东坐标列"), Choice("纬度或北坐标列"), Choice("实测海拔列")];
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly DataGridView _lines = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, AccessibleName = "飞高逐线统计",
        ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.False }
    };
    private readonly Button _calculate, _export, _open;
    private readonly FlightHeightDefaults _defaults;
    private TextTable? _table;
    private string _sourceHash = "";
    private string _demHash = "";
    private QualityFlightHeightResult? _result;
    private string? _output;
    private bool _loading;
    private string _calculationSummary = "";

    internal FlightHeightQualityDialog(FlightHeightDefaults defaults)
    {
        _defaults = defaults;
        Text = "飞高验算";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(860, 640);
        MinimumSize = new Size(620, 470);
        AutoScaleMode = AutoScaleMode.Dpi;
        ShowInTaskbar = false;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var drop = UiComponents.HelpLabel("拖入实飞 CSV 或 DEM。逐点飞高＝实测海拔－DEM 高程。");
        Row(drop);
        Row(FileRow("实飞 CSV", _csv, "CSV|*.csv", path => LoadInputs(path, null)));
        Row(FileRow("DEM", _dem, "地形|*.tif;*.tiff;*.terrain.json", path => LoadInputs(null, path)));

        var showFields = new CheckBox { Text = "坐标系与字段", AutoSize = true };
        var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Visible = false };
        _crs.Items.AddRange(["待确认坐标系", "WGS84 经纬度", "EPSG:3375 Peninsula RSO", "EPSG:3168 RSO Malaya"]);
        _crs.SelectedIndex = 0;
        fields.Controls.Add(_crs);
        fields.Controls.AddRange(_columns);
        showFields.CheckedChanged += (_, _) => fields.Visible = showFields.Checked;
        Row(showFields);
        Row(fields);

        var showBasis = new CheckBox { Text = "核对高程基准", AutoSize = true };
        var basisFields = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Visible = false, ColumnCount = 1 };
        basisFields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        basisFields.Controls.Add(Flow(_observedDatum, _demDatum), 0, 0);
        basisFields.Controls.Add(_evidence, 0, 1);
        basisFields.Controls.Add(_basis, 0, 2);
        showBasis.CheckedChanged += (_, _) => basisFields.Visible = showBasis.Checked;
        Row(showBasis);
        Row(basisFields);
        Row(_status);
        Row(_lines, fill: true);
        _calculate = UiComponents.Button("计算飞高", (_, _) => Safe(Calculate), UiButtonRole.Primary);
        _export = UiComponents.Button("导出表格…", (_, _) => Safe(ChooseOutput));
        _open = UiComponents.Button("打开成果目录", (_, _) => Safe(() =>
        {
            if (_output is { } path) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }));
        var close = UiComponents.Button("关闭", (_, _) => Close(), UiButtonRole.Subtle);
        CancelButton = close;
        Row(Flow(_calculate, _export, _open, close));
        Controls.Add(root);
        root.SizeChanged += (_, _) => _status.MaximumSize = new Size(Math.Max(200, root.Width - root.Padding.Horizontal - 8), 0);

        _crs.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _table is null) return;
            var suggested = QualityFlightHeightImport.SuggestColumns(_table.Headers, Epsg);
            _columns[1].SelectedIndex = (suggested.X ?? -1) + 1;
            _columns[2].SelectedIndex = (suggested.Y ?? -1) + 1;
            ResetResult();
        };
        foreach (var column in _columns)
            column.SelectedIndexChanged += (_, _) =>
            {
                if (column == _columns[3]) _basis.Checked = false;
                ResetResult();
            };
        foreach (var input in new[] { _observedDatum, _demDatum, _evidence })
            input.TextChanged += (_, _) => { _basis.Checked = false; ResetResult(); };
        _basis.CheckedChanged += (_, _) => ResetResult();
        FileDropSupport.EnableMultiple(this, Drop, IsHeightInput, canImport: () => !_loading, onError: ShowError);
        FileDropSupport.EnableMultiple(drop, Drop, IsHeightInput, canImport: () => !_loading, onError: ShowError);
        FileDropSupport.EnableMultiple(_csv, Drop, IsHeightInput, canImport: () => !_loading, onError: ShowError);
        FileDropSupport.EnableMultiple(_dem, Drop, IsHeightInput, canImport: () => !_loading, onError: ShowError);
        ResetResult();
        UiTheme.Apply(this);
        UiLayout.FitFormToWorkingArea(this);

        void Row(Control control, bool fill = false)
        {
            int row = root.RowCount++;
            root.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            root.Controls.Add(control, 0, row);
        }

        void Drop(IReadOnlyList<string> paths) => BeginInvoke((Action)(() => Safe(() => LoadInputs(
            paths.FirstOrDefault(path => FileDropSupport.HasExtension(path, ".csv")),
            paths.FirstOrDefault(IsTerrainInput)))));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (File.Exists(_defaults.Csv) || File.Exists(_defaults.Dem))
            BeginInvoke((Action)(() => Safe(() => LoadInputs(
                File.Exists(_defaults.Csv) ? _defaults.Csv : null, File.Exists(_defaults.Dem) ? _defaults.Dem : null))));
    }

    internal static bool IsTerrainInput(string path) =>
        FileDropSupport.HasExtension(path, ".tif", ".tiff") || path.EndsWith(".terrain.json", StringComparison.OrdinalIgnoreCase);
    internal static bool IsHeightInput(string path) => FileDropSupport.HasExtension(path, ".csv") || IsTerrainInput(path);

    private int? Epsg => _crs.SelectedIndex switch { 1 => 4326, 2 => 3375, 3 => 3168, _ => null };
    private QualityFlightHeightColumns Columns => new(Index(0), Index(1), Index(2), Index(3));
    private int? Index(int field) => _columns[field].SelectedIndex > 0 ? _columns[field].SelectedIndex - 1 : null;

    private void LoadInputs(string? csv, string? dem)
    {
        _loading = true;
        try
        {
            if (csv is not null)
            {
                var loaded = BusyOperationDialog.Run(this, "读取实飞 CSV", "识别测线号、水平坐标和实测海拔…", () =>
                {
                    string hash = QualityCheckService.Hash(csv);
                    var table = new TextTableAnalysisService().Read(csv);
                    if (QualityCheckService.Hash(csv) != hash) throw new IOException("导入期间 CSV 已变化，请重新选择。");
                    return (hash, table);
                });
                _table = loaded.table;
                _sourceHash = loaded.hash;
                _csv.Text = Path.GetFullPath(csv);
                var proposed = QualityFlightHeightImport.SuggestColumns(loaded.table.Headers, null);
                _crs.SelectedIndex = proposed.X is not null && proposed.Y is not null ? 1 : 0;
                var mappings = new[] { proposed.Line, proposed.X, proposed.Y, proposed.Altitude };
                for (int i = 0; i < _columns.Length; i++)
                {
                    var field = _columns[i];
                    field.Items.Clear();
                    field.Items.Add("未选择 " + field.AccessibleName);
                    field.Items.AddRange(loaded.table.Headers);
                    field.SelectedIndex = (mappings[i] ?? -1) + 1;
                }
                _observedDatum.Clear();
                _evidence.Clear();
                _basis.Checked = false;
                FileInteractions.For(this, "quality-flight-height-csv").InputSucceeded(csv);
            }
            if (dem is not null)
            {
                _dem.Text = Path.GetFullPath(dem);
                _basis.Checked = false;
                _demHash = "";
                _demDatum.Clear();
                var terrain = BusyOperationDialog.Run(this, "读取 DEM", "正在读取 DEM 的垂直基准…",
                    () => (Datum: QualityFlightHeightImport.ReadDemDatum(dem), Hash: new TerrainSetSampler(dem).ContentSha256));
                _demDatum.Text = terrain.Datum;
                _demHash = terrain.Hash;
                FileInteractions.For(this, "quality-flight-height-dem").InputSucceeded(dem);
            }
        }
        finally { _loading = false; ResetResult(); }
    }

    private void ResetResult()
    {
        if (_loading) return;
        _result = null;
        _output = null;
        _calculationSummary = "";
        _lines.DataSource = null;
        _open.Enabled = _export.Enabled = false;
        _calculate.Enabled = _table is not null;
        if (_table is null) { _status.Text = "请选择含测线号和实测海拔的实飞 CSV。"; return; }
        var columns = Columns;
        var missing = new List<string>();
        if (columns.Line is null) missing.Add("测线号");
        if (Epsg is null || columns.X is null || columns.Y is null) missing.Add("实飞坐标系或坐标列");
        if (columns.Altitude is null) missing.Add("实测海拔");
        if (string.IsNullOrWhiteSpace(_dem.Text)) missing.Add("DEM");
        if (!_basis.Checked || string.IsNullOrWhiteSpace(_observedDatum.Text) ||
            string.IsNullOrWhiteSpace(_demDatum.Text) || string.IsNullOrWhiteSpace(_evidence.Text))
            missing.Add("相容的高程基准依据");
        _status.Text = $"已载入 {_table.Rows.Count:N0} 个观测点。" +
            (missing.Count > 0 ? "待补 " + string.Join("、", missing) + "。可先计算并导出当前可用结果。" : "可以计算逐点和逐线飞高。");
    }

    private void Calculate()
    {
        if (_table is not { } table) return;
        string csv = _csv.Text, hash = _sourceHash, dem = _dem.Text;
        var columns = Columns;
        int? epsg = Epsg;
        var options = new DemHeightOptions
        {
            DemPath = dem, ObservationHeightDatum = _observedDatum.Text.Trim(), DemHeightDatum = _demDatum.Text.Trim(),
            CompatibilityEvidence = _evidence.Text.Trim(), CompatibilityConfirmed = _basis.Checked, ConfirmedDemSha256 = _demHash
        };
        var result = BusyOperationDialog.RunCancellable(this, "计算飞高", "正在逐点取 DEM 高程并按测线统计…",
            (_, token) => QualityFlightHeightImport.Calculate(csv, hash, table, columns, epsg, options, token));
        _result = result;
        _export.Enabled = true;
        _lines.DataSource = result.Lines.Select(line => new
        {
            测线号 = line.Name, 平均飞高_m = line.MeanHeightM, 有效点数 = line.ValidPoints,
            总点数 = line.TotalPoints, 负值点数 = line.NegativePoints, 状态 = line.Status
        }).ToArray();
        if (_lines.Columns["平均飞高_m"] is { } mean)
        {
            mean.HeaderText = "平均飞高 (m)";
            mean.FillWeight = 132;
            mean.DefaultCellStyle.Format = "F3";
        }
        _calculationSummary = $"DEM 已采样 {result.Height.Points.Count(point => point.TerrainElevationM.HasValue):N0} 点，" +
            $"{result.Height.Summary.ValidCount:N0} 个有效飞高，{result.Lines.Count(line => line.MeanHeightM.HasValue):N0} 条线有平均飞高。";
        if (result.Height.Points.Any(point => point.Status == DemHeightStatus.DatumUnconfirmed))
            _calculationSummary += "\r\n实测海拔与当前 DEM 的垂直基准相容性待核。";
        else if (result.Height.Notice.Length > 0)
            _calculationSummary += "\r\n" + result.Height.Notice;
        _status.Text = _calculationSummary;
    }

    private void ChooseOutput()
    {
        if (_result is not { } result) return;
        using var folder = new FolderBrowserDialog { Description = "选择飞高成果保存位置" };
        var history = FileInteractions.For(this, "quality-flight-height", "output");
        history.Prepare(folder, business: _defaults.Output);
        if (folder.ShowDialog(this) != DialogResult.OK) return;
        ExportTo(result, folder.SelectedPath);
    }

    private void ExportTo(QualityFlightHeightResult result, string directory)
    {
        _output = BusyOperationDialog.Run(this, "导出飞高", "正在保存逐点明细、逐线统计和计算依据…",
            () => QualityFlightHeightImport.Export(result, directory));
        _open.Enabled = true;
        FileInteractions.For(this, "quality-flight-height", "output").OutputSucceeded(_output, directory: true);
        _status.Text = _calculationSummary + "\r\n已保存逐线统计、逐点明细和计算依据。";
    }

    private Control FileRow(string label, TextBox field, string filter, Action<string> load)
    {
        var row = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Fill };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        row.Controls.Add(field, 1, 0);
        row.Controls.Add(UiComponents.Button("选择…", (_, _) => Safe(() =>
        {
            using var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
            FileInteractions.For(this, field == _csv ? "quality-flight-height-csv" : "quality-flight-height-dem")
                .Prepare(dialog, current: field.Text);
            if (dialog.ShowDialog(this) == DialogResult.OK) load(dialog.FileName);
        })), 2, 0);
        return row;
    }

    private void Safe(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowError(ex.Message); }
    }
    private void ShowError(string issue) => _status.Text = issue;
    private static TextBox PathBox(string label) => new() { Dock = DockStyle.Fill, ReadOnly = true, AccessibleName = label };
    private static ComboBox Choice(string label) => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 142, AccessibleName = label };
    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        panel.Controls.AddRange(controls);
        return panel;
    }
}
