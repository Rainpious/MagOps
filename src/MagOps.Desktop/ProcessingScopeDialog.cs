using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    private void ShowScope()
    {
        if (Busy || _pending || !IsSeamPoint(Result) || !Current.Origins.TryGetValue(Selected.Id, out var origin) ||
            !origin.Artifacts.TryGetValue(Selected.Id, out var actual) || actual.Key != Result!.Key)
            throw new InvalidDataException("请先执行当前测点步骤。");
        using var view = new ProcessingScopeDialog(Session, origin, actual, Selected.Id);
        view.ShowDialog(this);
    }
}

internal sealed partial class ProcessingScopeDialog : Form
{
    private readonly Label summary=Caption("正在校对当前测点、上游输入、原表和逐点标记…","scopeSummary"),
        hint=Caption("","scopeHint"), status=Caption("","scopeStatus");
    private readonly TabControl pages=new() { Name="processing.scopePages", Dock=DockStyle.Fill };
    private readonly DataGridView lines=Table("scopeLines","同名线号汇总"),
        legs=Table("scopeLegs","连续测段"), points=Table("scopePoints","按源表顺序核对测点");
    private readonly TextBox notes=new() { Name="processing.scopeNotes",AccessibleName="复核方法和来源",
        Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical };
    private readonly ComboBox filter=Combo("scopeFilter","测点条件"), group=Combo("scopeGroup","线号或测段");
    private readonly CancellationTokenSource lifetime=new();
    private ProcessingScopeReview? review;
    private int[] selected=[];
    private sealed record Group(string Display,string? Line=null,int? Segment=null)
    {
        public override string ToString()=>Display;
    }

    private static Label Caption(string text,string name) => new()
    {
        Name="processing."+name,Text=text,AutoSize=true,Anchor=AnchorStyles.Left,
        UseMnemonic=false,Margin=new Padding(4,5,4,5),ForeColor=UiTheme.TextSecondary
    };
    private static ComboBox Combo(string name,string label) => new()
    {
        Name="processing."+name,AccessibleName=label,DropDownStyle=ComboBoxStyle.DropDownList,
        Anchor=AnchorStyles.Left,DropDownWidth=543,Enabled=false
    };

    public ProcessingScopeDialog(ProcessingSession session, ProcessingRun run, ProcessingArtifact stage,string stepId)
    {
        Text=$"测点作用范围    ·    {run.Plan.Name}    /    {stage.Label}";
        Name="processing.scopeDialog";
        Font=UiTheme.BodyFont;
        AutoScaleMode=AutoScaleMode.Dpi;
        AutoScaleDimensions=new SizeF(96,96);
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;
        BackColor=UiTheme.Workspace;
        ClientSize=new Size(1152,642);
        MinimumSize=new Size(742,485);
        var root=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1,RowCount=4, Padding=new Padding(12) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for (int i=0;i<4;i++) root.RowStyles.Add(i==2?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
        summary.Font=UiTheme.SectionFont;
        summary.ForeColor=UiTheme.Accent;
        root.Controls.Add(summary,0,0);
        root.Controls.Add(hint,0,1);
        void Add(string title,Control content)
        {
            var tab=new TabPage(title) { Padding=new Padding(4),BackColor=UiTheme.Surface };
            tab.Controls.Add(content);
            pages.TabPages.Add(tab);
        }
        Add("各测线",lines);
        Add("连续测段",legs);
        var details=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=2 };
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        details.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        details.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var actions=new FlowLayoutPanel { Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Margin=Padding.Empty };
        actions.Controls.AddRange([group,filter]);
        details.Controls.Add(actions,0,0);
        details.Controls.Add(points,0,1);
        Add("逐点核对",details);
        Add("依据与限制",notes);
        var step=run.Plan.Steps.Single(s=>s.Id==stepId);
        if (stage.Tool=="level" || stage.Tool=="heading" && step.Parameters.GetValueOrDefault("method")!="同轨反向复测")
            Add("三线对照",TripletPanel(session,run,stepId));
        root.Controls.Add(pages,0,2);
        var end=new TableLayoutPanel { Dock=DockStyle.Top,AutoSize=true,ColumnCount=2, RowCount=1,Margin=Padding.Empty };
        end.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        end.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var close=UiComponents.Button("关闭",(_,_)=>Close(),UiButtonRole.Subtle);
        close.Name="processing.scopeClose";
        CancelButton=close;
        end.Controls.Add(status,0,0);
        end.Controls.Add(close,1,0);
        root.Controls.Add(end,0,3);
        Controls.Add(root);
        void Fit()
        {
            bool compact=pages.SelectedIndex==4 && root.Height<LogicalToDeviceUnits(460);
            summary.Visible=hint.Visible=!compact;
            int width=Math.Max(320,root.ClientSize.Width-root.Padding.Horizontal-25);
            summary.MaximumSize=hint.MaximumSize=new Size(width,0);
            status.MaximumSize=new Size(Math.Max(250,width-close.Width-24),0);
            group.Width=Math.Min(LogicalToDeviceUnits(390),(width-38)/2);
            filter.Width=Math.Min(LogicalToDeviceUnits(304),(width-38)/2);
        }
        root.Resize+=(_,_)=>Fit();
        SetupTables();
        filter.Items.AddRange(["全部测点","本步留出","本步留出且改值","仅历史留出","仅历史留出且本步改值",
            "本步留出且标有 Estimated","累计保护","保护且本步改值","本步改值","当前磁场掩膜","本步屏蔽"]);
        filter.SelectedIndex=0;
        filter.SelectedIndexChanged+=(_,_)=>SelectPoints();
        group.SelectedIndexChanged+=(_,_)=>SelectPoints();
        pages.SelectedIndexChanged+=(_,_)=>{Fit(); Explain();};
        Shown+=async (_,_) =>
        {
            var room=Screen.FromControl(this).WorkingArea;
            int width=Math.Min(room.Width-12,LogicalToDeviceUnits(1160)),
                height=Math.Min(room.Height-12,LogicalToDeviceUnits(656));
            Bounds=new Rectangle(room.Left+(room.Width-width)/2,room.Top+(room.Height-height)/2,width,height);
            Fit();
            var token=lifetime.Token;
            try
            {
                var verified=await Task.Run(()=>session.OpenScopeReview(run,stepId,token),token);
                if (!token.IsCancellationRequested && !IsDisposed) Populate(verified);
            }
            catch(Exception ex)
            {
                if(token.IsCancellationRequested || IsDisposed)return;
                review=null;
                foreach(var t in new[]{lines,legs,points})t.RowCount=0;
                group.Enabled=filter.Enabled=false;
                summary.ForeColor=UiTheme.Warning;
                summary.Text="作用范围复核未完成";
                hint.Text="请检查当前输入与处理批次，重新执行受影响的步骤。";
                notes.Text=ex.Message;
                pages.SelectedIndex=3;
            }
        };
        FormClosing+=(_,_)=>lifetime.Cancel();
        Disposed+=(_,_)=>{ lifetime.Cancel(); lifetime.Dispose(); };
    }

    private void Populate(ProcessingScopeReview data)
    {
        review=data;
        var n=data.Totals;
        string Change(int count)=>data.Comparable?count.ToString("N0"):"不可比";
        summary.Text=$"{n.Total:N0} 点    ·    本步留出 {n.StepHeld:N0}    ·    仅历史留出 {n.HistoryOnly:N0}    ·    累计保护 {n.Protected:N0}    ·    本步改值 {Change(n.Changed)}";
        hint.Text=!data.Comparable?"输入或物理量转换无同类前值，改值数和逐点改正量不作比较。":
            n.HistoryOnly>0?$"仅历史留出中有 {n.HistoryChanged:N0} 点本步改值。上游留出不会自动限制后续步骤。":
            n.HeldEstimated>0?$"有 {n.HeldEstimated:N0} 个本步留出点同时标有 Estimated。验证候选也可带此标记，不能据此判定参加拟合。":
            "前后磁场均有效才统计改值。本步留出、保护和掩膜可以重合。";
        if(n.HistoryChanged>0 || n.StepHeldChanged>0 || n.ProtectedChanged>0)hint.ForeColor=UiTheme.Warning;
        notes.Text=string.Join(Environment.NewLine,data.Warnings.Concat(new[]{
            "本步留出取当前步骤的 StepFlags。仅历史留出指累计标有 Holdout 但本步没有该标记的点。",
            "上游留出不会自动成为下游留出。确认后的方向组常量可作用于保护点和留出点。验证候选也可标有 Estimated。",
            "记录号从 1 起算。数据行是原文件行号扣除一行表头。原表含空行或带换行的单元格时两者可能不同。",
            "各测线按线号汇总。同名线如分属不同架次，请按连续段和原行复核。掩膜仅统计磁场。",
            "本步改正量为本步值减上一步值，单位 nT。破折号表示无有效值或物理量不可比，0 表示已核实未改值。",
            "表格与复制值用 9 位有效数字。将鼠标停在数值上，可查看完整精度。",
            "来源 SHA-256  "+data.SourceHash,"步骤  "+data.StepId+"    "+data.Tool,"步骤指纹  "+data.StepKey,
            "上游通道  "+(data.ParentChannel??"—"),"当前通道  "+data.Channel,"投影  "+data.ProjectionKey
        }));
        lines.RowCount=data.Lines.Count;
        legs.RowCount=data.Segments.Count;
        group.BeginUpdate();
        try
        {
            group.Items.Add(new Group("全部测点范围"));
            foreach(var k in data.Lines) group.Items.Add(new Group("测线  "+k.Line,k.Line));
            foreach(var s in data.Segments)
                group.Items.Add(new Group($"第 {s.SegmentId} 段   {s.Line}   行 {s.FirstRow}–{s.LastRow}",null,s.SegmentId));
        }
        finally {group.EndUpdate();}
        group.Enabled=filter.Enabled=true;
        if(trace!=null)trace.Enabled=true;
        group.SelectedIndex=0;
    }

    private void Explain()
    {
        if(review==null)return;
        status.Text=pages.SelectedIndex switch
        {
            0=>"同名线合并统计。双击或回车查看该线全部测点。",
            1=>"每段独立统计。双击或回车定位原始测段。",
            2=>$"当前筛选 {selected.Length:N0} 点。可选中行并复制，未改动本步设置。",
            4=>selectionText,
            _=>"仅核对已运行的测点版本，不改变处理历史。"
        };
    }
}
