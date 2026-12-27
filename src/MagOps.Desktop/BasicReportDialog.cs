using System.Diagnostics;
using MagOps.Reporting;

namespace MagOps.Desktop;

// A separate workarea dictionary keeps the existing summary and both Word workfiles intact.
internal sealed partial class BasicReportDialog : Form
{
    private const string Trials = "静态试验", Metrics = "统计批次", Maps = "成图批次", Designs = "检查线设计", Range = "范围拐点", Personnel = "项目人员", Devices = "仪器设备",
        Lines = "逐线统计", Repeats = "重复线", Figures = "图件", Evidence = "采用来源";
    private readonly string _root, _area, _id;
    private readonly ReportInputs _input;
    private readonly BasicReportStore _store;
    private readonly TableLayoutPanel _layout = new() { Dock = DockStyle.Fill, Padding = UiTheme.PagePadding, RowCount = 4, ColumnCount = 1 };
    private readonly ListBox _navigation = new() { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "报告资料分组" };
    private readonly Panel _body = new() { Dock = DockStyle.Fill, Margin = new Padding(6, 0, 0, 0) };
    private readonly Dictionary<string, Control> _pages = [];
    private readonly Dictionary<string, TextBox> _text = [];
    private readonly Dictionary<string, DataGridView> _tables = [];
    private readonly List<Action<BasicReportData>> _writers = [], _readers = [];
    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = UiTheme.TextSecondary,
        Font = UiTheme.CaptionFont,
        Margin = new Padding(2, 5, 2, 3)
    };
    private readonly ToolTip _tips = new();
    private readonly Button _openWord;
    private readonly Button _undo;
    private List<ReportSharedItem> _shared = [];
    private bool _sharedReviewed;
    private ReportRepeatSelection? _repeat;
    private BasicReportData? _beforeAdoption;
    private string _saved = "";
    private bool _busy;
    public BasicSavedReport? LastSaved { get; private set; }

    public BasicReportDialog(string root, string area, string id, ReportInputs input)
    {
        _root = root;
        _area = area;
        _id = id;
        _input = input;
        _store = new(root, area, id);
        var initial = _store.Load(input);
        Text = "基础成果报告　·　" + area;
        Font = UiTheme.BodyFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(748, 476);
        Size = new Size(1150, 780);
        KeyPreview = true;
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.Controls.Add(UiComponents.PageHeader("基础成果报告", "五章　·　缺项可先出审阅稿　·　修改 Word 后请保存并关闭，再检查本次更新"), 0, 0);
        var split = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0, 7, 0, 2) };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        split.Controls.Add(_navigation, 0, 0);
        split.Controls.Add(_body, 1, 0);
        _layout.Controls.Add(split, 0, 1);
        _status.Height = 28;
        _status.TextChanged += (_, _) => _tips.SetToolTip(_status, _status.Text);
        _layout.Controls.Add(_status, 0, 2);
        var actions = Actions();
        var import = UiComponents.ActionMenu("引用资料 ▾",
            ("用报告编写页资料补空", () => Run(FillFromPage)),
            ("选择项目共用资料…", () => Run(Shared)),
            ("引用已选设计边界 KML…", () => Run(Boundary)),
            ("引用切割线设计版本…", () => Run(ImportDesign)),
            ("统计正式测线与静态试验…", () => Run(() => Survey(false))),
            ("引用工区静态试验…", () => Run(ImportTrialBatch)),
            ("仅引用独立静态试验…", () => Run(() => Survey(true))),
            ("引用独立质量验算结果…", () => Run(ImportQuality)),
            ("导入逐线统计 CSV…", () => Run(ImportLines)),
            ("导入重复线点对 CSV…", () => Run(ImportPairs)),
            ("引用联络线交点…", () => Run(ImportCrossings)),
            ("引用 Oasis 成图批次…", () => Run(ImportMaps)),
            ("添加图件…", () => Run(AddPlates)),
            ("登记来源文件…", () => Run(AddEvidence)),
            ("从采用快照恢复…", () => Run(ImportSnapshot)));
        _undo = UiComponents.Button("撤销引用", (_, _) => Run(UndoAdoption), UiButtonRole.Subtle);
        _undo.Enabled = false;
        _tips.SetToolTip(_undo, "恢复到上次引用资料前的字典，不修改已存文件。");
        _openWord = UiComponents.Button("打开工作稿", (_, _) => Run(() => OpenPath(_store.Workfile)));
        var directory = UiComponents.Button("打开目录", (_, _) => Run(() => OpenPath(_store.DirectoryPath)), UiButtonRole.Subtle);
        actions.Controls.AddRange([UiComponents.Button("检查与装配…", (_, _) => Run(Assemble), UiButtonRole.Primary),
            UiComponents.Button("保存字典", (_, _) => Run(Save)), import, _undo, _openWord,
            UiComponents.Button("历次装配…", (_, _) => Run(History)), directory,
            UiComponents.Button("关闭", (_, _) => Close(), UiButtonRole.Subtle)]);
        _layout.Controls.Add(actions, 0, 3);
        AddFields(BasicFields.Front, "报告名称写到项目或矿区即可。封面另列“无人机航空磁测报告”。星号标出签审前所需内容。");
        AddFields(BasicFields.Amounts, "数值不带单位。设计面积、完成面积与批次覆盖分开采用。条数填 0 表示已确认没有该类线。");
        AddTable<ReportCorner>(Range, "按外环与内环顺序填写 WGS 84 十进制度。多区块请分开命名，与图件的区块名保持一致。", d => d.Corners);
        AddTable<ReportPerson>(Personnel, "姓名和岗位用于人员表，签字人请在“项目与署名”中核对。", d => d.People);
        AddTable<ReportInstrument>(Devices, "每行一种设备。可双击说明列，分段编辑设备性能、序列号和作业条件。", d => d.Instruments);
        AddFields(BasicFields.Method, "按本项目执行依据与实测记录填写。测线条数和里程将自动写入部署段落。");
        AddTable<ReportQualityLine>(Lines, "按区块和线号合并，空值表示缺测。悬停可查看完整精度，图件与计算使用原值。", d => d.Lines);
        AddTable<ReportMetricRecord>(Metrics, "按区块和指标分别核定。逐线值、取值依据或输入文件变化后，请重新核对。", d => d.Metrics);
        AddTable<ReportTrialRecord>(Trials, "试验来自报告编写页中的独立静态试验。请核对 UTC 时段、运行条件及试验口径，质量评价与试验统计分开保留。", d => d.Trials);
        AddTable<ReportLineDesign>(Designs, "按版本列出联络线和已确认重复母线设计。区内段、外延和实测量分开保存，设计段不会填到实测距离。", d => d.DesignLines);
        AddTable<ReportCheckLine>(Repeats, "明细列为配对名称、起点距（m）、原测磁场（nT）、重复测量磁场（nT）、是否采用、剔除原因。逐线距离按 km 填写。", d => d.Repeats);
        AddCrossings();
        AddFields(BasicFields.Quality, "逐线统计与图表独立生成。请说明实际通道、统计范围、改正版本、适用限值和评价依据。");
        AddFields(BasicFields.Results, "工作量与质量评价会同步到第五章。正文中右键插入图号或字典值。装配时按当前图件和工作量更新。");
        AddTable<ReportMapRecord>(Maps, "每区块采用一批成图记录。按清单中的实际处理顺序与高度写入第三章，引用的图件请逐张核对。", d => d.MapRecords);
        AddTable<ReportPlate>(Figures, "请指定用途、区块或线号及批次。题名不填图号。同用途按表内顺序编号，手选统计图优先于自动绘制。", d => d.Plates);
        AddTable<ReportAttachment>(Attachments, "仅列出约定随报告提供的资料。附表按当前字典生成，选用文件按原样复制。先核对内容、顺序和名称。", d => d.Attachments);
        AddTable<BasicEvidence>(Evidence, "登记文件指纹便于发现来源变化。变化后请对照原资料重新引用，或核对后重新登记。", d => d.Evidence);
        foreach (var key in _pages.Keys) _navigation.Items.Add(key);
        _navigation.SelectedIndexChanged += (_, _) => ShowPage();
        _navigation.SelectedIndex = 0;
        Controls.Add(_layout);
        UiTheme.Apply(this);
        _navigation.ItemHeight = Math.Max(_navigation.ItemHeight, Font.Height + 13);
        Disposed += (_, _) => _tips.Dispose();
        FormClosing += ClosingReport;
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.S) { e.SuppressKeyPress = true; Run(Save); }
        };
        Write(initial);
        _saved = Read().ToJson();
        Status(File.Exists(_store.DataPath) ? "已读取当前工区采用字典。可在装配预览中核对差异、读回 Word 人工内容。" :
            "新建采用字典，已带入可用资料。可直接检查与装配，或先在“引用资料”中补充。");
    }

    private static FlowLayoutPanel Actions() => new()
    {
        Dock = DockStyle.Fill,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Margin = Padding.Empty,
        WrapContents = true
    };

    private void Page(string name, string help, Control content, FlowLayoutPanel? tools = null)
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Visible = false, RowCount = 3, ColumnCount = 1 };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var tip = UiComponents.HelpLabel(help);
        tip.AutoSize = true;
        tip.Dock = DockStyle.Fill;
        tip.Margin = new Padding(4, 2, 0, 8);
        page.Controls.Add(tip, 0, 0);
        page.Controls.Add(content, 0, 1);
        if (tools != null) page.Controls.Add(tools, 0, 2);
        _pages.Add(name, page);
        _body.Controls.Add(page);
    }

    private void ShowPage()
    {
        foreach (var (key, page) in _pages) page.Visible = Equals(key, _navigation.SelectedItem);
        if (Equals(_navigation.SelectedItem, Metrics)) RefreshMetrics();
        if (Equals(_navigation.SelectedItem, Crossings)) UpdateCrossingSummary();
    }

    private void AddFields(string group, string help)
    {
        var panel = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = UiTheme.Surface, Margin = Padding.Empty };
        var form = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8)
        };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
        foreach (var f in BasicFields.All.Where(f => f.Group == group))
        {
            int row = form.RowCount++;
            form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label = new Label
            {
                Text = (f.Required ? "* " : "") + f.Label,
                AutoSize = true,
                UseMnemonic = false,
                ForeColor = UiTheme.TextPrimary,
                Dock = DockStyle.Fill,
                Margin = new Padding(3, 9, 3, 5)
            };
            var editor = new TextBox
            {
                Multiline = f.Paragraph,
                AcceptsReturn = f.Paragraph,
                ScrollBars = f.Paragraph ? ScrollBars.Vertical : ScrollBars.None,
                AccessibleName = f.Label,
                Name = "basic." + f.Key,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                MaxLength = 0,
                Margin = new Padding(4, 5, 5, 5)
            };
            if (f.Paragraph) editor.Height = group == BasicFields.Results ? 165 : 96;
            _text.Add(f.Key, editor);
            _tips.SetToolTip(label, f.Target);
            if (f.Paragraph && f.Key is not ("WorkNote" or "AreaBasis" or "Coverage"))
            {
                BindReferences(editor);
                _tips.SetToolTip(editor, f.Target + "。右键插入自动引用。Ctrl+Shift+G 选图号，Ctrl+Shift+F 选字典值。");
            }
            else _tips.SetToolTip(editor, f.Target);
            form.Controls.Add(label, 0, row);
            form.Controls.Add(editor, 1, row);
        }
        panel.Controls.Add(form);
        Page(group, help, panel);
    }

    private BasicReportData Read()
    {
        var data = new BasicReportData { Shared = [.. _shared], SharedReviewed = _sharedReviewed, RepeatSelection = _repeat, CrossingSelection = _crossings };
        foreach (var (key, box) in _text) data[key] = box.Text.ReplaceLineEndings("\n");
        foreach (var reader in _readers) reader(data);
        return data;
    }

    private void Write(BasicReportData data)
    {
        _repeat = data.RepeatSelection;
        _shared = [.. data.Shared];
        _sharedReviewed = data.SharedReviewed;
        foreach (var (key, box) in _text) box.Text = data[key].ReplaceLineEndings();
        foreach (var trial in data.Trials) trial.Status = trial.State;
        foreach (var metric in data.Metrics) metric.Status = metric.State(data);
        foreach (var writer in _writers) writer(data);
        _openWord.Enabled = File.Exists(_store.Workfile);
    }

    private void Status(string text) { _status.Text = text; }
    private bool Confirm(string message) =>
        MessageBox.Show(this, message, "基础成果报告", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void Error(Exception ex)
    {
        Status(ex.Message);
        MessageBox.Show(this, ex.Message, "基础成果报告", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private async void Run(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        try { await action(); }
        catch (Exception ex) { Error(ex); }
        finally { _busy = false; }
    }

    private async Task<T> Background<T>(string message, Func<T> operation)
    {
        Status(message);
        _layout.Enabled = false;
        UseWaitCursor = true;
        try { return await Task.Run(operation); }
        finally { UseWaitCursor = false; _layout.Enabled = true; }
    }

    private Task Save()
    {
        var d = Read();
        _store.Save(d);
        _saved = d.ToJson();
        Status("已保存采用字典。装配需另行预览确认。");
        return Task.CompletedTask;
    }

    private Task OpenPath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new IOException("尚未生成该文件或目录，请先保存或装配。");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    private void ClosingReport(object? sender, FormClosingEventArgs e)
    {
        if (_busy) { e.Cancel = true; return; }
        try
        {
            var data = Read();
            if (data.ToJson() == _saved) return;
            switch (MessageBox.Show(this, "保存本次对采用字典的修改吗？", Text, MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button1))
            {
                case DialogResult.Yes: _store.Save(data); break;
                case DialogResult.No: break;
                default: e.Cancel = true; break;
            }
        }
        catch (Exception ex)
        {
            e.Cancel = !Confirm(ex.Message + "\n\n无法保存该内容。确认放弃未保存的修改并退出吗？");
        }
    }
}
