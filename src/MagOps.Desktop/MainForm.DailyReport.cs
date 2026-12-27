using MagOps.Reporting;
using MagOps.Infrastructure.Services;
using System.Drawing.Imaging;
using System.Text;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private double FieldCoverageMeridian(FieldRouteSnapshot route)
    {
        double cm=_routePlan?.CentralMeridian??0;
        if(route.SourcePath.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&File.Exists(route.SourcePath))
            cm=new RouteProjectService().Load(route.SourcePath).CentralMeridian;
        if(cm==0 && route.SurveyLines.Count>0)cm=Math.Round(route.SurveyLines.Average(l=>l.Start.Longitude)/3)*3;
        return cm;
    }

    private void ShowDailyReport(TabPage page)
    {
        var data=_fieldMagDataAnalysis??throw new InvalidOperationException("请先扫描外业数据。");
        RequireCurrentFieldClock();
        if(_fieldRouteScope.SelectedIndex==1)throw new InvalidOperationException("请切回全工区再生成日报。");
        var route=ResolveFieldProgressRouteSnapshot()??throw new InvalidOperationException("请先载入设计测线任务基准。");
        string root=Root,scope=CurrentWorkareaRelativePath;
        if(string.IsNullOrWhiteSpace(scope))throw new InvalidOperationException("请选择工区。");
        var area=_workspace.GetWorkareas(root).FirstOrDefault(w=>w.Path.Equals(scope,StringComparison.OrdinalIgnoreCase))?.DisplayName;
        var day=_fieldOperationsDate.Value.Date;
        double cm=FieldCoverageMeridian(route);
        var r=DailyReport.Build(route,data,day,_projectTimeZone,string.IsNullOrWhiteSpace(area)?Path.GetFileName(scope):area,
            Path.Combine(root,scope),cm);
        var previous=page.Controls.Cast<Control>().ToArray();
        var panel=new TableLayoutPanel{Name="daily.workspace",Dock=DockStyle.Fill,ColumnCount=2,RowCount=2,BackColor=Color.White,Padding=new Padding(5)};
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,LogicalToDeviceUnits(315)));
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        var side=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,AutoScroll=true,WrapContents=false};
        var viewport=new Panel{Dock=DockStyle.Fill,AutoScroll=true};
        var view=new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.FromArgb(230,237,241)};
        panel.Controls.Add(bar,0,0);panel.SetColumnSpan(bar,2);viewport.Controls.Add(view);panel.Controls.Add(viewport,0,1);
        view.Cursor=Cursors.Hand;
        _toolTip.SetToolTip(view,"单击放大，滚动浏览，再次单击还原");
        view.Click+=(_,_)=>{
            if(view.Dock==DockStyle.Fill){view.Dock=DockStyle.None;view.Size=new Size(1190,1684);}
            else {viewport.AutoScrollPosition=Point.Empty;view.Dock=DockStyle.Fill;}
        };panel.Controls.Add(side,1,1);
        var pages=new DailyPages(r);bool map=true;
        void Redraw(){var old=view.Image;view.Image=pages.Page(map,2);old?.Dispose();}
        void ClosePage(){
            if(panel.IsDisposed || panel.Disposing)return;
            page.Controls.Remove(panel);panel.Dispose();
            foreach(var c in previous)if(!c.IsDisposed)c.Show();
        }
        panel.Disposed+=(_,_)=>{_toolTip.SetToolTip(view,null);view.Image?.Dispose();};
        void Guard(){
            if(Root!=root || CurrentWorkareaRelativePath!=scope || data!=_fieldMagDataAnalysis || day!=_fieldOperationsDate.Value.Date ||
               ResolveFieldProgressRouteSnapshot()?.Fingerprint!=r.Fingerprint)
                throw new InvalidOperationException("数据或工区已变化，请返回并重新生成日报。");
            RequireCurrentFieldClock();
        }
        void Add(string text,string id,Action action,bool primary=false){
            var b=Button(text,(_,_)=>RunUi(text,()=>{if(id!="back")Guard();action();}),primary?UiButtonRole.Primary:UiButtonRole.Neutral);
            b.Name="daily."+id;bar.Controls.Add(b);
        }
        var status=new TextBox{ReadOnly=true,Multiline=true,Height=LogicalToDeviceUnits(58),BorderStyle=BorderStyle.None,BackColor=Color.White};
        void Export(string mode){
            foreach(var source in data.Files.Where(f=>f.SourceContentSha256.Length==64)){
                using var stream=File.OpenRead(source.Path);
                if(!string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)),source.SourceContentSha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("观测文件已变更，请重新扫描。");
            }
            string parent=ManagedOutputPreview("field_daily_progress",scope);
            var dest=ExportDailyFiles(r,parent,mode);
            status.Text="已导出至 "+dest;status.Tag=dest;SetStatus(status.Text);
        }
        Add("返回任务进度","back",ClosePage);
        Add("施工进度图","map",()=>{map=true;Redraw();});
        Add("日报正文","page",()=>{map=false;Redraw();});
        Add("复制日报","copy",()=>{Clipboard.SetText(r.Summary);SetStatus("已复制日报文字。");});
        Add("导出 PDF","pdf",()=>Export("pdf"),true);
        Add("导出进度图","png",()=>Export("png"));
        Add("导出复核信息","review",()=>Export("review"));
        Add("全部导出","all",()=>Export("all"),true);
        status.Name="daily.output";status.Text="仅统计本次扫描目录的覆盖区间。任务进度与日报共用覆盖算法。";
        void Put(Control c){c.Width=LogicalToDeviceUnits(282);side.Controls.Add(c);}
        void LabelOf(string text)=>Put(new Label{Text=text,AutoSize=true,MaximumSize=new Size(LogicalToDeviceUnits(282),0),ForeColor=UiTheme.TextSecondary,Margin=new Padding(4,7,4,4)});
        LabelOf($"{r.Area}   /   {day:yyyy-MM-dd}");
        LabelOf($"当日新增 {r.Added/1000:F3} km   ·   {r.Active.Length} 条\n目录累计 {r.Total/1000:F3} / {r.Planned/1000:F3} km\n初估覆盖 {100*r.Total/r.Planned:F2}%   ·   待查区段 {r.Issues.Count()} 处");
        LabelOf("勾选确认补飞，未勾选保留为待复核");
        var list=new CheckedListBox{Name="daily.gaps",CheckOnClick=true,Height=LogicalToDeviceUnits(72),IntegralHeight=false};
        var items=r.Issues.ToArray();
        string proposed=r.Next.ReplaceLineEndings(Environment.NewLine);
        foreach(var item in items)list.Items.Add($"{item.Line.Task.SortieName}  {item.Line.Name}   {item.Line.Station(item.Gap):F0}–{item.Line.Station(item.Gap)+item.Gap.Length:F0} m   缺 {item.Gap.Length:F1} m");

        Put(list);
        LabelOf("今日情况（选填）");
        var note=new TextBox{Name="daily.note",Multiline=true,Height=LogicalToDeviceUnits(51),MaxLength=80};Put(note);
        LabelOf("下一步安排");
        var next=new TextBox{Name="daily.next",Multiline=true,Height=LogicalToDeviceUnits(69),MaxLength=120,Text=proposed};Put(next);
        note.TextChanged+=(_,_)=>{r.Supplement=note.Text;map=false;Redraw();};
        next.TextChanged+=(_,_)=>{r.Next=next.Text;map=false;Redraw();};
        list.ItemCheck+=(_,ev)=>{
            items[ev.Index].Gap.Confirmed=ev.NewValue==CheckState.Checked;
            if(items.Length==1){
                string confirmed=proposed.Replace("优先核对","优先处理").Replace("必要时","");
                if(next.Text.ReplaceLineEndings()==proposed || next.Text.ReplaceLineEndings()==confirmed)next.Text=items[0].Gap.Confirmed?confirmed:proposed;
            }
            map=true;Redraw();
        };
        LabelOf(r.GroundText);if(r.EventText!="")LabelOf(r.EventText);
        Put(new TextBox{ReadOnly=true,Multiline=true,Height=LogicalToDeviceUnits(65),ScrollBars=ScrollBars.Vertical,Text=string.Join(Environment.NewLine,r.Notes)});
        Put(status);
        Put(Button("打开成果目录",(_,_)=>RunUi("打开成果目录",()=>{if(status.Tag is string p)System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p){UseShellExecute=true});}),UiButtonRole.Subtle));
        panel.Tag=r;Redraw();
        foreach(var c in previous)c.Hide();
        page.Controls.Add(panel);panel.BringToFront();
        panel.VisibleChanged+=(_,_)=>{if(!panel.Visible && !panel.Disposing && !panel.IsDisposed && page.IsHandleCreated)page.BeginInvoke((Action)ClosePage);};
    }
    private static string ExportDailyFiles(DailyReport r,string parent,string mode)
    {
        var id=Guid.NewGuid().ToString("N")[..8];
        string dir=Path.Combine(parent,$"{r.Day:yyyyMMdd}_工作日报_{DateTime.Now:HHmmss}_{id}");
        var pages=new DailyPages(r);
        Directory.CreateDirectory(dir);
        if(mode is "pdf" or "all")pages.Pdf(Path.Combine(dir,"工作日报.pdf"));
        if(mode is "png" or "all"){
            using var image=pages.Page(true);image.Save(Path.Combine(dir,"施工进度图.png"),ImageFormat.Png);
        }
        if(mode is "review" or "all")DailyReview.Write(r,dir);
        if(mode=="all")File.WriteAllText(Path.Combine(dir,"日报文字.txt"),r.Summary,Encoding.UTF8);
        return dir;
    }
}
