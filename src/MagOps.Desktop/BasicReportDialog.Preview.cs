using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private async Task Assemble()
    {
        bool restore = false;
        bool paginate = BasicWordPagination.Available, includePdf = false;
        while (true)
        {
            var data = Read();
            var plan = await Background("正在核对工区资料、图表和 Word 工作稿…",
                () => _store.Preview(data, BasicReportCharts.Render, restore));
            Status($"{plan.Issues.Count} 项待核，{plan.Changes.Count} 处变动。预览尚未写入工作稿。");
            using var dialog = new BasicReportPreviewDialog(plan, restore, paginate) { IncludePdf = includePdf };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                if (dialog.NavigateTo is { } loc) NavigateToIssue(loc);
                return;
            }
            paginate = dialog.Paginate;
            includePdf = dialog.IncludePdf;
            if (dialog.Restore != restore)
            {
                restore = dialog.Restore;
                continue;
            }
            if (dialog.ImportKeys.Count > 0)
            {
                foreach (var key in dialog.ImportKeys) data[key] = plan.WordEdits[key];
                Adopt(data, "已读回选中的 Word 正文与备注。");
                continue;
            }
            bool candidate = dialog.Candidate;
            if (candidate && plan.Notices.Count > 0 && !Confirm(string.Join("\n", plan.Notices) + "\n\n已核实上述差异，仍采用当前数值生成签审候选稿吗？")) return;
            string prompt = string.Join("\n", plan.Changes.Where(c => c.Conflict).Select(c => c.Position + "　" + c.Action));
            if (plan.HasConflicts && !Confirm($"将用字典内容覆盖以下 Word 改动，原工作稿留存在新批次内。\n{prompt}\n\n确认覆盖并保存审阅稿吗？")) return;
            var files = plan.Attachments.Where(a => a.Kind == ReportAttachment.FileKind).ToArray();
            if (files.Length > 0 && !Confirm("即将把以下选用文件原样复制到本批附件目录。请核对内容、个人信息、内嵌链接与交付范围。\n\n" +
                string.Join("\n", files.Select(f => f.Name)) + "\n\n这些文件均属于本报告的随附资料吗？")) return;
            string progress = includePdf ? "正在装配、核对 Word 分页并导出同批 PDF…" :
                paginate ? "正在装配并使用本机 Word 更新目录和页码…" : "正在生成 Word 与采用记录…";
            var result = await Background(progress,
                () => _store.Apply(plan, candidate, plan.HasConflicts, paginate && !includePdf ? BasicWordPagination.Update : null,
                    acceptNotices: candidate && plan.Notices.Count > 0,
                    paginatePdf: includePdf ? BasicWordPagination.UpdateAndExportPdf : null));
            LastSaved = result;
            var adopted = plan.AdoptedData();
            Write(adopted);
            _saved = Read().ToJson();
            string status = candidate ? "已生成独立签审候选稿，仍需人工复核签审。" : $"已保存审阅稿，{plan.Issues.Count} 项待核。";
            if (result.ReviewPdf != null) status += candidate ? "已同时保存审阅稿和候选稿的 PDF。" : "已同时保存 PDF。";
            if (!paginate) status += "请在 Word 中更新整个目录，检查分页。";
            Status(status + "　" + result.Batch);
            if (Confirm(status + "\n\n" + result.Batch + "\n\n打开本次装配目录吗？")) await OpenPath(result.Batch);
            break;
        }
    }

    private void NavigateToIssue(BasicIssue issue)
    {
        var field = BasicFields.All.FirstOrDefault(f => issue.Message.EndsWith(f.Label, StringComparison.Ordinal) ||
            f.Label == issue.Location || f.Target == issue.Location && issue.Message.Contains(f.Label, StringComparison.Ordinal));
        if (field != null)
        {
            _navigation.SelectedItem = field.Group;
            _text[field.Key].Focus();
            return;
        }
        string location = issue.Location + issue.Message;
        _navigation.SelectedItem = location switch
        {
            _ when location.Contains(Attachments) || location.Contains("附件") => Attachments,
            _ when location.Contains(Crossings) => Crossings,
            _ when location.Contains("统计批次") => Metrics,
            _ when location.Contains("静态试验") => Trials,
            _ when location.Contains("成图批次") => Maps,
            _ when location.Contains("图") || location.Contains("批次或来源") => Figures,
            _ when location.Contains("工作范围") || location.Contains("坐标") => Range,
            _ when location.Contains("人员") || location.Contains("共用资料") => Personnel,
            _ when location.Contains("仪器设备") => Devices,
            _ when location.Contains("来源") => Evidence,
            _ when location.Contains("检查线设计") => Designs,
            _ when location.Contains("逐线质量") => Lines,
            _ when location.Contains("表 1-1") => BasicFields.Amounts,
            _ when location.Contains("表 2-2") => Repeats,
            _ when location.Contains("总精度") => BasicFields.Quality,
            _ => _navigation.SelectedItem
        };
    }
}

internal sealed class BasicReportPreviewDialog : Form
{
    private readonly CheckBox _paginate = new() { AutoSize = true, Text = "用本机 Word 更新目录和页码", Margin = new Padding(6, 10, 12, 2) };
    private readonly CheckBox _pdf = new() { AutoSize = true, Text = "同时输出 PDF", Margin = new Padding(4, 10, 12, 2) };
    private readonly Button _candidate;
    private readonly List<string> _import = [];
    public IReadOnlyList<string> ImportKeys => _import;
    public bool Candidate { get; private set; }
    public bool Restore { get; private set; }
    public bool Paginate => _paginate.Checked;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool IncludePdf
    {
        get => Paginate && _pdf.Checked;
        set => _pdf.Checked = value && Paginate;
    }
    public BasicIssue? NavigateTo { get; private set; }

    public BasicReportPreviewDialog(BasicPreview plan, bool restore, bool paginate)
    {
        Restore = restore;
        Text = "装配前核对　·　基础成果报告";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.BodyFont;
        MinimumSize = new Size(720, 430);
        Size = new Size(1080, 710);
        StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill, Padding = UiTheme.PagePadding };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        string title = (plan.IsNew ? "新建五章工作稿" : "更新同一份工作稿") + $"　·　{plan.Issues.Count} 项待核";
        string hint = plan.HasConflicts ? "Word 和字典同时改了相同位置。请查看差异，可先读回人工正文，或返回继续编辑。" :
            plan.CanSubmit ? "检查通过。请核实输出页码、图件、业务口径与签字信息后再提交签审。" :
            "可先保存审阅稿。双击问题返回编辑，全部核对后可生成独立签审候选稿。";
        layout.Controls.Add(UiComponents.PageHeader(title, hint), 0, 0);
        var tabs = new SectionTabs { Dock = DockStyle.Fill, Margin = new Padding(0, 9, 0, 9) };
        layout.Controls.Add(tabs, 0, 1);
        var issues = Grid(("位置", 28), ("核对内容", 72));
        foreach (var issue in plan.Issues) issues.Rows.Add(issue.Location, issue.Message);
        foreach (var note in plan.Notices) issues.Rows.Add("口径对照", note);
        issues.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            NavigateTo = e.RowIndex < plan.Issues.Count ? plan.Issues[e.RowIndex] : new BasicIssue("表 2-2", "重复线口径对照");
            DialogResult = DialogResult.Cancel;
        };
        var issuePage = new TabPage($"待核项  {plan.Issues.Count}" + (plan.Notices.Count > 0 ? $"  ·  对照提示 {plan.Notices.Count}" : ""));
        issuePage.Controls.Add(issues);
        tabs.TabPages.Add(issuePage);
        var changes = Grid(("报告位置", 18), ("本次处理", 16), ("Word 现值", 33), ("字典拟写入值", 33));
        foreach (var change in plan.Changes.OrderByDescending(c => c.Conflict))
        {
            int row = changes.Rows.Add(change.Position, change.Action, change.Before, change.After);
            if (change.Conflict) changes.Rows[row].DefaultCellStyle.BackColor = UiTheme.WarningSoft;
        }
        var changePage = new TabPage($"装配差异  {plan.Changes.Count}");
        changePage.Controls.Add(CompareText(changes, "changes"));
        if (restore || plan.Changes.Any(c => c.Action == "保留 Word 编辑"))
        {
            var reset = UiComponents.Button(restore ? "取消还原，重新预览" : "预览用字典还原自动取数区", (_, _) =>
            {
                Restore = !restore;
                DialogResult = DialogResult.OK;
            }, UiButtonRole.Subtle);
            reset.Dock = DockStyle.Bottom;
            changePage.Controls.Add(reset);
        }
        tabs.TabPages.Add(changePage);
        if (plan.WordEdits.Count > 0)
        {
            var wordPage = new TabPage($"Word 人工内容  {plan.WordEdits.Count}");
            var word = Grid(("字典字段", 23), ("Word 人工内容", 38), ("字典现值", 39));
            word.ReadOnly = false;
            foreach (DataGridViewColumn c in word.Columns) c.ReadOnly = true;
            word.Columns.Insert(0, new DataGridViewCheckBoxColumn
            {
                HeaderText = "读回",
                Width = 66,
                MinimumWidth = 66,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None
            });
            var data = plan.AdoptedData();
            foreach (var (key, value) in plan.WordEdits)
                word.Rows[word.Rows.Add(data[key].Length == 0, BasicFields.Get(key).Label, value, data[key])].Tag = key;
            wordPage.Controls.Add(CompareText(word, "word"));
            var read = UiComponents.Button("将勾选内容读回采用字典并重新预览", (_, _) =>
            {
                word.EndEdit();
                foreach (DataGridViewRow row in word.Rows)
                    if (row.Cells[0].Value is true && row.Tag is string key) _import.Add(key);
                if (_import.Count > 0) DialogResult = DialogResult.OK;
                else MessageBox.Show(this, "请先勾选需要读回的正文或备注。", Text);
            });
            read.Dock = DockStyle.Bottom;
            wordPage.Controls.Add(read);
            tabs.TabPages.Add(wordPage);
        }
        var figures = Grid(("图号", 10), ("用途", 14), ("图题", 46), ("采用批次", 30));
        foreach (var f in plan.Figures) figures.Rows.Add(f.Number, f.Role, f.Caption, f.Batch);
        var figurePage = new TabPage($"图件编号  {plan.Figures.Count}");
        figurePage.Controls.Add(figures);
        tabs.TabPages.Add(figurePage);
        if (plan.Attachments.Count > 0)
        {
            var page = new TabPage($"随附资料  {plan.Attachments.Count}");
            var items = Grid(("附件文件名", 37), ("选用方式", 27), ("资料行数", 18), ("字节", 18));
            items.Name = "basic.attachments.preview";
            var details = new TextBox
            {
                Name = "basic.attachments.info", AccessibleName = "附件文件名和完整指纹", ReadOnly = true, Multiline = true,
                Dock = DockStyle.Bottom, ScrollBars = ScrollBars.Vertical, Height = Font.Height * 3 + 12, Font = UiTheme.CaptionFont
            };
            foreach (var a in plan.Attachments)
                items.Rows[items.Rows.Add(a.Name, a.Kind, a.Rows?.ToString() ?? "—", a.Length.ToString("N0"))].Tag = a;
            void SelectAttachment()
            {
                if ((items.CurrentRow ?? items.Rows[0]).Tag is BasicAttachmentInfo a)
                    details.Text = "附件/" + a.Name + "\r\nSHA-256　" + a.Sha256;
            }
            items.CurrentCellChanged += (_, _) => SelectAttachment();
            items.VisibleChanged += (_, _) => { if (items.Visible) SelectAttachment(); };
            page.Controls.Add(items);
            page.Controls.Add(details);
            tabs.TabPages.Add(page);
        }
        var sourcePage = new TabPage($"来源文件  {plan.Sources.Count}" +
            (plan.Packages.Count == 0 ? "" : $"  /  外部包  {plan.Packages.Count}"));
        var sources = Grid(("用途", 24), ("来源路径", 47), ("SHA-256 / 复核记录", 29));
        foreach (var p in plan.Packages)
        {
            int index = sources.Rows.Add("外部成果包", p.ManifestPath + Environment.NewLine + p.Summary, p.ReviewId);
            if (p.Problem.Length > 0) sources.Rows[index].DefaultCellStyle.BackColor = UiTheme.WarningSoft;
        }
        foreach (var s in plan.Sources) sources.Rows.Add(s.Role, s.Path, s.Sha256);
        sourcePage.Controls.Add(sources);
        tabs.TabPages.Add(sourcePage);
        if (plan.HasConflicts || plan.Issues.Count == 0) tabs.SelectedTab = changePage;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        _paginate.Enabled = BasicWordPagination.Available;
        _paginate.Checked = _paginate.Enabled && paginate;
        if (!_paginate.Enabled) _paginate.Text = "未检测到 Word，可保存审阅稿并手动更新目录";
        else _paginate.Text = "用 Word 更新目录和页码";
        _candidate = UiComponents.Button("生成签审候选稿", (_, _) => { Candidate = true; DialogResult = DialogResult.OK; });
        _candidate.Enabled = plan.CanSubmit && Paginate;
        _pdf.Enabled = Paginate;
        _pdf.Visible = _paginate.Enabled;
        _paginate.CheckedChanged += (_, _) =>
        {
            _candidate.Enabled = plan.CanSubmit && Paginate;
            _pdf.Enabled = Paginate;
            if (!Paginate) _pdf.Checked = false;
        };
        var cancel = UiComponents.Button("返回编辑", (_, _) => DialogResult = DialogResult.Cancel, UiButtonRole.Subtle);
        CancelButton = cancel;
        actions.Controls.AddRange([UiComponents.Button(plan.HasConflicts ? "核对覆盖范围…" : "保存审阅稿",
            (_, _) => DialogResult = DialogResult.OK, UiButtonRole.Primary), _candidate, _paginate, _pdf, cancel]);
        layout.Controls.Add(actions, 0, 2);
        Controls.Add(layout);
        UiTheme.Apply(this);
    }

    // A single paragraph can be taller than the viewport. Keep the change list
    // scrollable and show the full current and proposed values side by side.
    private static Control CompareText(DataGridView grid, string name)
    {
        if (grid.Rows.Count == 0) return grid;
        grid.Name = "basic.compare." + name;
        grid.MultiSelect = false;
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex >= 2 && e.Value is string value)
            {
                e.Value = value.ReplaceLineEndings("　");
                e.FormattingApplied = true;
            }
        };
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            Margin = Padding.Empty
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        panel.Controls.Add(grid, 0, 0);
        panel.SetColumnSpan(grid, 2);
        var left = Detail(0);
        var right = Detail(1);
        void RefreshRow()
        {
            var row = grid.CurrentRow ?? grid.Rows[0];
            SetText(left, row.Cells[2]);
            SetText(right, row.Cells[3]);
        }
        grid.CurrentCellChanged += (_, _) => RefreshRow();
        grid.VisibleChanged += (_, _) => { if (grid.Visible) RefreshRow(); };
        RefreshRow();
        return panel;

        TextBox Detail(int column)
        {
            var label = grid.Columns[column + 2].HeaderText;
            panel.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 6, 3, 3) }, column, 1);
            var box = new TextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                Name = grid.Name + "." + column,
                AccessibleName = label,
                BackColor = UiTheme.Surface,
                BorderStyle = BorderStyle.FixedSingle
            };
            panel.Controls.Add(box, column, 2);
            return box;
        }
        static void SetText(TextBox box, DataGridViewCell cell)
        {
            string text = Convert.ToString(cell.Value) ?? "";
            box.Text = text.Length == 0 ? "（空）" : text.ReplaceLineEndings();
            box.Select(0, 0);
        }
    }

    private static DataGridView Grid(params (string Header, int Weight)[] columns)
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            RowHeadersVisible = false,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect
        };
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        foreach (var (header, weight) in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                FillWeight = weight,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                MinimumWidth = 80
            });
        return grid;
    }
}
