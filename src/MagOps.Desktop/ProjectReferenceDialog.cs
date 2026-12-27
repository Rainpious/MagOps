using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private void CheckProjectReferences()
    {
        if (!IsProjectInitialized()) throw new InvalidOperationException("请先打开需要检查的项目。");
        string root = Root;
        var result = BusyOperationDialog.RunCancellable(this, "检查目录引用", "只读检查当前目录和历史路径…",
            (_, token) => ProjectChangePreview.InspectReferences(root, token));
        using var dialog = new ProjectReferenceDialog(result);
        dialog.ShowDialog(this);
    }
}

internal sealed class ProjectReferenceDialog : Form
{
    private readonly TabControl _pages = new() { Dock = DockStyle.Fill };
    private readonly TextBox _filter = new() { AccessibleName = "筛选路径", PlaceholderText = "文件名或路径片段", Width = 240 };
    private readonly List<(TabPage Tab, TextBox Body, string[] Rows, string Empty)> _groups = [];

    public ProjectReferenceDialog(ProjectReferenceReview review)
    {
        Text = "项目目录引用检查";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.BodyFont;
        MinimumSize = new Size(690, 520);
        Size = new Size(1030, 720);
        StartPosition = FormStartPosition.CenterParent;
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = UiTheme.PagePadding };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        string summary = $"共 {review.TotalFiles} 个文件，检查了 {review.TextFiles} 份文本。只读，不跟随文内路径。";
        var heading = UiComponents.PageHeader("目录引用检查", summary);
        body.Controls.Add(heading, 0, 0);
        body.Controls.Add(new TextBox
        {
            Text = review.Root,
            ReadOnly = true,
            TabStop = false,
            Dock = DockStyle.Fill,
            AccessibleName = "当前目录"
        }, 0, 1);
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        bar.Controls.Add(new Label { Text = "筛选路径", AutoSize = true, Margin = new Padding(3, 7, 3, 2) });
        bar.Controls.AddRange([_filter, UiComponents.Button("清除筛选", (_, _) => _filter.Clear(), UiButtonRole.Subtle)]);
        body.Controls.Add(bar, 0, 2);
        body.Controls.Add(_pages, 0, 3);

        static bool Earlier(ProjectTextReference item) => item.RegisteredRoot || item.PreviousRoot;
        static string Description(ProjectTextReference item)
        {
            List<string> reasons = [];
            if (item.CurrentRoot) reasons.Add("当前项目根");
            if (item.RegisteredRoot) reasons.Add("登记根与当前不同");
            if (item.PreviousRoot) reasons.Add("曾用项目根");
            if (item.ReportRoot) reasons.Add("报告批次原根");
            return item.File + Environment.NewLine + "    " + string.Join("、", reasons);
        }
        var items = review.References;
        AddGroup("旧目录线索", "请核实旧目录中的来源是否仍在使用。",
            "未发现涉及已知旧目录的其他文本。", items.Where(x => !x.HistoricalRecord && Earlier(x)).Select(Description));
        AddGroup("未核对", "核对工区目录和未读取资料。私有格式需另验。",
            "本次未发现需单列的工区缺失或文件读取问题。", review.Unverified);
        AddGroup("历史留档", "快照记录原路径。可在“历次装配”核对来源。",
            "未识别到相关历史路径。", items.Where(x => x.HistoricalRecord).Select(Description));
        AddGroup("当前目录", "列出当前根的绝对路径，不含项目内相对路径。",
            "未发现仅涉及当前项目根的其他文本。", items.Where(x => !x.HistoricalRecord && !Earlier(x)).Select(Description));

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var note = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ForeColor = UiTheme.TextSecondary,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var close = UiComponents.Button("关闭", (_, _) => Close());
        bottom.Controls.Add(note, 0, 0);
        bottom.Controls.Add(close, 1, 0);
        body.Controls.Add(bottom, 0, 4);
        Controls.Add(body);
        CancelButton = close;
        void Arrange()
        {
            bool compact = ClientSize.Height * 96 < 385 * DeviceDpi;
            heading.Visible = !compact;
            note.Text = compact ? summary + " 扫描上限为每份 16 MB。" :
                "只查 16 MB 以内的 JSON、JSONL、KML、XML、TXT、CSV、MD。文档内嵌链接另查。";
        }
        ClientSizeChanged += (_, _) => Arrange();
        Shown += (_, _) => { Arrange(); _filter.Focus(); };
        _filter.TextChanged += (_, _) => ApplyFilter();
        ApplyFilter();
        _pages.SelectedIndex = Math.Max(0, _groups.FindIndex(group => group.Rows.Length > 0));
    }

    private void AddGroup(string name, string note, string empty, IEnumerable<string> entries)
    {
        var tab = new TabPage(name) { AccessibleName = name, Padding = new Padding(7) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Dock = DockStyle.Fill, AutoSize = true, Text = note, Padding = new Padding(2, 3, 0, 7) }, 0, 0);
        var text = new TextBox
        {
            AccessibleName = name,
            ReadOnly = true,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            WordWrap = true,
            BorderStyle = BorderStyle.FixedSingle,
            MaxLength = 0
        };
        layout.Controls.Add(text, 0, 1);
        tab.Controls.Add(layout);
        _pages.TabPages.Add(tab);
        _groups.Add((tab, text, entries.ToArray(), empty));
    }

    private void ApplyFilter()
    {
        string query = _filter.Text.Trim();
        foreach (var (tab, body, rows, empty) in _groups)
        {
            var shown = query.Length == 0 ? rows : rows.Where(x => x.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            tab.Text = tab.AccessibleName + " " + shown.Length;
            body.Text = shown.Length == 0 ? (rows.Length == 0 ? empty : "没有匹配项。") :
                string.Join(Environment.NewLine + Environment.NewLine, shown);
            body.Select(0, 0);
        }
    }
}
