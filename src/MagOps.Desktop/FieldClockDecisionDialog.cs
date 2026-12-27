using MagOps.Infrastructure.Services;
using static MagOps.Desktop.FieldClockControls;

namespace MagOps.Desktop;

internal sealed partial class FieldClockDecisionDialog : Form
{
    private readonly GsmAcquisitionSession selected;
    private readonly FieldMagClockPolicy policy;
    private readonly FieldMagClockApplication current;
    private readonly Func<FieldMagClockPolicy,CancellationToken,FieldClockEvaluation> evaluate;
    private readonly Label heading=Note("clockHeading"), hint=Note("clockHint"), outcome=Note("clockOutcome");
    private readonly ComboBox target=Choice("clockTarget","操作范围",184), offset=Choice("clockOffset","仪器时区",182),
        prior=Choice("clockPrior","要撤回的决定",506);
    private readonly DateTimePicker from=Day("clockFrom"), through=Day("clockThrough");
    private readonly NumericUpDown minutes=new() { Name="time.clockMinutes", AccessibleName="时区偏移分钟",
        Minimum=-840,Maximum=840,Increment=15,Width=106,Anchor=AnchorStyles.Left };
    private readonly TextBox reason=new() { Name="time.clockReason",AccessibleName="核定依据", Width=458,
        PlaceholderText="可填写现场授时记录、设备照片、复核人员或撤回原因",MaxLength=400,Anchor=AnchorStyles.Left };
    private readonly DataGridView affected=Table("clockSessions","涉及的设备会话");
    private readonly DataGridView coverage=Table("clockCompare","按作业日与机载文件复算覆盖");
    private readonly DataGridView history=Table("clockHistory","工区时区决定历史");
    private readonly TabControl pages=new() { Name="time.clockPages", Dock=DockStyle.Fill,Margin=Padding.Empty };
    private readonly TextBox notes=new() { Name="time.clockNotes", AccessibleName="影响与限制",ReadOnly=true,
        Multiline=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical };
    private readonly Button preview,apply;
    private readonly CheckBox accept=new() { Name="time.clockAccept", AutoSize=true, Anchor=AnchorStyles.Left,
        Text="已核对设备时区、适用范围与覆盖影响",Enabled=false };
    private readonly FlowLayoutPanel interval=Flow();
    private readonly CancellationTokenSource lifetime=new();
    private FieldClockEvaluation? ready;
    private bool busy;

    private sealed record PriorItem(FieldMagClockDecision Decision,string Label)
    {
        public override string ToString() => Label;
    }
    private static DateTimePicker Day(string name) => new() { Name="time."+name, Width=152,
        AccessibleName=name=="clockFrom"?"设备日期起":"设备日期止",
        Format=DateTimePickerFormat.Custom, CustomFormat="yyyy-MM-dd", Anchor=AnchorStyles.Left };
    private static Label TextNote(string text)
    {
        var label=Note("");
        label.Name="";
        label.Text=text;
        return label;
    }

    public FieldClockDecisionDialog(GsmAcquisitionSession selected,FieldMagClockPolicy policy,
        FieldMagClockApplication current,Func<FieldMagClockPolicy,CancellationToken,FieldClockEvaluation> evaluate)
    {
        this.selected=selected;
        this.policy=policy;
        this.current=current;
        this.evaluate=evaluate;
        Text="确认或撤回 19T 时区    ·    当前工区";
        Name="field.clockDecision";
        StartPosition=FormStartPosition.CenterParent;
        AutoScaleMode=AutoScaleMode.Dpi;
        AutoScaleDimensions=new SizeF(96,96);
        Font=UiTheme.BodyFont;
        BackColor=UiTheme.Workspace;
        ClientSize=new Size(1110,666);
        MinimumSize=new Size(767,542);
        ShowInTaskbar=false;
        var page=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=8 };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<8;i++)page.RowStyles.Add(i==6?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
        var file=current.Sessions.First(x=>x.Session.AcquisitionSessionId==selected.AcquisitionSessionId);
        heading.Text=$"GSM-19T  {Serial(selected.InstrumentSerialNumber)}    ·    {Path.GetFileName(file.SourceFile)}    第 {selected.Ordinal} 段";
        heading.Font=UiTheme.SectionFont;
        heading.ForeColor=UiTheme.Accent;
        page.Controls.Add(heading,0,0);
        var resolution=policy.Resolve(selected);
        hint.Text=$"设备钟面  {FormatClock(selected.FirstSourceDateTime)} — {FormatClock(selected.LastSourceDateTime)}    {resolution.Explanation}";
        page.Controls.Add(hint,0,1);
        target.Items.AddRange(["确认所选会话","按仪器与日期期间","撤回已有决定"]);
        offset.Items.AddRange(["UTC+0","北京时间 UTC+8","其他偏移（分钟）"]);
        target.SelectedIndex=0;
        int initial=resolution.OffsetMinutes??0;
        offset.SelectedIndex=initial switch { 0=>0,480=>1,_=>2 };
        minutes.Value=initial;
        SetDay(from,selected.FirstSourceDateTime);
        SetDay(through,selected.LastSourceDateTime);
        static void SetDay(DateTimePicker box,DateTime? value)
        {
            if(value is DateTime v && v.Date>=box.MinDate && v.Date<=box.MaxDate) box.Value=v.Date;
        }
        foreach(var choice in policy.Active.OrderByDescending(d=>d.Revision))
            prior.Items.Add(new PriorItem(choice,$"#{choice.Revision}   {Scope(choice)}    {Offset(choice.OffsetMinutes!.Value)}"));
        var choose=Flow();
        choose.Controls.AddRange([TextNote("操作"),target,offset,minutes,prior]);
        page.Controls.Add(choose,0,2);
        var periodHelp=TextNote("含首尾两天，按仪器上显示的日期。会话决定优先。");
        interval.Controls.AddRange([TextNote("设备日期"),from,TextNote("至"),through,periodHelp]);
        page.Controls.Add(interval,0,3);
        var request=Flow();
        preview=UiComponents.Button("重算影响",async (_,_)=>await PreviewAsync());
        preview.Name="time.clockPreview";
        request.Controls.AddRange([TextNote("核定依据"),reason,preview]);
        page.Controls.Add(request,0,4);
        page.Controls.Add(outcome,0,5);
        void AddTab(string text,Control control)
        {
            var tab=new TabPage(text) { Padding=new Padding(3), BackColor=UiTheme.Surface };
            tab.Controls.Add(control);
            pages.TabPages.Add(tab);
        }
        AddTab("会话与 UTC",affected);
        AddTab("覆盖变化",coverage);
        AddTab("影响与限制",notes);
        AddTab($"决定历史（{policy.Revision}）",history);
        page.Controls.Add(pages,0,6);
        var end=Flow();
        apply=UiComponents.Button("保存并重算",async (_,_)=>await CommitAsync(),UiButtonRole.Primary);
        apply.Name="time.clockApply";
        var cancel=UiComponents.Button("取消",(_,_)=>Close(),UiButtonRole.Subtle);
        cancel.Name="time.clockCancel";
        CancelButton=cancel;
        var areaHelp=TextNote("只更新当前工区，保留原文件和既有成果。");
        end.Controls.AddRange([accept,apply,cancel,areaHelp]);
        page.Controls.Add(end,0,7);
        Controls.Add(page);
        void Fit()
        {
            int Px(int n)=>LogicalToDeviceUnits(n);
            int room=Math.Max(300,page.ClientSize.Width-page.Padding.Horizontal-20);
            bool compact=page.ClientSize.Height<Px(490);
            bool narrow=room<Px(730);
            hint.Visible=!compact;
            areaHelp.Visible=periodHelp.Visible=!compact && !narrow;
            heading.MaximumSize=new Size(room,heading.Font.Height+2);
            heading.AutoEllipsis=true;
            hint.MaximumSize=outcome.MaximumSize=new Size(room,0);
            int choice=Math.Min(Px(186),Math.Max(Px(119),(room-Px(146))/2));
            target.Width=offset.Width=choice;
            minutes.Width=Px(90);
            prior.Width=Math.Clamp(room-choice-Px(62),Px(160),Px(487));
            reason.Width=Math.Clamp(room-Px(171),Px(123),Px(482));
            from.Width=through.Width=Math.Clamp((room-Px(108))/2,Px(114),Px(153));
        }
        page.Resize+=(_,_)=>Fit();
        InitializeRows();
        target.SelectedIndexChanged+=(_,_)=>ClearPreview();
        offset.SelectedIndexChanged+=(_,_)=>ClearPreview();
        minutes.ValueChanged+=(_,_)=>ClearPreview();
        prior.SelectedIndexChanged+=(_,_)=>ClearPreview();
        from.ValueChanged+=(_,_)=>ClearPreview();
        through.ValueChanged+=(_,_)=>ClearPreview();
        reason.TextChanged+=(_,_)=>ClearPreview();
        accept.CheckedChanged+=(_,_)=>apply.Enabled=!busy && accept.Checked && ready!=null;
        Shown+=(_,_) =>
        {
            var room=Screen.FromControl(this).WorkingArea;
            int w=Math.Min(room.Width-12,LogicalToDeviceUnits(1120));
            int h=Math.Min(room.Height-12,LogicalToDeviceUnits(678));
            Bounds=new Rectangle(room.Left+(room.Width-w)/2,room.Top+(room.Height-h)/2,w,h);
            prior.DropDownWidth=Math.Min(room.Width-16,LogicalToDeviceUnits(668));
            Fit();
            foreach(var grid in new[]{affected,coverage,history})
            {
                grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
                foreach(DataGridViewColumn column in grid.Columns)
                {
                    int title=TextRenderer.MeasureText(column.HeaderText,grid.ColumnHeadersDefaultCellStyle.Font??grid.Font).Width;
                    if(column.HeaderText=="作业日")
                        title=Math.Max(title,TextRenderer.MeasureText("2026-12-20",grid.Font).Width);
                    column.MinimumWidth=Math.Max(column.MinimumWidth,title+LogicalToDeviceUnits(12));
                }
                grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
            }
            ClearPreview();
        };
        FormClosing+=(_,_)=>lifetime.Cancel();
        Disposed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
    }

    private void ClearPreview()
    {
        ready=null;
        accept.Enabled=accept.Checked=apply.Enabled=false;
        affected.Rows.Clear();
        coverage.Rows.Clear();
        notes.Text=heading.Text+Environment.NewLine+hint.Text+Environment.NewLine+
            "设备日期按仪器钟面，含首尾两天。会话决定优先。只更新当前工区，保留原文件和既有成果。";
        bool withdraw=target.SelectedIndex==2, period=target.SelectedIndex==1;
        prior.Visible=withdraw;
        interval.Visible=period;
        offset.Visible=!withdraw;
        minutes.Visible=!withdraw && offset.SelectedIndex==2;
        apply.Text=withdraw?"撤回并重算":"确认并重算";
        bool disabled=withdraw?prior.SelectedIndex<0:selected.RequiresDateReview ||
            period && string.IsNullOrWhiteSpace(selected.InstrumentSerialNumber);
        outcome.ForeColor=disabled?UiTheme.Warning:UiTheme.TextSecondary;
        outcome.Text=withdraw ? prior.Items.Count==0?"当前工区没有可撤回的决定。":
            prior.SelectedIndex<0?"请选择要撤回的决定。撤回会话后不会重新套用该设备的期间。":"请重算撤回后的覆盖。"
            : disabled?"日期待核或仪器身份不足。请查阅原始记录或改选可用的会话。"
            : "先按同一批机载点重算，再核对覆盖变化。时区取设备钟面减 UTC，正 480 分钟为北京时间。";
        preview.Enabled=!busy && !disabled;
        pages.SelectedIndex=withdraw?3:0;
    }

    private FieldMagClockPolicy Candidate()
    {
        string why=reason.Text.Trim();
        int value=offset.SelectedIndex switch {0=>0,1=>480,_=>(int)minutes.Value};
        return target.SelectedIndex switch
        {
            0=>policy.WithSession(selected,value,why),
            1=>policy.WithDevicePeriod(selected,DateOnly.FromDateTime(from.Value),DateOnly.FromDateTime(through.Value),value,why),
            2 when prior.SelectedItem is PriorItem entry=>policy.Withdraw(entry.Decision.DecisionId,why),
            _=>throw new InvalidOperationException("请选择要撤回的记录。")
        };
    }
}
