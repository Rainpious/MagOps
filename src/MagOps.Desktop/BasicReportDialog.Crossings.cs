using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private const string Crossings = "联络线交点";
    private ReportCrossingSelection? _crossings;
    private readonly Label _crossStatus = new()
    {
        AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(3, 3, 3, 5),
        UseMnemonic = false, ForeColor = UiTheme.TextPrimary, AccessibleName = "整批交点统计"
    };
    private Button _reviewCross = null!;

    private void AddCrossings()
    {
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.Controls.Add(_crossStatus, 0, 0);
        var filter = Actions();
        var lines = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 185, AccessibleName = "筛选联络线" };
        var removed = new CheckBox { Text = "仅看剔除点", AutoSize = true, Margin = new Padding(9, 7, 5, 2) };
        var count = new Label { AutoSize = true, Margin = new Padding(5, 8, 3, 2), ForeColor = UiTheme.TextSecondary };
        filter.Controls.AddRange([lines, removed, count]);
        body.Controls.Add(filter, 0, 1);
        var grid = new DataGridView
        {
            Name = "basic.crossings", Dock = DockStyle.Fill, AccessibleName = "联络线交点复核",
            AllowUserToDeleteRows = false, AllowUserToAddRows = false, RowHeadersVisible = false, ReadOnly = true,
            VirtualMode = true, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
        };
        foreach (string name in new[] { "联络线", "主测线", "交点", "采用", "差值 nT", "主测 nT", "联络 nT", "东坐标 m", "北坐标 m", "剔除原因", "CSV 行" })
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, SortMode = DataGridViewColumnSortMode.NotSortable });
        void SizeColumns()
        {
            int[] logical = [69, 69, 59, 54, 98, 113, 113, 130, 130, 180, 72];
            for (int i = 0; i < logical.Length; i++)
            {
                var column = grid.Columns[i];
                column.Width = Math.Max(grid.LogicalToDeviceUnits(logical[i]),
                    TextRenderer.MeasureText(column.HeaderText, grid.ColumnHeadersDefaultCellStyle.Font ?? grid.Font).Width +
                    grid.LogicalToDeviceUnits(18));
                if (i is >= 4 and <= 8)
                {
                    column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                    column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
                }
            }
            grid.Columns[1].Frozen = true;
        }
        grid.HandleCreated += (_, _) => SizeColumns();
        grid.DpiChangedAfterParent += (_, _) => SizeColumns();
        var detail = new TextBox
        {
            Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, Height = Font.Height * 2 + 12,
            Name = "basic.crossing.detail", AccessibleName = "交点原值和剔除原因", ScrollBars = ScrollBars.Vertical
        };
        body.Controls.Add(detail, 0, 3);
        IReadOnlyList<ReportCrossingPoint> rows = [];
        grid.CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex >= rows.Count) return;
            var p = rows[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => p.Tie, 1 => p.Main, 2 => p.Id, 3 => p.Included ? "是" : "否",
                4 => p.DifferenceNt, 5 => p.MainNt, 6 => p.TieNt, 7 => p.X, 8 => p.Y, 9 => p.Reason,
                _ => p.CsvRow
            };
        };
        grid.CellFormatting += (_, e) =>
        {
            if ((uint)e.RowIndex < rows.Count && !rows[e.RowIndex].Included && e.CellStyle != null)
                e.CellStyle.BackColor = UiTheme.WarningSoft;
            if (e.Value is double v && e.CellStyle != null)
                e.CellStyle.Format = v != 0 && Math.Abs(v) < 0.000001 ? "G4" : "0.######";
        };
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && grid[e.ColumnIndex, e.RowIndex].Value is { } value)
                e.ToolTipText = value.ToString();
        };
        void ShowPoint()
        {
            int index = grid.CurrentCell?.RowIndex ?? -1;
            if ((uint)index >= rows.Count) { detail.Clear(); return; }
            var p = rows[index];
            string axes = _crossings is { Archive: true } ? $"X {p.X:R}　Y {p.Y:R}" : $"东 {p.X:R}　北 {p.Y:R}";
            string review = p.Included ? "采用" : "剔除　" + p.Reason;
            detail.Text = $"CSV 第 {p.CsvRow} 行　{p.Main} × {p.Tie}　{p.Id}　{review}\r\n{axes} m　主测 {p.MainNt:R} nT　联络 {p.TieNt:R} nT";
        }
        grid.CurrentCellChanged += (_, _) => ShowPoint();
        void Filter()
        {
            grid.RowCount = 0;
            rows = _crossings?.Points.Where(p => (lines.SelectedIndex <= 0 || p.Tie == lines.SelectedItem?.ToString()) &&
                (!removed.Checked || !p.Included)).ToArray() ?? [];
            grid.RowCount = rows.Count;
            if (rows.Count > 0) grid.CurrentCell = grid[0, 0];
            ShowPoint();
            count.Text = $"显示 {rows.Count} 行，仅筛选查看";
        }
        lines.SelectedIndexChanged += (_, _) => Filter();
        removed.CheckedChanged += (_, _) => Filter();
        body.Controls.Add(grid, 0, 2);
        var buttons = Actions();
        var source = UiComponents.Button("字段与依据…", (_, _) => Run(CrossingSource));
        var detach = UiComponents.Button("撤下引用", (_, _) => Run(DetachCrossings), UiButtonRole.Subtle);
        _reviewCross = UiComponents.Button("核定统计", (_, _) => Run(ReviewCrossings));
        buttons.Controls.AddRange([UiComponents.Button("引用交点…", (_, _) => Run(ImportCrossings)), source, _reviewCross, detach]);
        Page(Crossings, "差值按联络线减主测线计算。此表只读，统计范围由明细中的采用标记决定。工作量与重复线资料独立填写。", body, buttons);
        _writers.Add(data =>
        {
            _crossings = data.CrossingSelection;
            bool archive = _crossings is { Archive: true };
            grid.Columns[7].HeaderText = archive ? "X（m）" : "东坐标 m";
            grid.Columns[8].HeaderText = archive ? "Y（m）" : "北坐标 m";
            lines.Enabled = detach.Enabled = source.Enabled = _crossings != null;
            removed.Enabled = _reviewCross.Enabled = _crossings != null && !archive;
            removed.Checked = false;
            lines.Items.Clear();
            lines.Items.Add("全部联络线");
            if (_crossings != null) lines.Items.AddRange(_crossings.Points.Select(p => p.Tie).Distinct().ToArray());
            lines.SelectedIndex = 0;
            UpdateCrossingSummary(data);
        });
    }

    private void UpdateCrossingSummary(BasicReportData? current = null)
    {
        try
        {
            var data = current ?? Read();
            _crossStatus.Text = _crossings?.Summary(data).ReplaceLineEndings() ?? "尚未引用。可选择已整理的交点 CSV 或原检查线精度结果。";
            _reviewCross.Text = _crossings?.Confirmed(data) == true ? "撤回核定" : "核定统计";
        }
        catch (InvalidDataException ex) { _crossStatus.Text = ex.Message; }
    }

    private async Task ImportCrossings()
    {
        var d = Read();
        using var dialog = new OpenFileDialog
        {
            Title = "选择项目交点明细 CSV 或检查线精度结果.json",
            Filter = "交点明细或原验算汇总|*.csv;检查线精度结果.json|交点明细|*.csv|原验算|检查线精度结果.json"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string file = dialog.FileName;
        var batch = await Background("正在核对两线身份、差值和采用范围…", () => _store.ReadCrossings(file));
        batch.ApplyTo(d);
        if (!Confirm($"{Path.GetFileName(file)}\n{batch.Selection.Summary(d)}\n\n本次仅替换交点引用及其核定记录。保留工作量、重复线与人工评价。继续引用吗？")) return;
        Adopt(d, "已引用联络线交点，请核对逐点明细、适用范围和采用依据。", Crossings);
    }

    private Task CrossingSource()
    {
        if (_crossings is { } c)
        {
            var d = Read();
            string text = c.Summary(d) + "\n\n明细 SHA256　" + c.Sha256 +
                (c.Archive ? "\n原验算来源指纹　" + c.SourceFingerprint : "\n核定依据　" + c.Basis) +
                "\n适用范围　" + d["Cross"] + "\n\n" + c.Mapping;
            using var details = new Form { Text = "联络线交点 · 采用记录", StartPosition = FormStartPosition.CenterParent, Size = new(715, 535) };
            details.Controls.Add(new TextBox { Multiline = true, Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Text = text.ReplaceLineEndings(), SelectionStart = 0, SelectionLength = 0 });
            UiTheme.Apply(details);
            details.ShowDialog(this);
        }
        return Task.CompletedTask;
    }

    private async Task ReviewCrossings()
    {
        var d = Read();
        if (d.CrossingSelection is not { Archive: false } c) return;
        if (c.Confirmed(d))
        {
            if (!Confirm("撤回本批统计核定并保留交点明细吗？")) return;
            c.Withdraw(d);
            Adopt(d, "已撤回交点统计核定。", Crossings);
            return;
        }
        if (d["Cross"].Length == 0)
        {
            _navigation.SelectedItem = BasicFields.Quality;
            _text["Cross"].Focus();
            Status("请先说明交叉点资料与适用范围，再回到联络线交点核定。");
            return;
        }
        if (!Confirm(c.Summary(d) + "\n\n" + d["Cross"] + "\n\n已核对两线身份、坐标系、通道、处理版本及逐点剔除理由，采用本批统计吗？质量结论仍需另行编写。")) return;
        string? basis = Ask("本批交点统计采用依据", c.Basis);
        if (basis == null) return;
        await Background("正在复算交点差值并核对资料来源…", () => { _store.ReviewCrossings(d, basis); return true; });
        Adopt(d, "已核定交点统计。", Crossings);
    }

    private Task DetachCrossings()
    {
        var d = Read();
        if (d.CrossingSelection is { } c && Confirm("撤下本批交点及自动统计表吗？保留原始文件与人工正文，请核对正文中的交点引用。"))
        {
            c.Withdraw(d, true);
            Adopt(d, "已撤下交点引用，请核对人工正文。", Crossings);
        }
        return Task.CompletedTask;
    }
}
