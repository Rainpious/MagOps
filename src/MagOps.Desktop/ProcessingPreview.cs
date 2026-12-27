using System.Drawing.Drawing2D;

namespace MagOps.Desktop;

internal sealed class ProcessingPreview : Form
{
    static readonly Color Ink = Color.FromArgb(27,49,70), Muted = Color.FromArgb(83,105,125),
        Accent = Color.FromArgb(0,104,128), Tint = Color.FromArgb(221,242,244),
        Pale = Color.FromArgb(240,245,249), Border = Color.FromArgb(210,222,230);
    static readonly string[][] Groups = [
        ["测点清理","无效值屏蔽","低位移清理","尖峰修复","高程异常检查"],
        ["测线改正","方向改正","常量改正","阶跃修复","邻线直接调平","区块拼接","微调平"],
        ["网格计算","最小曲率网格化","汉宁滤波","面积开闭","网格裁切"],
        ["地球物理变换","化极","化赤","上延","一阶垂向导数","二阶垂向导数"]
    ];
    const string Grid = "最小曲率网格化";
    sealed class Stage(string name)
    {
        public readonly string Name = name;
        public bool Enabled = true, Done;
        public string Error = "";
        public Dictionary<string,string> Values = new();
        public Stage Copy() => new(Name){Enabled=Enabled, Done=Done, Values=new(Values)};
    }
    readonly List<Stage> steps = [];
    readonly List<List<Stage>> plans = [];
    readonly ComboBox plan = new(), source = new();
    readonly ListBox flow = new();
    readonly Panel inspector = new();
    readonly Label notice = new(), total = new();
    readonly List<Button> modes = [];
    readonly Panel chart = new Canvas();
    readonly Bitmap[] images = new Bitmap[5];
    readonly Stack<List<Stage>> undo = new();
    int view=1, selected;
    bool busy;
    double layoutScale;
    readonly Dictionary<int,List<Stage>> drafts = new();
    int loaded=-1;
    readonly Dictionary<(int,bool),Font> fonts = new();
    sealed class Canvas : Panel { public Canvas(){DoubleBuffered=true;ResizeRedraw=true;} }
    int U(int v) => (int)Math.Round(v*layoutScale);
    Font Face(int px=14,bool bold=false)
    {
        if(!fonts.TryGetValue((px,bold),out var f))
            fonts[(px,bold)]=f=new Font("Microsoft YaHei UI",(float)(px*.75*layoutScale*96/DeviceDpi),bold?FontStyle.Bold:FontStyle.Regular);
        return f;
    }
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if(disposing){foreach(var b in images)b?.Dispose(); foreach(var f in fonts.Values)f.Dispose();}
    }
    T Put<T>(Control parent,T child,int x,int y,int w,int h,AnchorStyles anchor=AnchorStyles.Top|AnchorStyles.Left) where T:Control
    {
        child.Tag=new Rectangle(x,y,w,h);
        child.SetBounds(U(x),U(y),U(w),U(h)); child.Anchor=anchor;
        parent.Controls.Add(child);return child;
    }
    Label LabelAt(Control p,string s,int x,int y,int w,int h,int size=14,bool bold=false,Color? color=null)
        => Put(p,new Label{Text=s,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,Font=Face(size,bold),ForeColor=color??Ink},x,y,w,h);
    Button Btn(Control p,string s,int x,int y,int w,Action click,bool primary=false,int h=32)
    {
        var b=Put(p,new Button{Text=s,FlatStyle=FlatStyle.Flat,Font=Face(13,true),Cursor=Cursors.Hand,
            BackColor=primary?Accent:Color.White,ForeColor=primary?Color.White:Ink,Padding=Padding.Empty},x,y,w,h);
        b.FlatAppearance.BorderColor=primary?Accent:Border;
        b.Click+=(_,_)=>click(); return b;
    }
    ComboBox Pick(Control p,ComboBox b,string[] items,int x,int y,int w)
    {
        b.DropDownStyle=ComboBoxStyle.DropDownList;b.Font=Face(14); b.Items.AddRange(items);
        b.SelectedIndex=0;return Put(p,b,x,y,w,30);
    }
    const AnchorStyles Stretch=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Top;
    const AnchorStyles LowerLeft=AnchorStyles.Bottom|AnchorStyles.Left;
    const AnchorStyles All=Stretch|AnchorStyles.Bottom;
    const AnchorStyles RightTop=AnchorStyles.Right|AnchorStyles.Top;
    void Say(string s)=>notice.Text="  "+s;

    internal ProcessingPreview()
    {
        Text="数据处理与成图   ·   MagOps 界面预览";
        StartPosition=FormStartPosition.CenterScreen; AutoScaleMode=AutoScaleMode.None;
        var available=Screen.FromPoint(Cursor.Position).WorkingArea;
        layoutScale=Math.Clamp(Math.Min(available.Width/1080d,(available.Height-54)/785d),1,DeviceDpi/96d);
        Font=Face(); BackColor=Color.FromArgb(229,236,242);ForeColor=Ink;
        ClientSize=new Size(U(1240),U(848));
        MinimumSize=new Size(U(850),U(560));
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        if(Width>area.Width||Height>area.Height)WindowState=FormWindowState.Maximized;
        var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true};Controls.Add(scroll);
        var page=Put(scroll,new Panel(),0,0,1240,848);
        var head=Put(page,new Panel{BackColor=Ink},0,0,1240,58,Stretch);
        LabelAt(head,"数据处理与成图",20,0,184,58,21,true,Color.White);
        LabelAt(head,"界面样板   /   模拟数据",208,0,190,58,14,false,Color.FromArgb(130,222,224));
        LabelAt(head,"仅本窗口有效   ·   不读写项目，不调用 Oasis",798,0,424,58,14,false,Color.White).Anchor=RightTop;
        var bar=Put(page,new Panel{BackColor=Color.White},0,58,1240,56,Stretch);
        LabelAt(bar,"输入",18,0,44,56,14,true);
        Pick(bar,source,["北区  ·  日改分线 CSV","南区  ·  磁异常 CSV","示例  ·  磁异常 GRD"],64,14,194);
        LabelAt(bar,"方案",278,0,44,56,14,true);
        plans.AddRange([Make("无效值屏蔽","方向改正","邻线直接调平","微调平",Grid,"汉宁滤波","化极","上延","一阶垂向导数"),
            Make("微调平",Grid,"汉宁滤波","化赤","上延"),Make(Grid),Make("汉宁滤波","化极","上延")]);
        Pick(bar,plan,["历史数据清洗","低纬度成图","快速成图","网格处理"],324,14,163);
        Btn(bar,"复制方案",498,12,88,ClonePlan);
        Btn(bar,"撤销",596,12,62,Undo);
        Btn(bar,"执行至选中",900,12,110,()=>Run(selected)).Anchor=RightTop;
        Btn(bar,"全部运行",1020,12,96,()=>Run(steps.Count-1),true).Anchor=RightTop;
        Btn(bar,"导出…",1126,12,94,Export).Anchor=RightTop;

        var left=Put(page,new Panel{BackColor=Color.White},12,126,236,678,AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Bottom);
        LabelAt(left,"处理流程",12,7,105,36,16,true);
        Btn(left,"＋ 添加步骤",119,10,105,ChooseTool,true);
        total.TextAlign=ContentAlignment.MiddleLeft;total.ForeColor=Muted;total.Font=Face(12);
        Put(left,total,10,48,222,28);
        flow.BorderStyle=BorderStyle.None;flow.DrawMode=DrawMode.OwnerDrawFixed;
        flow.ItemHeight=U(44);flow.IntegralHeight=false;
        Put(left,flow,8,82,220,502,All);
        flow.DrawItem+=DrawRow;
        flow.SelectedIndexChanged+=(_,_)=>{if(!busy&&flow.SelectedIndex>=0){selected=flow.SelectedIndex;Inspect();}};
        flow.DoubleClick+=(_,_)=>Run(selected);
        int k=0;
        foreach(var (s,act) in new (string,Action)[]{("↑ 上移",()=>MoveStep(-1)),("↓ 下移",()=>MoveStep(1)),
            ("启停",Toggle),("复制",Duplicate),("移除",Remove),("还原",ResetPlan)})
        {
            Btn(left,s,10+74*(k%3),594+38*(k/3),68,act).Anchor=LowerLeft;k++;
        }
        inspector.BackColor=Color.White;inspector.AutoScroll=true;
        Put(page,inspector,918,126,310,678,RightTop|AnchorStyles.Bottom);
        var preview=Put(page,new Panel{BackColor=Color.White},260,126,646,678,All);
        LabelAt(preview,"成图预览",13,5,108,40,17,true);
        var focus=Btn(preview,"放大预览",544,9,88,()=>{},false,30);
        focus.Anchor=RightTop;
        bool expanded=false;
        focus.Click+=(_,_)=>{
            expanded=!expanded;
            left.Visible=inspector.Visible=!expanded;
            if(expanded){
                preview.SetBounds(U(12),U(126),page.Width-U(24),page.Height-U(170));
            }else preview.SetBounds(U(260),U(126),page.Width-U(594),page.Height-U(170));
            focus.Text=expanded?"返回编辑":"放大预览";
            Say(expanded?"预览已放大，点击返回编辑可恢复流程和参数。":"已返回三栏编辑。");
        };
        string[] tabs=["当前结果","前后对比","差值图","四方案对比","质量统计"];
        for(int i=0;i<tabs.Length;i++){int m=i;modes.Add(Btn(preview,tabs[i],12+86*i,51,82,()=>ShowMode(m),false,30));}
        Put(preview,chart,13,91,620,544,All);
        chart.Paint+=DrawChart;
        chart.Cursor=Cursors.Hand;
        chart.MouseWheel+=(_,e)=>Zoom(e.Delta>0?1.25:0.8);
        chart.MouseDown+=(_,e)=>{drag=e.Location;chart.Capture=true;};
        chart.MouseUp+=(_,_)=>{drag=null;chart.Capture=false;};
        chart.MouseMove+=(_,e)=>{
            if(drag is not Point p||!chart.Capture)return;
            cx-=(e.X-p.X)/(zoom*tile.Width);cy-=(e.Y-p.Y)/(zoom*tile.Height);drag=e.Location;Zoom(1);
        };
        chart.DoubleClick+=(_,_)=>Zoom(0);
        LabelAt(preview,"模拟图件  ·  滚轮缩放，拖动平移",13,640,239,31,12,false,Muted).Anchor=LowerLeft;
        var rb=AnchorStyles.Bottom|AnchorStyles.Right;
        Btn(preview,"−",456,640,34,()=>Zoom(.8),false,28).Anchor=rb;
        Put(preview,scale,491,640,52,28,rb);scale.TextAlign=ContentAlignment.MiddleCenter;scale.Font=Face(12);
        Btn(preview,"＋",544,640,34,()=>Zoom(1.25),false,28).Anchor=rb;
        Btn(preview,"复位",584,640,50,()=>Zoom(0),false,28).Anchor=rb;
        Zoom(0);
        Put(page,notice,12,808,1216,34,LowerLeft|AnchorStyles.Right);
        notice.ForeColor=Accent;notice.TextAlign=ContentAlignment.MiddleLeft;notice.Font=Face(13,true);
        plan.SelectedIndexChanged+=(_,_)=>{if(!busy)LoadPlan();};
        source.SelectedIndexChanged+=(_,_)=>{
            if(busy)return;
            busy=true;plan.SelectedIndex=source.SelectedIndex==2?3:source.SelectedIndex;busy=false;LoadPlan();
        };
        double maximumScale=layoutScale;
        bool layingOut=false;
        void Fit()
        {
            if(layingOut||scroll.Width<=0||scroll.Height<=0)return;
            layingOut=true;
            try
            {
                double size=Math.Min(scroll.Width/1070d,scroll.Height/674d);
                double factor=Math.Min(maximumScale,Math.Max(1,Math.Floor(size*10)/10));
                if(Math.Abs(layoutScale-factor)>.001)
                {
                    var previous=new Dictionary<Font,(int,bool)>(ReferenceEqualityComparer.Instance);
                    foreach(var pair in fonts)previous[pair.Value]=pair.Key;
                    layoutScale=factor;
                    fonts.Clear();
                    void ResizeTree(Control c)
                    {
                        if(previous.TryGetValue(c.Font,out var key))c.Font=Face(key.Item1,key.Item2);
                        if(c.Tag is Rectangle box)c.SetBounds(U(box.X),U(box.Y),U(box.Width),U(box.Height));
                        foreach(Control child in c.Controls)ResizeTree(child);
                    }
                    scroll.AutoScrollPosition=Point.Empty;
                    ResizeTree(page);
                    Font=Face();
                    foreach(var font in previous.Keys)font.Dispose();
                    flow.ItemHeight=U(44);
                    if(expanded)preview.SetBounds(U(12),U(126),U(1216),U(678));
                }
                page.Size=new Size(Math.Max(U(1050),scroll.Width-(scroll.Height<U(674)?SystemInformation.VerticalScrollBarWidth:0)),Math.Max(U(674),scroll.Height-(scroll.Width<U(1050)?SystemInformation.HorizontalScrollBarHeight:0)));
            }
            finally { layingOut=false; }
        }
        scroll.Resize+=(_,_)=>Fit();
        Fit();
        LoadPlan();ShowMode(0);
        Say("示例已载入  ·  点击「添加步骤」选择工具，选中流程步骤可调整参数。图件和统计均为模拟。");
    }
    static List<Stage> Make(params string[] names)=>names.Select(n=>new Stage(n)).ToList();
    List<Stage> Snapshot()=>steps.Select(s=>s.Copy()).ToList();
    void SaveUndo()=>undo.Push(Snapshot());
    void LoadPlan()
    {
        if(loaded>=0)drafts[loaded]=Snapshot();
        loaded=plan.SelectedIndex;
        undo.Clear();steps.Clear();steps.AddRange(drafts.GetValueOrDefault(loaded,plans[loaded]).Select(s=>s.Copy()));
        selected=steps.Count>1?1:0; RefreshSteps(0);
        Say("已载入 "+plan.Text+"  ·  输入及处理均为模拟，未保存的调整仅在当前方案内有效。");
    }
    void ClonePlan()
    {
        plans.Add(Snapshot());plan.Items.Add("方案副本 "+(plans.Count-4));plan.SelectedIndex=plans.Count-1;
        Say("已复制为 "+plan.Text+"，可用「还原」返回复制时的步骤和参数。");
    }
    void ResetPlan(){SaveUndo();steps.Clear();steps.AddRange(plans[plan.SelectedIndex].Select(s=>s.Copy()));selected=0;RefreshSteps(0);Say("已还原方案，可撤销。");}
    void Undo()
    {
        if(!undo.TryPop(out var last)){Say("当前方案没有可撤销的修改。");return;}
        steps.Clear();steps.AddRange(last);RefreshSteps(steps.Count);Say("已撤销上次修改。");
    }
    readonly Label scale=new();
    double zoom=1,cx=.5,cy=.5;
    Point? drag;
    Size tile=new(1,1);
    void Zoom(double factor)
    {
        zoom=Math.Clamp(zoom*factor,1,5);
        double a=.5/zoom;
        cx=Math.Clamp(cx,a,1-a);cy=Math.Clamp(cy,a,1-a);
        scale.Text=zoom.ToString("P0");chart.Invalidate();
    }
    void ChooseTool()
    {
        using var popup=new Form{Text="添加步骤",StartPosition=FormStartPosition.CenterParent,BackColor=Color.White,
            Font=Font,AutoScaleMode=AutoScaleMode.None,FormBorderStyle=FormBorderStyle.FixedDialog,
            ClientSize=new Size(U(566),U(605)),MaximizeBox=false,MinimizeBox=false};
        LabelAt(popup,steps.Count==0?"选择第一个处理步骤":"插入到「"+steps[selected].Name+"」之后",18,10,520,35,16,true);
        var search=Put(popup,new TextBox{PlaceholderText="搜索工具或类别"},20,55,525,30);
        var tools=Put(popup,new Panel{AutoScroll=true},16,95,536,450);
        var cancel=Btn(popup,"取消",451,559,90,popup.Close);
        popup.CancelButton=cancel;
        LabelAt(popup,"点击工具即可添加，Esc 取消",18,557,345,34,13,false,Muted);
        string? chosen=null;
        void Filter()
        {
            Clear(tools);int y=0;
            string term=search.Text.Trim();
            foreach(var g in Groups)
            {
                var found=g.Skip(1).Where(n=>n.Contains(term)||g[0].Contains(term)).ToArray();
                if(found.Length==0)continue;
                LabelAt(tools,g[0],4,y,260,29,13,true,Muted);y+=30;
                for(int i=0;i<found.Length;i++){
                    var n=found[i];
                    var b=Btn(tools,"＋   "+n,4+i%3*170,y+i/3*37,164,()=>{chosen=n;popup.Close();});
                    b.ForeColor=Accent;b.TextAlign=ContentAlignment.MiddleLeft;
                    b.FlatAppearance.MouseOverBackColor=Tint;
                }
                y+=((found.Length+2)/3)*37+5;
            }
            if(y==0)LabelAt(tools,"未找到匹配的工具",4,8,320,32);
        }
        search.TextChanged+=(_,_)=>Filter();Filter();
        popup.ShowDialog(this);
        if(chosen!=null)Add(chosen);
    }
    static void Clear(Panel p){p.AutoScrollPosition=Point.Empty;while(p.Controls.Count>0)p.Controls[0].Dispose();}
    void Add(string name)
    {
        SaveUndo();selected=steps.Count==0?0:selected+1;steps.Insert(selected,new Stage(name));RefreshSteps(selected);Say("已插入 "+name+"，后续步骤待重算。");
    }
    void MoveStep(int d)
    {
        int j=selected+d;if(steps.Count==0||j<0||j>=steps.Count){Say("已到流程边界。");return;}
        SaveUndo();(steps[j],steps[selected])=(steps[selected],steps[j]);selected=j;RefreshSteps(Math.Min(j,j-d));Say("顺序已调整，受影响步骤已重置。");
    }
    void Duplicate(){if(steps.Count==0)return;SaveUndo();steps.Insert(selected+1,steps[selected].Copy());RefreshSteps(++selected);Say("已复制当前步骤及参数。");}
    void Toggle(){if(steps.Count==0)return;SaveUndo();steps[selected].Enabled=!steps[selected].Enabled;RefreshSteps(selected);Say(steps[selected].Enabled?"步骤已启用。":"运行时将跳过该步骤。");}
    void Remove(){if(steps.Count==0)return;SaveUndo();steps.RemoveAt(selected);RefreshSteps(selected);Say("已移除步骤，可撤销。");}
    void RefreshSteps(int from)
    {
        busy=true;int top=flow.TopIndex;flow.BeginUpdate();flow.Items.Clear();
        bool grid=source.SelectedIndex==2;int i=0;
        foreach(var s in steps)
        {
            if(i++>=from)s.Done=false;
            bool needGrid=Groups[3].Contains(s.Name)||Groups[2].Skip(2).Contains(s.Name);
            s.Error=!s.Enabled||grid==needGrid?"":needGrid?"缺少网格":"需要测点";
            if(s.Name==Grid&&s.Enabled)grid=true;
            flow.Items.Add(s.Name);
        }
        selected=Math.Clamp(selected,0,Math.Max(0,steps.Count-1));
        if(steps.Count>0){flow.TopIndex=Math.Min(Math.Max(0,top),steps.Count-1);flow.SelectedIndex=selected;}
        flow.EndUpdate();busy=false;
        int errors=steps.Count(s=>s.Error!="");
        total.Text=$"{steps.Count(s=>s.Enabled&&s.Done)} / {steps.Count(s=>s.Enabled)} 已模拟   ·   "+(errors>0?$"{errors} 项需调整":"选中步骤后插入");
        total.ForeColor=errors>0?Color.Firebrick:Muted;
        Inspect();
    }
    void DrawRow(object? sender,DrawItemEventArgs e)
    {
        if(e.Index<0||e.Index>=steps.Count)return;
        var s=steps[e.Index];var r=e.Bounds;bool active=(e.State&DrawItemState.Selected)!=0;
        using var fill=new SolidBrush(active?Tint:e.Index%2==0?Pale:Color.White);
        e.Graphics.FillRectangle(fill,r);
        if(active){using var pen=new SolidBrush(Accent);e.Graphics.FillRectangle(pen,0,r.Top,U(4),r.Height);}
        void Write(string t,int left,int width,Color c,bool strong=false)=>TextRenderer.DrawText(e.Graphics,t,Face(12,strong),
            new Rectangle(left,r.Top,width,r.Height),c,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
        Write((e.Index+1).ToString("00"),U(6),U(28),Muted);
        Write(s.Name,U(34),r.Width-U(92),!s.Enabled?Muted:active?Accent:Ink,true);
        Write(!s.Enabled?"已跳过":s.Error!=""?s.Error:s.Done?"已完成":"待运行",r.Width-U(58),U(58),
            s.Error!=""?Color.Firebrick:s.Done&&s.Enabled?Accent:Muted);
    }
    void Inspect()
    {
        Clear(inspector);chart.Invalidate();
        if(steps.Count==0){LabelAt(inspector,"从左侧添加处理工具",16,14,280,35);return;}
        var s=steps[selected];
        LabelAt(inspector,"步骤参数",15,5,105,35,16,true);
        LabelAt(inspector,$"{selected+1:00}   /   "+s.Name,111,6,188,34,14,true,Accent);
        LabelAt(inspector,s.Error!=""?"请调整顺序 · "+s.Error:!s.Enabled?"已停用 · 运行时跳过":"输入  ·  "+(steps.Take(selected).LastOrDefault(t=>t.Enabled)?.Name??source.Text),
            16,43,292,29,13,false,s.Error!=""?Color.Firebrick:Muted);
        (string,string)[] fields=s.Name switch{
            "方向改正"=>[("估计方式","反向三线稳健估计|同轨反向复测|手动改正表"),("分组依据","设备与架次|测日|全工区"),("改正强度 (%)","100"),("高差限制 (m)","20")],
            "邻线直接调平"=>[("调平模式","扣除横向梯度|局部常量"),("沿线半窗 (m)","60"),("调整强度 (%)","70")],
            "常量改正"=>[("范围","当前测段|所选测线|全工区"),("偏移量 (nT)","-5")],
            "阶跃修复"=>[("修复方式","常量平移|线性调整|样条插补|屏蔽"),("最小跳变 (nT)","15")],
            "微调平"=>[("线距 (m)","50"),("测线方位 (°)","0"),("截止波长 (m)","200")],
            Grid=>[("候选格距 (m)","5"),("空白半径","自动|手动"),("插值","最小曲率|仅预览")],
            "汉宁滤波"=>[("滤波遍数","3"),("空白节点","保留中心空白|扩展空白")],
            "化极" or "化赤"=>[("地磁方向","IGRF 平均值|手动指定"),("磁倾角 (°)",s.Name=="化极"?"55":"-6"),("磁偏角 (°)","2")],
            "上延"=>[("上延距离 (m)","20")],
            "低位移清理"=>[("持续时长 (s)","8"),("最小位移 (m)","1")],
            "面积开闭"=>[("面积阈值 (格)","8")],
            "尖峰修复"=>[("识别方式","局部中位数|短脉冲"),("窗口 (点)","7")],
            "区块拼接"=>[("方式","常量平移|平面趋势"),("参考区","北区|南区")],
            "网格裁切"=>[("范围","工区边界|选区")],
            "高程异常检查"=>[("高程来源","机载高程|激光测高")],
            "无效值屏蔽"=>[("检查字段","磁场与状态|仅磁场|仅状态")],
            _=>[("输出单位",s.Name.StartsWith("一")?"nT/m":"nT/m²")]
        };
        var read=new Dictionary<string,Func<string>>();int y=82;
        foreach(var (k,opts) in fields)
        {
            string[] choices=opts.Split('|');string value=s.Values.GetValueOrDefault(k,choices[0]);
            LabelAt(inspector,k,15,y,116,31,13);
            if(choices.Length>1){var box=Pick(inspector,new(),choices,133,y,160);box.SelectedItem=value;read[k]=()=>box.Text;}
            else{var edit=Put(inspector,new TextBox{Text=value,ReadOnly=k=="输出单位"},133,y,160,28);read[k]=()=>edit.Text;}
            y+=40;
        }
        var protect=Put(inspector,new CheckBox{Text="保护已标记的异常区",Checked=s.Values.GetValueOrDefault("保护","是")=="是"},16,y,266,28);
        y+=36;
        Btn(inspector,"恢复默认",15,y,94,()=>{SaveUndo();s.Values.Clear();RefreshSteps(selected);Say("已恢复默认参数。");});
        Btn(inspector,"应用参数",118,y,92,()=>{SaveUndo();s.Values=read.ToDictionary(p=>p.Key,p=>p.Value());s.Values["保护"]=protect.Checked?"是":"否";RefreshSteps(selected);Say("参数已应用到样板。图像仅示意，不依据参数计算。");},true);
        Btn(inspector,"单步模拟",218,y,79,()=>{
            if(!s.Enabled||s.Error!=""){Say("请先启用步骤并核对输入类型。");return;}
            s.Done=true;RefreshSteps(selected+1);ShowMode(1);Say("仅模拟当前步骤  ·  "+s.Name+"，上游未运行步骤使用示例输入。");
        });
        LabelAt(inspector,"仅模拟。切换步骤前请先应用参数。",15,y+40,285,49,12,false,Muted);
    }
    void Run(int end)
    {
        if(steps.Count==0||!steps.Take(end+1).Any(s=>s.Enabled)){Say("请先添加或启用处理步骤。");return;}
        var problem=steps.Take(end+1).FirstOrDefault(s=>s.Error!="");
        if(problem!=null){flow.SelectedIndex=steps.IndexOf(problem);Say(problem.Name+" · "+problem.Error+"，请调整步骤顺序。");return;}
        foreach(var s in steps.Take(end+1))s.Done=s.Enabled;
        selected=end;RefreshSteps(steps.Count);
        Say("模拟运行完成  ·  "+total.Text.Split('·')[0]+"  ·  可在中间切换预览。");
    }
    void Export()
    {
        using var dlg=new Form{Text="模拟导出",Font=Font,AutoScaleMode=AutoScaleMode.None,ClientSize=new Size(U(370),U(240)),
            FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,MaximizeBox=false,MinimizeBox=false};
        LabelAt(dlg,"选择成果类型   ·   仅演示，不写入文件",16,8,340,38,14,true);
        var boxes=new[]{"磁异常图 PNG","地理叠加 KMZ","处理记录 CSV"}.Select((n,i)=>Put(dlg,new CheckBox{Text=n,Checked=i==0},20,52+i*38,315,33)).ToArray();
        Btn(dlg,"取消",134,182,88,dlg.Close);
        Btn(dlg,"模拟导出",231,182,118,()=>{Say($"选中 {boxes.Count(b=>b.Checked)} 类成果，模拟导出结束，未生成文件。");dlg.Close();},true);
        dlg.ShowDialog(this);
    }
    void ShowMode(int index)
    {
        view=index;for(int i=0;i<modes.Count;i++){modes[i].BackColor=i==view?Accent:Color.White;modes[i].ForeColor=i==view?Color.White:Ink;}
        chart.Invalidate();
    }
    // Synthetic illustration only. No survey inputs.
    static readonly Color[] Ramp=[Color.FromArgb(32,54,127),Color.FromArgb(29,113,176),Color.FromArgb(46,179,183),
            Color.FromArgb(165,222,174),Color.FromArgb(255,237,164),Color.FromArgb(249,154,79),Color.FromArgb(185,48,57)];
    static Bitmap Map(int kind)
    {
        var img=new Bitmap(640,540);
        var ramp=kind==4?new[]{Color.SteelBlue,Color.White,Color.IndianRed}:Ramp;
        for(int j=0;j<img.Height;j++)for(int i=0;i<img.Width;i++)
        {
            double x=i/640d,y=j/540d,u=x+.32*y+.036*Math.Sin(8*y+3*x)+.019*Math.Cos(17*x-12*y);
            double G(double z)=>Math.Exp(-z*z);
            double field=.48*Math.Sin(17*u+1.8*y)+.21*Math.Sin(33*u-6*y)+.12*Math.Cos(65*x+15*y)
                +.045*Math.Sin(127*u+9*Math.Sin(9*y))+.025*Math.Sin(300*x-25*y)
                +.24*G((x-.2+.12*y)*24)*Math.Sin(11*y)+.17*Math.Cos(12*x-16*y)
                +.072*Math.Sin(91*x+25*y+Math.Sin(17*y))+.09*Math.Cos(37*x-15*y)
                +1.5*G((u-.63)*15)*G((y-.48)*3)-.94*G((x-.26)*14)*G((y-.27)*4);
            double stripe=(i/13%2==0?1:-1)*(.26+.11*Math.Cos(8*y));
            double v=kind switch{0=>field+stripe,1=>field+.36*stripe,2=>field*.92+.16*stripe,_=>field*.97+.04*stripe};
            double t=kind==4?1-stripe*1.9:Math.Clamp(3+v*1.85,0,5.999);
            int a=(int)t;int Mix(byte q,byte r)=>(int)(q+(r-q)*(t-a));
            Color c=ramp[a],d=ramp[a+1];
            img.SetPixel(i,j,Color.FromArgb(Mix(c.R,d.R),Mix(c.G,d.G),Mix(c.B,d.B)));
        }
        return img;
    }
    void DrawChart(object? sender,PaintEventArgs e)
    {
        var g=e.Graphics;int w=chart.Width,h=chart.Height;
        void Title(string s,int x,int y,int width,Color color,int size=13)=>TextRenderer.DrawText(g,s,Face(size,true),new Rectangle(x,y,width,U(26)),color,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        if(steps.Count==0){Title("添加步骤后可查看示例",0,0,w,Muted);return;}
        string current=steps[selected].Name;
        if(view==4){
            string[] names=["有效测点","三线残差中位数","交点差中位数","弱峰谷极性保留"];
            string[] values=["52,332","2.20 nT","10.79 nT","48 / 48"];
            for(int i=0;i<4;i++){int x=i%2*(w+U(8))/2,y=i/2*(h+U(8))/2;using var b=new SolidBrush(Pale);g.FillRectangle(b,x,y,(w-U(8))/2,(h-U(8))/2);
                Title(names[i],x+U(14),y+U(12),w/2,Muted);Title(values[i],x+U(14),y+U(56),w/2,Accent,20);Title("示例统计",x+U(14),y+U(105),w/2,Muted);}
            return;
        }
        int count=view==3?4:view==1?2:1;
        int cols=count==4||count==2&&w>h*1.4?2:1,rows=count/cols;
        int phase=current switch{"方向改正"=>1,"邻线直接调平"=>3,_=>2};
        string[] captions=["A   基准","B   仅方向改正","C   仅直接调平","D   组合改正"];
        int tw=(w+U(10))/cols,th=(h-U(38))/rows;
        tile=new Size(Math.Max(1,tw-U(10)),Math.Max(1,th-U(35)));
        for(int i=0;i<count;i++)
        {
            int x=i%cols*tw,y=i/cols*th;
            int kind=view==3?i:view==1&&i==0?0:phase;
            string caption=view switch{1=>i==0?"处理前   /   输入示意":"处理后   /   "+current,2=>"示意差值   /   处理后 − 处理前",3=>captions[i],_=>current+"   /   结果示意"};
            Title(caption,x,y,tile.Width,Ink);
            var rect=new Rectangle(x,y+U(28),tile.Width,tile.Height);
            if(view==2)kind=4;
            var bmp=images[kind]??=Map(kind);
            g.DrawImage(bmp,rect,(float)((cx-.5/zoom)*bmp.Width),(float)((cy-.5/zoom)*bmp.Height),
                (float)(bmp.Width/zoom),(float)(bmp.Height/zoom),GraphicsUnit.Pixel);
            using var badge=new SolidBrush(Color.FromArgb(162,Ink));
            int nx=rect.Right-U(25),ny=rect.Top+U(12);
            g.FillRectangle(badge,nx-U(13),ny-U(4),U(26),U(42));
            Title("N",nx-U(7),ny-U(7),U(23),Color.White,12);
            g.FillPolygon(Brushes.White,new Point[]{new(nx,ny+U(14)),new(nx-U(6),ny+U(31)),new(nx,ny+U(28)),new(nx+U(6),ny+U(31))});
        }
        var legend=new Rectangle(0,h-U(36),Math.Max(1,w),U(9));
        using var grad=new LinearGradientBrush(legend,Color.Navy,Color.DarkRed,0f);
        grad.InterpolationColors=view==2?new ColorBlend{Colors=[Color.SteelBlue,Color.White,Color.IndianRed],Positions=[0,.5f,1]}:
            new ColorBlend{Colors=Ramp,Positions=[0,1/6f,2/6f,.5f,4/6f,5/6f,1]};
        g.FillRectangle(grad,legend);
        int range=view==2?20:60;
        Title("−"+range,0,h-U(26),U(65),Muted,12);
        Title("0",w/2-U(6),h-U(26),U(25),Muted,12);
        Title("+"+range+" nT",w-U(59),h-U(26),U(59),Muted,12);
    }
}
