using static MagOps.Desktop.FieldClockControls;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class FieldTimeReviewDialog : Form
{
    private readonly FieldMagFolderAnalysis analysis;
    private readonly record struct Entry(FieldMagFileScan Scan, GsmAcquisitionSession Session);
    private readonly Entry[] entries;
    private readonly string[] flightFiles;
    private readonly HashSet<string> duplicateNames;
    private readonly List<(string Zone,string Path,FieldMagTimeGap Gap)> gapRows = [];
    private string FileLabel(string path) => duplicateNames.Contains(Path.GetFileName(path)) ? path : Path.GetFileName(path);
    private readonly DataGridView sessions = Table("sessions", "19T 采集会话");
    private readonly DataGridView coverage = Table("coverage", "基站时区假设及覆盖");
    private readonly DataGridView byFlight = Table("flights", "按机载文件的覆盖");
    private readonly DataGridView gaps = Table("gaps", "未覆盖的机载记录");
    private readonly DataGridView references = Table("references", "机载时钟依据");
    private readonly DataGridView originals = Table("originals", "原始基站时钟");
    private readonly TabControl tabs = new() { Name="time.pages", Dock=DockStyle.Fill, Margin=Padding.Empty };
    private readonly ComboBox scope = Choice("scope","基站范围",164);
    private readonly ComboBox flight = Choice("flight","机载参照",260);
    private readonly CheckBox extra = new() { Name="time.extra", Text="另试偏移（分钟）", AutoSize=true, Anchor=AnchorStyles.Left };
    private readonly NumericUpDown minutes = new()
    {
        Name="time.minutes", AccessibleName="基站时区相对 UTC 偏移分钟", Width=85, Minimum=-840, Maximum=840,
        Increment=15, Anchor=AnchorStyles.Left, Enabled=false
    };
    private readonly Button calculate;
    private readonly Button viewSource;
    private readonly Button manage;
    private readonly FieldMagClockApplication? applied;
    private readonly Label detail = Note("detail");
    private readonly Label status = Note("status");
    private readonly CancellationTokenSource lifetime = new();
    private bool busy;
    private IReadOnlyList<GsmClockReading> raw = [];
    private Entry? Selected => sessions.CurrentRow?.Tag is Entry e ? e : null;

    public FieldTimeReviewDialog(FieldMagFolderAnalysis data, FieldMagClockApplication? current = null,
        Func<Form,GsmAcquisitionSession,bool>? edit = null)
    {
        analysis = data;
        applied = current;
        entries = data.Files.SelectMany(f => f.GsmAcquisitionSessions.Select(s => new Entry(f,s)))
            .OrderBy(e => e.Scan.Path, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Session.Ordinal).ToArray();
        flightFiles = data.UavSamples.Select(x => x.SourceFile).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
        duplicateNames = data.Files.GroupBy(f => Path.GetFileName(f.Path), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Name = "field.timeDialog";
        Text = "19T 会话与时区核对";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.BodyFont;
        BackColor = UiTheme.Workspace;
        ClientSize = new Size(1100, 690);
        MinimumSize = new Size(820,565);
        ShowInTaskbar = false;
        var layout = new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(12), ColumnCount=1, RowCount=7 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for (int i=0;i<7;i++) layout.RowStyles.Add(i is 1 or 4
            ? new RowStyle(SizeType.Percent, i==1 ? 40 : 60) : new RowStyle(SizeType.AutoSize));
        var title = Note("summary");
        title.Font = UiTheme.SectionFont;
        int pending = entries.Count(e=>e.Session.RequiresDateReview);
        title.Text = $"{entries.Length:N0} 段 19T 记录    ·    {pending:N0} 段日期待核    ·    {flightFiles.Length:N0} 份机载文件";
        if (current != null) title.Text += $"    ·    人工确认 {current.Sessions.Count(x=>x.AppliedOffsetMinutes.HasValue && x.Resolution.CanApply)} 段";
        title.ForeColor = UiTheme.Accent;
        layout.Controls.Add(title,0,0);
        layout.Controls.Add(sessions,0,1);
        layout.Controls.Add(detail,0,2);
        scope.Items.AddRange(["所选会话","同设备汇总"]);
        scope.SelectedIndex = 0;
        flight.Items.Add("所有机载文件");
        foreach (string file in flightFiles) flight.Items.Add(FileLabel(file));
        flight.SelectedIndex = 0;
        var controls = Flow();
        calculate = UiComponents.Button("对比覆盖", async (_,_)=>await CompareAsync(),UiButtonRole.Primary);
        calculate.Name = "time.compare";
        controls.Controls.AddRange([scope,flight,extra,minutes,calculate]);
        layout.Controls.Add(controls,0,3);
        AddPage("时区覆盖",coverage);
        AddPage("按机载文件",byFlight);
        AddPage("缺口",gaps);
        AddPage("机载参照",references);
        AddPage("原始记录",originals);
        layout.Controls.Add(tabs,0,4);
        layout.Controls.Add(status,0,5);
        var bottom = Flow();
        viewSource = UiComponents.Button("查看所选会话原始记录",async (_,_)=>await ShowOriginalsAsync(),UiButtonRole.Subtle);
        viewSource.Name = "time.source";
        var close = UiComponents.Button("关闭",(_,_)=>Close(),UiButtonRole.Subtle);
        close.Name = "time.close";
        CancelButton = close;
        var hint = Note("scopeHint");
        hint.Anchor=AnchorStyles.Left;
        hint.Text = "上表按初始质量试算。采用前重算完整基站和工区覆盖。";
        manage = UiComponents.Button("确认或撤回时区…",(_,_) =>
        {
            if (busy || Selected is not { } selected || edit == null) return;
            try
            {
                if (edit(this,selected.Session)) DialogResult=DialogResult.OK;
            }
            catch(Exception ex) { status.ForeColor=UiTheme.Warning; status.Text=ex.Message; }
        });
        manage.Name = "time.manage";
        manage.Visible = edit != null;
        bottom.Controls.AddRange([viewSource,manage,close,hint]);
        layout.Controls.Add(bottom,0,6);
        Controls.Add(layout);
        void AddPage(string text,DataGridView grid)
        {
            var page = new TabPage(text) { Padding=new Padding(3), BackColor=UiTheme.Surface };
            page.Controls.Add(grid);
            tabs.TabPages.Add(page);
        }
        void Fit()
        {
            int limit = Math.Max(320,layout.ClientSize.Width-layout.Padding.Horizontal-14);
            foreach(var label in new[] {title,detail,status}) label.MaximumSize = new Size(limit,0);
        }
        layout.ClientSizeChanged += (_,_)=>Fit();
        Fit();
        Populate();
        sessions.SelectionChanged += (_,_)=>RefreshChoice(true);
        flight.SelectedIndexChanged += (_,_)=>RefreshChoice(false);
        scope.SelectedIndexChanged += (_,_)=>RefreshChoice(false);
        extra.CheckedChanged += (_,_)=> { minutes.Enabled = extra.Checked; RefreshChoice(false); };
        minutes.ValueChanged += (_,_)=>RefreshChoice(false);
        tabs.SelectedIndexChanged += async (_,_) =>
        {
            if (!busy && tabs.SelectedIndex == 4 && raw.Count == 0) await ShowOriginalsAsync();
        };
        Shown += async (_,_) =>
        {
            var room = Screen.FromControl(this).WorkingArea;
            int width = Math.Min(room.Width-12, LogicalToDeviceUnits(1080));
            int height = Math.Min(room.Height-12, LogicalToDeviceUnits(665));
            Bounds = new Rectangle(room.Left+(room.Width-width)/2,room.Top+(room.Height-height)/2,width,height);
            sessions.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
            coverage.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
            byFlight.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;
            gaps.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;
            references.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;
            originals.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;
            foreach(var table in new[] {sessions,coverage,byFlight,gaps,references,originals})
                table.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            if (sessions.Rows.Count > 0) sessions.CurrentCell = sessions.Rows[0].Cells[0];
            RefreshChoice(true);
            await CompareAsync();
        };
        FormClosing += (_,_) => lifetime.Cancel();
        Disposed += (_,_) => { lifetime.Cancel(); lifetime.Dispose(); };
    }



    private void Populate()
    {
        Columns(sessions,("文件",121),("设备号",115),("段",45),("日期",85),("采集头",112),("原始起点",161),("原始终点",161),("记录数",86),("原行",114),("时区状态",140));
        foreach(var entry in entries)
        {
            var s = entry.Session;
            int n = sessions.Rows.Add(FileLabel(entry.Scan.Path), Serial(s.InstrumentSerialNumber),s.Ordinal,
                s.RequiresDateReview ? "待核" : "已解析",s.RawDateText, FormatClock(s.FirstSourceDateTime),
                FormatClock(s.LastSourceDateTime),s.RecordCount.ToString("N0"),$"{s.FirstSourceLine}–{s.LastSourceLine}",EffectiveLabel(entry));
            sessions.Rows[n].Tag=entry;
            sessions.Rows[n].Cells[0].ToolTipText=entry.Scan.Path;
            if (s.RequiresDateReview) sessions.Rows[n].Cells[3].Style.ForeColor=UiTheme.Warning;
        }
        Columns(coverage,("基站时区",132),("换算起点 UTC",153),("换算终点 UTC",153),("精确",103),("插值",103),("缺失",103),("有效机载",111),("覆盖率",136));
        Columns(byFlight,("时区",90),("机载文件",185),("起点 UTC",163),("终点 UTC",163),("覆盖",75),("有效机载点",96),("覆盖率",92));
        Columns(gaps,("时区",85),("机载文件",140),("缺口起点 UTC",153),("缺口终点 UTC",153),("记录号",100),("点数",72),("原因",165));
        Columns(references,("机载文件",180),("时钟",92),("有效参照",88),("总记录",76),("判断依据",270));
        Columns(originals,("原文件行",88),("记录号",76),("时间原文",120),("原始时钟",165),("分辨率 ms",104),("磁场 nT",108),("SQ",62));
        gaps.VirtualMode=true;
        gaps.CellValueNeeded += (_,e) =>
        {
            if ((uint)e.RowIndex >= (uint)gapRows.Count) return;
            var (zone,path,gap) = gapRows[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => zone, 1 => FileLabel(path), 2 => Utc(gap.FirstUtc), 3 => Utc(gap.LastUtc),
                4 => $"{gap.FirstSourceRecord}–{gap.LastSourceRecord}", 5 => gap.Records.ToString("N0"),
                6 => Reason(gap.Reason), _ => null
            };
        };
        gaps.CellToolTipTextNeeded += (_,e) =>
        {
            if ((uint)e.RowIndex >= (uint)gapRows.Count) return;
            var row = gapRows[e.RowIndex];
            if (e.ColumnIndex == 1) e.ToolTipText = row.Path;
            if (e.ColumnIndex == 6) e.ToolTipText = row.Gap.Reason;
        };
        originals.VirtualMode=true;
        originals.CellValueNeeded += (_,e) =>
        {
            if ((uint)e.RowIndex >= (uint)raw.Count) return;
            var r = raw[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => r.SourceLine, 1 => r.SourceRecord, 2 => r.RawTimeText, 3 => FormatClock(r.SourceDateTime),
                4 => r.SourceTimeResolutionMs.ToString("G7"), 5 => r.MagneticFieldNt, 6 => r.Sq, _ => null
            };
        };
    }
}
