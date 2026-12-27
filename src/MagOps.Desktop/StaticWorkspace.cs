using MagOps.Reporting;
using System.Diagnostics;
using System.Globalization;
using System.Drawing.Drawing2D;

namespace MagOps.Desktop;

internal sealed class StaticWorkspace : UserControl
{
    TrialExclusion[] exclusions=[];
    readonly Button reviewButton;
    void SetExclusions(TrialExclusion[] items)
    {
        exclusions=items;
        reviewButton.Text=items.Length==0?"人工排除":$"人工排除（{items.Length}）";
        InvalidateRun();
    }
    void EditExclusions()
    {
        if(a==null || Pair&&b==null)throw new InvalidOperationException("请先导入试验数据。");
        using var window=new Form {Text="人工排除 · 校时后 UTC",StartPosition=FormStartPosition.CenterParent,
            ShowInTaskbar=false,MinimizeBox=false,MinimumSize=LogicalToDeviceUnits(new Size(700,340)),
            ClientSize=LogicalToDeviceUnits(new Size(820,390)),Font=Font};
        var grid=Grid();
        grid.ReadOnly=false;grid.AllowUserToAddRows=true;grid.AllowUserToDeleteRows=true;
        grid.SelectionMode=DataGridViewSelectionMode.CellSelect;
        foreach(string field in new[]{"开始 UTC（含）","结束 UTC（含）","排除原因（必填）"})grid.Columns.Add(field,field);
        grid.Columns[2].FillWeight=135;
        foreach(var x in exclusions)grid.Rows.Add(Fmt(x.StartUtc),Fmt(x.EndUtc),x.Reason);
        var caption=UiComponents.HelpLabel("起止按 yyyy-MM-dd HH:mm:ss.fff 填写。两端均包含。配对试验同时排除两台仪器在该时段的数据。");
        caption.Dock=DockStyle.Top;caption.Padding=new Padding(8);
        var bar=Bar();bar.Dock=DockStyle.Bottom;
        void Apply()
        {
            grid.EndEdit();
            var entries=new List<TrialExclusion>();
            DateTimeOffset Read(string? text)
            {
                if(!DateTimeOffset.TryParseExact(text?.Trim(),["yyyy-MM-dd HH:mm:ss","yyyy-MM-dd HH:mm:ss.FFFFFFF"],
                    CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var utc))
                    throw new InvalidDataException("请按提示填写完整 UTC 日期和时间。");
                return utc;
            }
            foreach(DataGridViewRow row in grid.Rows)
            {
                if(row.IsNewRow)continue;
                string TextOf(int i)=>row.Cells[i].Value?.ToString()?.Trim()??"";
                entries.Add(new(Read(TextOf(0)),Read(TextOf(1)),TextOf(2)));
            }
            TrialReview.Validate(entries,Parse(start.Text),Parse(end.Text));
            SetExclusions(entries.OrderBy(x=>x.StartUtc).ToArray());
            window.DialogResult=DialogResult.OK;
        }
        var close=Btn("取消",()=>window.Close());window.CancelButton=close;
        bar.Controls.AddRange([Btn("删除当前行",()=>{if(grid.CurrentRow is {IsNewRow:false} r)grid.Rows.Remove(r);}),
            Btn("应用并待重算",()=>Guard(Apply),true),close]);
        window.Controls.Add(grid);window.Controls.Add(caption);window.Controls.Add(bar);
        window.ShowDialog(this);
    }
    readonly Func<string?> folder;
    readonly Panel home=new(){Dock=DockStyle.Fill}, editor=new(){Dock=DockStyle.Fill};
    readonly DataGridView history=Grid();
    readonly ComboBox zoneA=Choice("UTC+0","UTC+8"), zoneB=Choice("UTC+0","UTC+8");
    readonly TextBox fileA=new(){ReadOnly=true},fileB=new(){ReadOnly=true},start=new(),end=new(),name=new(),
        conditions=new(){Multiline=true,Height=72,PlaceholderText="仪器编号、供电、安装与运行状态"};
    readonly NumericUpDown interval=new(){DecimalPlaces=5,Minimum=.00001m,Maximum=86400,Increment=.125m};
    readonly Label status=Caption(""), info=Caption(""), summary=Caption("");
    readonly TrialPlot raw=new(),detail=new();
    readonly TabControl tables=new TabControl(){Dock=DockStyle.Fill};
    readonly Button save, export;
    readonly TextBox dateFix=new(){PlaceholderText="原日期不变 / yyyy-MM-dd"};
    readonly NumericUpDown correction=new(){Minimum=-86400,Maximum=86400};
    readonly CheckBox acceptFit=new(){Text="确认采用拟合时标",AutoSize=true};
    readonly Label candidate=Caption("");
    int Days=>b==null || string.IsNullOrWhiteSpace(dateFix.Text)?0:
        (DateTime.ParseExact(dateFix.Text.Trim(),"yyyy-MM-dd",CultureInfo.InvariantCulture)-b.Rows[0].Time.ToOffset(TimeSpan.FromHours(b.Offset)).Date).Days;
    DateTimeOffset Adjust(TrialRow row)=>row.Time.AddDays(Days).AddSeconds((int)correction.Value);
    void Suggest()
    {
        if(a==null || b==null)throw new InvalidOperationException("先导入两台仪器。");
        var air=a.Rows.Where(r=>r.Mag.HasValue && (!r.Coarse || r.Estimate!=null)).ToArray();
        var station=b.Rows.Where(r=>r.Mag.HasValue).ToArray();
        if(air.Length<2 || station.Length<35)throw new InvalidOperationException("有效记录不足。");
        var origin=air[0].Effective;
        var bins=air.GroupBy(r=>(int)(r.Effective-origin).TotalSeconds).ToDictionary(g=>g.Key,g=>g.Average(r=>r.Mag!.Value));
        var records=station.Select(r=>((int)Math.Floor((r.Time.AddDays(Days)-origin).TotalSeconds),r.Mag!.Value)).ToArray();
        int initial=-records[0].Item1;
        double best=-2;int shift=0;
        // Correlate clipped 30-second increments near the two acquisition starts.
        int lag=Math.Max(1,(int)Math.Round(30/b.Seconds));
        for(int s=Math.Max(-86400,initial-1800);s<=Math.Min(86400,initial+1800);s++)
        {
            double xy=0,xx=0,yy=0,xs=0,ys=0;int n=0;
            for(int j=lag;j<records.Length;j+=Math.Max(1,records.Length/3000))
            {
                if(!bins.TryGetValue(records[j].Item1+s,out double u)||!bins.TryGetValue(records[j-lag].Item1+s,out double v))continue;
                double x=Math.Clamp(u-v,-1,1),y=Math.Clamp(records[j].Item2-records[j-lag].Item2,-1,1);
                xy+=x*y;xx+=x*x;yy+=y*y;xs+=x;ys+=y;n++;
            }
            if(n<30 || n<Math.Min(3000,records.Length)*.5 || xx*n<=xs*xs || yy*n<=ys*ys)continue;
            double score=(xy*n-xs*ys)/Math.Sqrt((xx*n-xs*xs)*(yy*n-ys*ys));
            if(score>best){best=score;shift=s;}
        }
        candidate.Text=best<.3?"未找到可靠候选，请核对日期。":$"候选 {shift:+0;-0;0} 秒 · r={best:F3}，请核对后手填。";
    }
    TrialSource? a,b;
    StaticSurvey? result;
    string kind="",context="";
    bool Pair=>kind=="PAIR";
    static DataGridView Grid()=>new(){Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
        RowHeadersVisible=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,BackgroundColor=Color.White,BorderStyle=BorderStyle.None};
    static ComboBox Choice(params string[] items){
        var c=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};c.Items.AddRange(items);c.SelectedIndex=0;return c;
    }
    static Label Caption(string s)=>new(){Text=s,AutoSize=true,ForeColor=UiTheme.TextSecondary,Margin=new Padding(4,8,4,5)};
    static FlowLayoutPanel Bar()=>new(){Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(3)};
    static Button Btn(string s,Action click,bool primary=false)=>UiComponents.Button(s,(_,_)=>click(),primary?UiButtonRole.Primary:UiButtonRole.Neutral);
    static void Open(string path)=>Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
    public StaticWorkspace(Func<string?> resolve)
    {
        folder=resolve;
        Dock=DockStyle.Fill;
        Controls.Add(home);Controls.Add(editor);
        var cards=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=3,Padding=new Padding(0,8,0,12)};
        foreach(var item in new[]{("AIR","航空磁力仪","光泵 TXT 或标准 CSV","机载静态噪声"),("GROUND","地面日变站","19T Base 或标准 CSV","地面静态噪声"),("PAIR","静态一致性","光泵与 19T 双源配对","一致性对比")})
        {
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
            var body=Bar();body.FlowDirection=FlowDirection.TopDown;
            body.Controls.Add(Caption(item.Item3));
            body.Controls.Add(Btn(item.Item4,()=>Guard(()=>EnterTrial(item.Item1)),true));
            var card=UiComponents.WorkspaceSection(item.Item2,body,independentCard:true);
            DropFiles(card,files=>{EnterTrial(item.Item1);LoadFile(files[0],false);if(Pair&&files.Length>1)LoadFile(files[1],true);});
            cards.Controls.Add(card);
        }
        var actions=Bar();
        actions.Controls.AddRange([Caption("当前工区试验记录"),Btn("查看结果",()=>Guard(()=>Open(Path.Combine(Path.GetDirectoryName(Selected())!,"静态试验.xlsx")))),
            Btn("重新载入",()=>Guard(Restore)),Btn("打开成果目录",()=>Guard(()=>Open(Path.GetDirectoryName(Selected())!))),Btn("刷新",RefreshHistory)]);
        home.Controls.Add(history);home.Controls.Add(status);status.Dock=DockStyle.Bottom;home.Controls.Add(actions);home.Controls.Add(cards);
        var toolbar=Bar();
        reviewButton=Btn("人工排除",()=>Guard(EditExclusions));
        save=Btn("保存到工区",()=>Guard(()=>Save(false)));
        export=Btn("导出成果…",()=>Guard(()=>Save(true)));
        toolbar.Controls.AddRange([Btn("返回试验记录",RefreshHistory),Btn("计算",()=>Guard(Calculate),true),save,export,
            reviewButton,Btn("全时段",()=>Guard(ResetRange)),Btn("恢复视图",()=>{raw.Reset();detail.Reset();})]);
        editor.Controls.Add(toolbar);
        raw.Peer=detail;detail.Peer=raw;
        raw.Selected=(s,e)=>{start.Text=Fmt(s);end.Text=Fmt(e);};
        foreach(var c in new Control[]{start,end,interval,name,conditions}) c.TextChanged+=(_,_)=>InvalidateRun();
        dateFix.TextChanged+=(_,_)=>{candidate.Text="";ResetReviewForClock();};
        correction.ValueChanged+=(_,_)=>ResetReviewForClock();
        void ResetReviewForClock()
        {
            bool cleared=exclusions.Length>0;
            SetExclusions([]);
            InvalidateRun();
            if(Pair && b!=null)summary.Text=cleared?"校时已改，原排除时段已清空，请重新核对 UTC。":"校时已改，请点全时段或核对 UTC。";
        }
        acceptFit.CheckedChanged+=(_,_)=>InvalidateRun();
        interval.ValueChanged+=(_,_)=>InvalidateRun();
        zoneA.SelectedIndexChanged+=(_,_)=>{a=null;candidate.Text="";acceptFit.Checked=false;acceptFit.Visible=false;fileA.Clear();InvalidateRun();};
        zoneB.SelectedIndexChanged+=(_,_)=>{b=null;candidate.Text="";fileB.Clear();InvalidateRun();};
        VisibleChanged+=(_,_)=>{if(Visible) Guard(()=>{if(kind=="" || context!=(folder()??"")) RefreshHistory();});};
        RefreshHistory();
    }
    void DropFiles(Control c,Action<string[]> accept)
    {
        c.AllowDrop=true;
        c.DragEnter+=(_,e)=>{if(e.Data?.GetDataPresent(DataFormats.FileDrop)==true)e.Effect=DragDropEffects.Copy;};
        c.DragDrop+=(_,e)=>{if(e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length>0)Guard(()=>accept(files));};
    }
    void Guard(Action work)
    {
        try{UseWaitCursor=true;work();}
        catch(Exception ex){MessageBox.Show(this,ex.Message,"静态试验",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        finally{UseWaitCursor=false;}
    }
    string Selected()
    {
        if(context!=(folder()??"")){RefreshHistory();throw new InvalidOperationException("工区变化，请重新选择。");}
        var path=history.CurrentRow?.Tag as string??throw new InvalidOperationException("请先选中一项试验。");
        StaticBatch.Open(path);
        return path;
    }
    internal void WorkareaChanged()
    {
        if (IsDisposed || context == (folder() ?? "")) return;
        a = b = null;
        InvalidateRun();
        RefreshHistory();
    }
    void RefreshHistory()
    {
        kind="";editor.Hide();home.Show();history.Rows.Clear();
        if(history.Columns.Count==0)foreach(string h in new[]{"试验名称","开始 UTC","仪器组","时长 s","Sn / 极差 nT","有效点","状态"})history.Columns.Add(h,h);
        Guard(()=>{
            var dir=folder();context=dir??"";
            status.Text=dir==null?"未选择工区，可独立计算并导出。":"报告编写 → 基础成果报告 → 引用资料 → 引用工区静态试验。";
            foreach(var (file,x) in StaticBatch.History(dir))
            {
                if(x==null){status.Text="存在无法读取的试验记录，请核对目录。";continue;}
                int n=history.Rows.Add(x.Name,x.Start.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"),x.Kind=="PAIR"?"光泵与 19T":x.Kind=="AIR"?"机载":"地面",
                    (x.End-x.Start).TotalSeconds,(x.Noise??x.Range)?.ToString("G7")??"—",x.Matches,x.Review is {} rev?$"参考 · 排除{rev.Intervals.Length}段":"参考值");
                history.Rows[n].Tag=file;
            }
        });
    }
    void Restore()
    {
        var x=StaticBatch.Open(Selected());EnterTrial(x.Kind);zoneA.SelectedIndex=x.Offset/8;zoneB.SelectedIndex=x.BaseOffset/8;
        LoadFile(x.Source,false);if(x.Base!=null)LoadFile(x.Base,true);
        if(x.Kind=="PAIR" && x.Comparison==null){
            start.Text=Fmt(x.Start);end.Text=Fmt(x.End);
            summary.Text="历史批次保留原表。点击计算将使用新版双方法，另存新批次。";
            return;
        }
        if(x.Comparison is {} opts && b!=null){
            if(opts.Days!=0)dateFix.Text=b.Rows[0].Time.ToOffset(TimeSpan.FromHours(b.Offset)).AddDays(opts.Days).ToString("yyyy-MM-dd");
            correction.Value=opts.Seconds;acceptFit.Checked=opts.Fitted;
        }
        SetExclusions(x.Review?.Intervals.Select(i=>i.Interval).ToArray()??[]);
        name.Text=x.Name;conditions.Text=x.Conditions;start.Text=Fmt(x.Start);end.Text=Fmt(x.End);interval.Value=x.Step/1e7m;
        Calculate();
    }
    TableLayoutPanel? layout;
    void EnterTrial(string type)
    {
        kind=type;context=folder()??"";
        SetExclusions([]);
        a=b=null;dateFix.Clear();correction.Value=0;candidate.Text="";acceptFit.Checked=false;acceptFit.Visible=false;interval.Enabled=!Pair;fileA.Clear();fileB.Clear();zoneA.SelectedIndex=zoneB.SelectedIndex=0;
        name.Text=Pair?"开工一致性":kind=="AIR"?"航空磁力仪静态噪声":"地面站静态噪声";
        conditions.Clear();start.Clear();end.Clear();interval.Value=Pair?5:.5m;
        info.Text="按采集时区导入。";summary.Text="请导入观测文件。";
        var old=layout;
        layout=new(){Dock=DockStyle.Fill,ColumnCount=3,RowCount=1};
        int side=LogicalToDeviceUnits(Width>LogicalToDeviceUnits(1120)?240:210);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,side));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,side+LogicalToDeviceUnits(18)));
        FlowLayoutPanel Side(int col)
        {
            var flow=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,WrapContents=false,FlowDirection=FlowDirection.TopDown,
                BackColor=Color.White,Padding=new Padding(6)};
            layout.Controls.Add(flow,col,0);return flow;
        }
        void Add(FlowLayoutPanel sidePanel,params Control[] children)
        {
            foreach(var c in children){c.Width=sidePanel==layout.GetControlFromPosition(0,0)?side-LogicalToDeviceUnits(35):side-LogicalToDeviceUnits(20);
                if(c is Label)c.MaximumSize=new Size(c.Width,0);sidePanel.Controls.Add(c);}
        }
        var left=Side(0);var right=Side(2);
        Add(left,Caption(kind=="GROUND"?"地面站 · 采集时区":"光泵 · 采集时区"),zoneA,Btn(kind=="GROUND"?"导入 19T…":"导入光泵…",()=>Choose(false)),fileA);
        if(Pair)Add(left,Caption("地面站 · 采集时区"),zoneB,Btn("导入 19T…",()=>Choose(true)),fileB);
        if(Pair)Add(left,Caption("19T 首日修正（采集日期）"),dateFix,Caption("时间补偿（秒，可为负）"),correction,
            Btn("估计时间补偿",()=>Guard(Suggest)),candidate,Btn("恢复原始时间",()=>Guard(()=>{dateFix.Clear();correction.Value=0;ResetRange();})),acceptFit);
        Add(left,info,Caption("试验名称"),name,Caption("设备与运行条件"),conditions);
        DropFiles(left,files=>LoadFile(files[0],Pair&&a!=null));
        Add(right,Caption("开始 UTC"),start,Caption("结束 UTC"),end,Caption(Pair?"19T 原生周期（秒）":"计算间隔（秒）"),interval,
            Btn("原始间隔",()=>Guard(()=>interval.Value=((Pair?b:a)??throw new InvalidOperationException("请先导入。")).Step/1e7m)),
            Caption(Pair?"光泵减 19T · 参考值（nT）":"SD(D4/16) · 仅供复核"),summary,
            Caption("框选原始曲线设置时段。滚轮同步缩放，双击曲线还原，双击明细定位。"));
        var center=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=3,ColumnCount=1};
        foreach(int p in new[]{40,30,30})center.RowStyles.Add(new RowStyle(SizeType.Percent,p));
        center.Controls.Add(raw,0,0);center.Controls.Add(detail,0,1);center.Controls.Add(tables,0,2);
        layout.Controls.Add(center,1,0);
        // Detach reusable controls before disposing a previous layout.
        foreach(var c in new Control[]{zoneB,fileB,dateFix,correction,candidate,acceptFit})if(!Pair)c.Parent=null;
        old?.Dispose();editor.Controls.Add(layout);layout.BringToFront();
        home.Hide();editor.Show();InvalidateRun();
    }
    void Choose(bool second)
    {
        using var f=new OpenFileDialog{Filter="磁测数据|*.txt;*.csv;*.b;*.dat|所有文件|*.*"};
        if(f.ShowDialog(this)==DialogResult.OK)Guard(()=>LoadFile(f.FileName,second));
    }
    void LoadFile(string path,bool second)
    {
        var src=TrialSource.Load(path,second||kind=="GROUND",(second?zoneB:zoneA).SelectedIndex*8,Pair&&!second);
        candidate.Text="";
        SetExclusions([]);
        if(second){dateFix.Clear();correction.Value=0;}
        else {acceptFit.Checked=false;acceptFit.Visible=src.Fitted;}
        if(second){b=src;fileB.Text=Path.GetFileName(path);}else{a=src;fileA.Text=Path.GetFileName(path);}
        interval.Value=Pair ? Math.Clamp(b?.Step/1e7m??5m,interval.Minimum,interval.Maximum) : src.Recovered ? .128m : .5m;
        InvalidateRun();ResetRange();
    }
    static string Fmt(DateTimeOffset t)=>t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF",CultureInfo.InvariantCulture);
    static DateTimeOffset Parse(string t)=>DateTimeOffset.Parse(t,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal);
    void ResetRange()
    {
        if(a==null)return;
        InvalidateRun();
        var s=a.Rows[0].Time;var e=a.Rows[^1].Time;
        if(b!=null){if(Adjust(b.Rows[0])>s)s=Adjust(b.Rows[0]);if(Adjust(b.Rows[^1])<e)e=Adjust(b.Rows[^1]);}
        if(a.Recovered)
        {
            s=a.Rows.First(r=>r.Estimate.HasValue).Effective;
            e=a.Rows.Last(r=>r.Estimate.HasValue).Effective;
            if(b!=null)
            {
                var first=b.Rows.FirstOrDefault(r=>Adjust(r)>=s);
                s=first==null?e:Adjust(first);
                if(Adjust(b.Rows[^1])<e)e=Adjust(b.Rows[^1]);
            }
        }
        start.Text=Fmt(s);end.Text=Fmt(e);
        info.Text=$"{a.Rows.Length:N0} 点 · {a.Seconds:G7} s"+(b==null?"":$"\n19T {b.Rows.Length:N0} 点 · {b.Seconds:G7} s");
        if(a.Recovered)info.Text+="\n"+a.Clock+"\n全文件未恢复 "+a.Rows.Count(r=>!r.Estimate.HasValue)+" 点"+(Pair?"\n最近点 ≤68 ms":"\n仅原生间隔参考");
        if(a.Fitted)info.Text+="\n异常时标按连续记录推算，须核实有无丢点。";
        if(b!=null)info.Text+=$"\n19T 原始 UTC {b.Rows[0].Time:yyyy-MM-dd HH:mm:ss}";
        raw.Set(Pair?"光泵 / 19T · 双轴 nT":"原始磁场 · nT",a.Rows,b?.Rows.Select(r=>r with{Time=Adjust(r)}).ToArray());
        summary.Text=e<=s?"无共同时间，请检查时区。":"核对时段后计算。";
    }
    void InvalidateRun()
    {
        result=null;save.Enabled=export.Enabled=false;
        while(tables.TabPages.Count>0)tables.TabPages[0].Dispose();
        detail.Set("等待计算",[]);
        if(a==null){raw.Set("请选择原始观测数据",[]);info.Text="请选择数据。";}
        else if(Pair&&b==null)raw.Set("等待地面站数据",a.Rows);
        summary.Text="待计算";
    }

    void Calculate()
    {
        InvalidateRun();
        if(a==null || Pair&&b==null)throw new InvalidOperationException("请先导入所需数据。");
        var s=Parse(start.Text);var e=Parse(end.Text);long step=(long)(interval.Value*10000000);
        if(Pair && b!=null)step=b.Step;
        if(a.Fitted&&!acceptFit.Checked)throw new InvalidDataException("异常整秒序列，请先确认采用 128 ms 拟合时标。");
        if(s<(a.Fitted?a.Rows.First(r=>r.Estimate!=null).Effective:a.Rows[0].Time)||e>(a.Fitted?a.Rows.Last(r=>r.Estimate!=null).Effective:a.Rows[^1].Effective)||b!=null&&(s<Adjust(b.Rows[0])||e>Adjust(b.Rows[^1])))
            throw new InvalidDataException("超出共同观测时段。");
        var source=a.Rows.Where(x=>(!a.Fitted || x.Estimate.HasValue) && x.Effective>=s&&x.Effective<=e).ToArray();
        var run=TrialReview.Compute(a,Pair?b:null,s,e,step,Pair?Days:0,(int)correction.Value,exclusions);
        if(exclusions.Length>0)source=TrialReview.Apply(a with {Rows=source},exclusions).Rows;
        var peaks=kind=="GROUND"?Array.Empty<TrialPeak>():TrialPeak.Inspect(source,a.Step,b?.Seconds);
        run=run with { Peaks=peaks };
        var p=run.Picks;
        raw.Set(Pair?"光泵（青） / 19T（橙） · nT":"原始磁场 · nT",source,run.Details.Select(x=>x.Station with{Time=Adjust(x.Station)}).ToArray());
        int previous=-1,part=0;
        TrialRow WindowPoint(TrialWindow w)
        {
            if(w.First!=previous+1)part++;
            previous=w.First;
            var row=p[w.First+2].Row;
            return row with {Mag=w.D4/16,Segment=$"{part}/{row.Segment}"};
        }
        detail.Set(Pair?"光泵 − 19T · nT":"四阶差分 / 16 · nT",Pair?p.Select(x=>x.Row with{Mag=x.Value}).ToArray():
            run.Windows.Select(WindowPoint).ToArray());
        var value=run.Noise??run.Range;
        summary.Text=$"有效点 {p.Count(x=>x.Value!=null)} / {run.TargetCount??(e-s).Ticks/step+1}\n窗口 {run.Windows.Length} · 中断 {run.Breaks}\n"+
            (value==null?"无有效统计，请检查间隔或时段。":$"{(Pair?"差值极差":"Sn")} {value:G7} nT\n仅供复核");
        if(run.Comparison is {} pair)
        {
            string Stats(string title,PairStats z)=>$"{title}  {z.Count}/{run.TargetCount}\n平均差 {z.Mean:F4}\n极差 {z.Range:F4} · SD {z.Sd:F4}\n局部偏离 {z.Alerts} 点";
            summary.Text=Stats("最近点",pair.Nearest)+"\n\n"+Stats("1 s 居中",pair.Centered)+"\n±30 s 中位数偏离 >0.3 nT\n双击异常行定位";
            TrialRow[] Curve(bool mean)=>run.Details.Select(x=>x.Station with{Time=Adjust(x.Station),Mag=mean?x.AverageDelta:x.Delta}).ToArray();
            detail.Set("光泵 − 19T · 最近点（青） / 1 s 居中（橙） · nT",Curve(false),Curve(true),true);
        }
        if(a.Recovered && !Pair && step!=a.Step)summary.Text="仅支持 0.128 s 原生参考值。0.5 s 等效方法待核实。";
        if(peaks.Any(h=>h.Hits*2>=h.Windows))summary.Text+="\n周期峰突出 · 见周期检查";
        void Table(string title,string[] cols,int count,Func<int,object?[]> get)
        {
            var g=Grid();g.VirtualMode=true;
            if(Pair && cols.Length>5)g.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None;
            foreach(var h in cols)g.Columns.Add(h,h);
            if(Pair && cols.Length>5)foreach(DataGridViewColumn c in g.Columns)
                c.Width=LogicalToDeviceUnits(c.Index==0?132:c.Index==10?212:92);
            g.CellValueNeeded+=(_,e)=>e.Value=get(e.RowIndex)[e.ColumnIndex];
            g.RowCount=count;var t=new TabPage(title);t.Controls.Add(g);tables.TabPages.Add(t);
        }
        string Stamp(DateTimeOffset time)=>time.ToString(s.Date==e.Date?"HH:mm:ss.fff":"MM-dd HH:mm:ss.fff");
        if(Pair){
            var pairs=run.Details;
            Table("配对明细",["19T 校正 UTC","光泵行","19T 行","最近点差","1 s 平均差","时差 ms","点数","首行","末行","SQ","原始19T UTC"],pairs.Length,i=>{
                var d=pairs[i];return [Stamp(Adjust(d.Station)),d.Air?.Line,d.Station.Line,d.Delta?.ToString("F4"),d.AverageDelta?.ToString("F4"),
                    (d.Air?.Effective-Adjust(d.Station))?.TotalMilliseconds,d.Count,d.First,d.Last,d.Station.Sq,Fmt(d.Station.Time)];});
            var events=pairs.Where(d=>d.Reason!="").ToArray();
            Table("异常记录",["UTC","光泵行","19T 行","原因"],events.Length,i=>[Stamp(Adjust(events[i].Station)),events[i].Air?.Line,events[i].Station.Line,events[i].Reason]);
            ((DataGridView)tables.TabPages[1].Controls[0]).CellDoubleClick+=(_,ev)=>{
                if(ev.RowIndex<0)return;
                var time=Adjust(events[ev.RowIndex].Station);raw.Locate(time);};
        }
        else Table("抽点明细",["格号","目标 UTC",a.Recovered?"推算 UTC":"实际 UTC","原始行","配对行","数值 nT"],p.Length,i=>
            [p[i].Bin,Stamp(p[i].Target),Stamp(p[i].Row.Effective),p[i].Row.Line,p[i].Other?.Line,p[i].Value?.ToString("G9")]);
        if(run.Review is {} audit)
        {
            summary.Text+=$"\n人工排除 {audit.Intervals.Length} 段 · 原有效 {audit.BeforeMatches} 点";
            Table("人工排除",["开始 UTC","截止 UTC","原因","主序列","配对地面"],audit.Intervals.Length,i=>{
                var row=audit.Intervals[i];
                return [Fmt(row.Interval.StartUtc),Fmt(row.Interval.EndUtc),row.Interval.Reason,row.Primary,row.Ground];});
        }
        var mainTable=(DataGridView)tables.TabPages[0].Controls[0];
        mainTable.CellDoubleClick+=(_,ev)=>{
            if(ev.RowIndex<0)return;
            raw.Locate(Pair ? Adjust(run.Details[ev.RowIndex].Station) : p[ev.RowIndex].Row.Effective);
        };
        raw.Reset();
        var trace=a.Fitted?a.Rows:source;
        if(a.Recovered)Table("时标回查",["原始行","原始时标","推算 UTC","偏移 ms"],trace.Length,i=>
            [trace[i].Line,trace[i].RawStamp??Stamp(trace[i].Time),trace[i].Estimate is {} stamp?Stamp(stamp):"未恢复",trace[i].Time==DateTimeOffset.MinValue?null:(trace[i].Estimate-trace[i].Time)?.TotalMilliseconds]);
        if(peaks.Length>0)Table("周期检查",["160秒窗","频率 Hz","超4倍窗","总窗","幅值中位 nT","背景倍数中位"],peaks.Length,i=>
            [peaks[i].Name,peaks[i].Frequency.ToString("G6"),peaks[i].Hits,peaks[i].Windows,peaks[i].MedianAmplitude.ToString("G5"),peaks[i].MedianRatio.ToString("G4")]);
        if(!Pair)Table("差分明细",["起始行","末行","D4","D4/16"],run.Windows.Length,i=>{
            var w=run.Windows[i];return [p[w.First].Row.Line,p[w.First+4].Row.Line,w.D4,w.D4/16];});
        if(!Pair && !a.Recovered && step%a.Step==0 && step/a.Step is >1 and <=16 && source.Length>0)
        {
            var phases=new List<object?[]>();
            for(long shift=0;shift<step && s.AddTicks(shift)<e;shift+=a.Step)
            {
                var sample=shift==0?run:StaticSurvey.Compute(source,s.AddTicks(shift),e,step);
                phases.Add([shift/1e7,sample.Windows.Length,sample.Noise,shift==0?"选定起点":"仅作比较"]);
            }
            Table("相位检查",["起点偏移 s","窗口","Sn (nT)","用途"],phases.Count,i=>phases[i]);
        }
        var bad=p.Where((x,i)=>x.Value==null||x.Bin!=(i==0?0:p[i-1].Bin+1)).ToArray();
        if(!Pair)Table("异常记录",["格号","原始行","原因"],bad.Length,i=>[bad[i].Bin,bad[i].Row.Line,bad[i].Value==null?"缺值或未匹配":"前方缺格"]);
        result=run;export.Enabled=value!=null;save.Enabled=export.Enabled&&context!="";
    }
    void Save(bool external)
    {
        if(result==null||context!=(folder()??""))throw new InvalidOperationException("请在当前工区重新验算。");
        if(string.IsNullOrWhiteSpace(name.Text)||string.IsNullOrWhiteSpace(conditions.Text))throw new InvalidOperationException("请填写试验名称和运行条件。");
        string dir=context;
        if(external){using var dlg=new FolderBrowserDialog();if(dlg.ShowDialog(this)!=DialogResult.OK)return;dir=dlg.SelectedPath;}
        if(dir.Length==0)throw new InvalidOperationException("请选择工区。");
        var file=StaticBatch.Save(dir,kind,name.Text,conditions.Text,Parse(start.Text),Parse(end.Text),Pair?b!.Step:(long)(interval.Value*1e7m),
            a!,b,result,raw.Png(),detail.Png());
        if(external)Open(Path.GetDirectoryName(file)!);else RefreshHistory();
    }
}

internal sealed class TrialPlot:Control
{
    TrialRow[] rows=[],other=[];
    string title="";
    int lo,hi,drag=-1;
    readonly ToolTip hint=new();
    protected override void Dispose(bool disposing){if(disposing)hint.Dispose();base.Dispose(disposing);}
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(hi<=lo)return;
        var r=rows[At(e.X)];
        if(View is {} v && (r.Time<v.Start||r.Time>v.End)){hint.SetToolTip(this,"");return;}
        hint.SetToolTip(this,$"{r.Time:HH:mm:ss.fffffff} UTC{(r.Estimate!=null?"（推算）":"")} · 行 {r.Line} · {r.Mag:G9} nT");
    }
    public Action<DateTimeOffset,DateTimeOffset>? Selected;
    internal TrialPlot? Peer;
    internal (DateTimeOffset Start,DateTimeOffset End)? View {get;private set;}
    void Window(DateTimeOffset start,DateTimeOffset end)
    {
        if(end<=start)return;
        View=(start,end);
        Invalidate();
        if(Peer is {IsDisposed:false} p && p.rows.Length>0)
        {
            p.View=View;
            p.Invalidate();
        }
    }
    public TrialPlot(){Dock=DockStyle.Fill;DoubleBuffered=true;BackColor=Color.White;Cursor=Cursors.Cross;}
    bool shared;
    public void Locate(DateTimeOffset t){
        if(rows.Length<2)return;
        var left=t.AddSeconds(-30);
        var right=t.AddSeconds(30);
        Window(left<rows[0].Time?rows[0].Time:left,right>rows[^1].Time?rows[^1].Time:right);
    }
    public void Set(string text,TrialRow[] data,TrialRow[]? second=null,bool common=false){title=text;shared=common;
        rows=data.Length>0 && data[0].Coarse ? data.Where(r=>r.Estimate!=null).Select(r=>r with {Time=r.Effective}).ToArray() : data;
        other=second??[];lo=0;hi=rows.Length-1;drag=-1;View=null;Invalidate();}
    public void Reset()
    {
        var master=Selected!=null?this:Peer??this;
        if(master.rows.Length>1) Window(master.rows[0].Time,master.rows[^1].Time);
    }
    int Inset(int width)=>Math.Min(width/4,Math.Max(78,TextRenderer.MeasureText("-00000.00",Font).Width+4));
    double Fraction(int x)
    {
        int margin=Inset(Width);
        return Math.Clamp((double)(x-margin)/Math.Max(1,Width-2*margin),0,1);
    }
    int At(int x)
    {
        double fraction=Fraction(x);
        var (first,last)=View??(rows[lo].Time,rows[hi].Time);
        var time=first.AddTicks((long)((last-first).Ticks*fraction));
        int l=lo,r=hi;
        while(l<r){int mid=(l+r)/2;if(rows[mid].Time<time)l=mid+1;else r=mid;}
        return l>lo && time-rows[l-1].Time<rows[l].Time-time?l-1:l;
    }
    protected override void OnMouseDown(MouseEventArgs e){if(hi>lo){drag=At(e.X);Focus();}}
    protected override void OnMouseUp(MouseEventArgs e){
        if(drag>=0&&hi>lo&&drag<=hi){int k=At(e.X);if(k!=drag)Selected?.Invoke(rows[Math.Min(k,drag)].Time,rows[Math.Max(k,drag)].Time);}
        drag=-1;
    }
    protected override void OnDoubleClick(EventArgs e)=>Reset();
    protected override void OnMouseWheel(MouseEventArgs e){
        if(hi<=lo)return;
        var master=Selected!=null?this:Peer??this;
        if(master.rows.Length<2)return;
        var first=master.rows[0].Time;var last=master.rows[^1].Time;
        var (left,right)=View??(first,last);
        long duration=(last-first).Ticks;
        if(duration<=0)return;
        long width=(right-left).Ticks;
        long minimum=Math.Min(duration,Math.Max(1,(long)(6.0*duration/(master.rows.Length-1))));
        long next=Math.Clamp(e.Delta>0?width/2:width*2,minimum,duration);
        double fraction=Fraction(e.X);
        long offset=Math.Clamp((left-first).Ticks+(long)((width-next)*fraction),0,duration-next);
        Window(first.AddTicks(offset),first.AddTicks(offset+next));
    }
    public byte[] Png(){
        using var bmp=new Bitmap(1600,520);using var g=Graphics.FromImage(bmp);
        Draw(g,1600,520,0,rows.Length-1);using var ms=new MemoryStream();bmp.Save(ms,System.Drawing.Imaging.ImageFormat.Png);return ms.ToArray();
    }
    protected override void OnPaint(PaintEventArgs e)=>Draw(e.Graphics,Width,Height,lo,hi,View);
    void Draw(Graphics g,int w,int h,int i,int j,(DateTimeOffset Start,DateTimeOffset End)? view=null)
    {
        g.Clear(Color.White);g.DrawString(title,Font,Brushes.DarkSlateGray,8,3);
        if(j<i||w<190||h<85)return;
        var (t,end)=view??(rows[i].Time,rows[j].Time);if(end<=t)return;
        int inset=Inset(w);
        int textHeight=(int)Math.Ceiling(Font.GetHeight(g));
        int top=textHeight+10,bottom=h-textHeight-12;
        if(bottom<=top)return;
        string fmt=(end-t).TotalSeconds<15?"HH:mm:ss.fff":"HH:mm:ss";
        string right=end.UtcDateTime.ToString((t.UtcDateTime.Date==end.UtcDateTime.Date?"":"MM-dd ")+fmt)+" UTC";
        string left=t.UtcDateTime.ToString("MM-dd "+fmt);
        float rightX=w-g.MeasureString(right,Font).Width-5;
        if(g.MeasureString(left,Font).Width+10>rightX)left=t.UtcDateTime.ToString(fmt);
        if(g.MeasureString(left,Font).Width+10<=rightX)g.DrawString(left,Font,Brushes.DimGray,5,h-textHeight-4);
        g.DrawString(right,Font,Brushes.DimGray,rightX,h-textHeight-4);
        for(int k=0;k<5;k++)g.DrawLine(Pens.Gainsboro,inset,top+k*(bottom-top)/4,w-inset,top+k*(bottom-top)/4);
        void Series(TrialRow[] data,Color color,int x)
        {
            var pts=data.Where(r=>r.Time>=t&&r.Time<=end&&r.Mag.HasValue).ToArray();
            if(pts.Length==0)return;
            var scale=shared?rows.Concat(other).Where(r=>r.Time>=t&&r.Time<=end&&r.Mag.HasValue).ToArray():pts;
            double min=scale.Min(r=>r.Mag!.Value),max=scale.Max(r=>r.Mag!.Value);
            using var brush=new SolidBrush(color);using var pen=new Pen(color,1.4f);
            void Tick(double value,int y)
            {
                string label=value.ToString("G7");
                if(g.MeasureString(label,Font).Width>inset)label=value.ToString("G5");
                g.DrawString(label,Font,brush,x==0?1:w-g.MeasureString(label,Font).Width-1,y);
            }
            Tick(max,top);
            if(bottom-top>2*textHeight)Tick(min,bottom-textHeight);
            var line = new List<PointF>();
            void Flush()
            {
                if(line.Count>1)g.DrawLines(pen,line.ToArray());
                if(line.Count==1)g.FillEllipse(brush,line[0].X-2,line[0].Y-2,4,4);
                line.Clear();
            }
            TrialRow? prior=null;
            foreach(var r in data)
            {
                if(r.Time<t || r.Time>end)continue;
                if(!r.Mag.HasValue){Flush();prior=null;continue;}
                if(prior!=null && (r.Segment!=prior.Segment || r.Time<prior.Time))Flush();
                line.Add(new PointF(inset+(w-2*inset)*(float)((r.Time-t).TotalSeconds/(end-t).TotalSeconds),
                    top+(bottom-top)*(max==min?.5f:(float)((max-r.Mag.Value)/(max-min)))));
                prior=r;
            }
            Flush();
        }
        Series(rows,Color.Teal,0);Series(other,Color.Chocolate,1);
    }
}
