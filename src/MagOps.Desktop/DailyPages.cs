using MagOps.Infrastructure.Services;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using MagOps.Reporting;
using MagOps.Core.Coordinates;
using MagOps.Core.Domain;

namespace MagOps.Desktop;

internal sealed class DailyPages(DailyReport r)
{
    static readonly Color Ink=Color.FromArgb(17,46,64),Green=Color.FromArgb(0,121,94),Grey=Color.FromArgb(71,100,119),
        Pale=Color.FromArgb(233,244,239),Blue=Color.FromArgb(33,101,164),Red=Color.FromArgb(189,56,41),Light=Color.FromArgb(241,245,247),
        Grid=Color.FromArgb(182,198,207),Amber=Color.DarkOrange;
    Graphics g=null!;
    void Fill(float x,float y,float w,float h,Color c){using var b=new SolidBrush(c);g.FillRectangle(b,x,y,w,h);}
    void Text(float x,float y,string text,float size,Color c,float width=520,bool bold=false,float height=0)
    {
        if(string.IsNullOrEmpty(text))return;
        using var b=new SolidBrush(c);
        using var f=new Font("Microsoft YaHei",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
        using var fmt=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=height>0?0:StringFormatFlags.NoWrap};
        g.DrawString(text,f,b,new RectangleF(x,y,width,height>0?height:size*1.9f),fmt);
    }
    void Stroke(PointF p,PointF q,Color c,float size=1){using var pen=new Pen(c,size);g.DrawLine(pen,p,q);}
    public Bitmap Page(bool map,int scale=4)
    {
        var bmp=new Bitmap(595*scale,842*scale);bmp.SetResolution(72*scale,72*scale);
        using var ctx=Graphics.FromImage(bmp);g=ctx;g.Clear(Color.White);g.ScaleTransform(scale,scale);
        g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Fill(0,0,595,6,Ink);Fill(0,0,154,6,Green);
        Text(35,22,r.Area+"    /    航磁项目",10,Green,365,true);
        Text(444,22,r.Day.ToString("yyyy 年 MM 月 dd 日"),10,Ink,130,true);
        Text(34,45,map?"附图    航磁测线施工进度":"无人机航空磁测工作日报",21,Ink,525,true);
        Fill(36,793,522,1,Grid);Text(35,801,r.Area+"    /    无人机航空磁测工作日报",8.5f,Grey,450);
        Text(519,801,map?"02 / 02":"01 / 02",9,Green,55,true);
        if(map)Map();else Main();
        return bmp;
    }
    void Heading(float y,string n,string label){Text(35,y,n,12,Green,28,true);Text(63,y,label,12,Ink,490,true);}
    static string Names(DailyLine[] lines)
    {
        if(lines.Length<=2)return string.Join("、",lines.Select(l=>l.Name));
        return lines.Zip(lines.Skip(1)).All(p=>p.Second.Task.Order==p.First.Task.Order+1)
            ?lines[0].Name+"–"+lines[^1].Name:string.Join("、",lines.Select(l=>l.Name));
    }
    void Main()
    {
        var active=r.Active;var gaps=r.Issues.OrderByDescending(p=>p.Gap.Length).ToArray();
        int full=active.Count(l=>l.Gaps.Count==0);
        Text(35,86,$"今日涉及 {active.Length} 条测线，其中 {full} 条连续覆盖。"+
            (gaps.Length>0?$"发现 {gaps.Length} 处缺口，最大一处位于 {gaps[0].Line.Name}，长约 {gaps[0].Gap.Length:F0} 米。":"本日匹配测线未发现超过 10 米的缺口。"),10.8f,Ink,525,false,43);
        Fill(36,135,522,73,Pale);
        void Metric(float x,string v,string label){Text(x,142,v,18,Green,171,true);Text(x,177,label,9.2f,Grey,170);}
        Metric(48,$"{r.Added/1000:F2} km","当日新增覆盖量（初估）");Metric(229,$"{r.Added/r.Planned*100:F2}%","占全区设计里程");
        Metric(405,$"{gaps.Where(p=>p.Gap.Confirmed).Select(p=>p.Line).Distinct().Count()} 条","确认补飞测线");
        Heading(224,"01","施工进度");
        var groups=active.Select((l,i)=>(l,key:l.Task.Order-i)).GroupBy(x=>x.key).Select(g=>g.Select(x=>x.l).ToArray()).ToList();
        if(groups.Count>2)groups=[active];
        void Row(int i,params string[] cells){
            int[] pos=[45,201,290,384,479,557];Fill(36,251+25*i,522,25,i==0?Ink:Light);
            for(int j=0;j<5;j++)Text(pos[j],256+25*i,cells[j],9,i==0?Color.White:Ink,pos[j+1]-pos[j]-3,i==0);
        }
        Row(0,"当日涉及测线","设计任务组","涉及设计 km","当日覆盖 km","新增 km");
        int index=1;
        foreach(var a in groups.Append(active)){
            var sorties=a.Select(l=>l.Task.SortieName).Distinct().ToArray();
            var sum=index>groups.Count;
            Row(index++,sum?"当日合计":Names(a),sum?$"{sorties.Length} 组":sorties.Length==1?sorties[0]:sorties[0]+"–"+sorties[^1],
                $"{a.Sum(l=>l.Length)/1000:F3}",$"{a.Sum(l=>l.Covered(l.Today))/1000:F3}",$"{a.Sum(l=>l.Added)/1000:F3}");
        }
        Text(35,363,$"全区设计 {r.Lines.Length} 条，合计 {r.Planned/1000:F3} km。当前目录累计覆盖 {r.Total/1000:F3} km，剩余 {(r.Planned-r.Total)/1000:F3} km。",9.4f,Grey);
        Text(35,381,"按设计线合并覆盖区段，不重复累计。数据限所选目录及日期，最终工作量以验收为准。",9,Grey);
        Heading(414,"02","观测与质量检查");
        Text(35,440,r.GroundText+"  "+r.TimeLabel,10,Ink);
        Text(35,461,$"按实测轨迹检查超过 10 米的缺口。{gaps.Count(p=>!p.Gap.Confirmed)} 处待复核，{gaps.Count(p=>p.Gap.Confirmed)} 处已列入补飞。",10,Ink);
        if(r.Base.Count>1 && r.Base[^1].Time>r.Base[0].Time){
            Text(35,489,"地面磁场相对当日均值变化（nT）",9,Blue,520,true);
            double mean=r.Base.Average(b=>b.Value),limit=Math.Max(1,Math.Ceiling(r.Base.Max(b=>Math.Abs(b.Value-mean))));
            var start=r.Base[0].Time;double duration=(r.Base[^1].Time-start).TotalSeconds;
            for(int k=0;k<=2;k++){
                Fill(74,516+k*33,471,.5f,Grid);Text(35,509+k*33,$"{(1-k)*limit:G4}",8,Grey,39);
            }
            for(int j=0;j<=4;j++)Text(58+j*117,587,start.AddSeconds(duration*j/4).ToString("HH:mm"),8,Grey,48);
            var firstGap=gaps.FirstOrDefault().Gap;
            if(firstGap?.From is {} t && t>=start && t<=r.Base[^1].Time){
                float mark=74+(float)((t-start).TotalSeconds/duration*471);
                for(int yy=515;yy<582;yy+=5)Fill(mark,yy,.9f,3,Red);
                Text(360,489,"红线为最大缺口起始时刻",8.6f,Red,184);
            }
            PointF? prev=null;DateTime? last=null;
            double dt=r.Base.Zip(r.Base.Skip(1),(a,b)=>(b.Time-a.Time).TotalSeconds).Order().ElementAt((r.Base.Count-1)/2);
            foreach(var v in r.Base){
                var p=new PointF(74+(float)((v.Time-start).TotalSeconds/duration*471),549-(float)((v.Value-mean)/limit*33));
                if(prev.HasValue && (v.Time-last!.Value).TotalSeconds<=dt*2)Stroke(prev.Value,p,Blue,.65f);
                prev=p;last=v.Time;
            }
        }
        Fill(36,617,522,56,gaps.Length>0?Color.MistyRose:Pale);
        Text(47,623,gaps.Length>0?string.Join("；",gaps.Select(p=>$"{p.Line.Name} 缺口 {p.Gap.Length:F0} m · {(p.Gap.Confirmed?"补飞":"待复核")}")):"本日匹配测线连续覆盖",10,gaps.Length>0?Red:Green,500,true);
        Text(47,643,string.IsNullOrWhiteSpace(r.Supplement)?r.EventText+"   按轨迹和磁测记录初查，测线位置见附图。":r.Supplement,9,Ink,500,false,29);
        Heading(694,"03","下一作业日安排");
        Text(35,719,r.Next,10f,Ink,520,false,65);
    }
    void Map()
    {
        var active=r.Active;
        var gaps=r.Issues.OrderByDescending(p=>p.Gap.Length).ToArray();
        Text(35,84,$"设计测线 {r.Lines.Length} 条    /    北向上    /    当日涉及 {r.CoverageNames}",10,Grey);
        var ends=r.Lines.SelectMany(l=>new[]{l.At(0),l.At(l.Length)}).ToArray();
        void Plot(RectangleF area,DailyPoint[] range,bool detail)
        {
            double x0=range.Min(p=>p.X),x1=range.Max(p=>p.X),y0=range.Min(p=>p.Y),y1=range.Max(p=>p.Y);
            double scale=Math.Min((area.Width-48)/Math.Max(1,x1-x0),(area.Height-58)/Math.Max(1,y1-y0));
            PointF P(DailyPoint p)=>new(area.Left+area.Width/2+(float)((p.X-(x0+x1)/2)*scale),
                area.Top+area.Height/2+(float)(((y0+y1)/2-p.Y)*scale));
            var state=g.Save();g.SetClip(area);if(detail)g.SetClip(new RectangleF(area.Left,area.Top+16,area.Width,area.Height-38));
            void Poly(DailyPoint[] pts,Color col,float w){
                if(pts.Length<2)return;using var pen=new Pen(col,w);g.DrawLines(pen,pts.Select(P).ToArray());
            }
            foreach(var l in r.Lines){
                Stroke(P(l.At(0)),P(l.At(l.Length)),Grid,.65f);
                foreach(var t in l.Previous)Stroke(P(l.At(t.Start*l.Length)),P(l.At(t.End*l.Length)),Blue,1.3f);
                foreach(var t in l.Today)Stroke(P(l.At(t.Start*l.Length)),P(l.At(t.End*l.Length)),Green,detail?2:1.4f);
            }
            Poly(r.Boundary,Ink,.9f);Poly(r.Mine,Blue,1.55f);
            if(detail)g.SetClip(area);var drawn=new List<PointF>();
            foreach(var l in r.Lines.OrderByDescending(l=>l.Gaps.Count>0)){
                var p=P(l.At(0));var q=P(l.At(l.Length));if(q.Y<p.Y)p=q;
                if(detail)p.Y=area.Top+15;
                if(p.X<area.Left+8 || p.X>area.Right-10 || drawn.Any(v=>Math.Abs(v.X-p.X)<25 && Math.Abs(v.Y-p.Y)<15))continue;
                Text(p.X-9,p.Y-15,l.Name,7.6f,l.Gaps.Count>0?Red:l.Today.Count>0?Green:Grey,43,true);drawn.Add(p);
            }
            foreach(var (l,gap) in gaps){
                var p=P(l.At(gap.Start));var q=P(l.At(gap.End));var col=gap.Confirmed?Red:Amber;
                Stroke(p,q,col,detail?4:3);
                foreach(var point in new[]{p,q}){
                    using var pen=new Pen(col,1.3f);g.FillEllipse(Brushes.White,point.X-2.5f,point.Y-2.5f,5,5);
                    g.DrawEllipse(pen,point.X-2.5f,point.Y-2.5f,5,5);
                }
            }
            if(gaps.Length>0){
                var (l,gap)=gaps[0];var mid=P(l.At((gap.Start+gap.End)/2));
                var col=gap.Confirmed?Red:Amber;
                float x=mid.X>area.Left+area.Width/2?mid.X-130:mid.X+18;
                if(detail)x=area.Left+2;
                float top=mid.Y+(detail?12:-10);
                Stroke(mid,new(x+47,top+9),col);Fill(x,top,91,18,Color.White);
                Text(x+2,top+2,$"{l.Name}  {gap.Length:F1} m",9,col,88,true);
            }
            var span=area.Width*.21/scale;var mag=Math.Pow(10,Math.Floor(Math.Log10(span)));
            var size=(span/mag>=5?5:span/mag>=2?2:1)*mag;
            float left=area.Left+12,bot=area.Bottom-16;
            Fill(left,bot,(float)(size*scale),2,Ink);Text(left,bot+2,$"{size:G4} m",7.7f,Ink,76);
            if(!detail){Text(area.Left+3,area.Top+20,"N",9,Ink,14,true);g.FillPolygon(Brushes.DarkSlateGray,new PointF[]{new(area.Left+9,area.Top+36),new(area.Left+4,area.Top+55),new(area.Left+9,area.Top+51),new(area.Left+14,area.Top+55)});}
            g.Restore(state);
        }
        Plot(new(32,106,530,gaps.Length>0?339:567),ends,false);
        int top=gaps.Length>0?457:685;
        int x=36;
        foreach(var (c,label) in new[]{(Ink,"工区边界"),(Blue,"矿权边界"),(Grid,"未覆盖"),(Blue,"历史覆盖"),(Green,"当日覆盖"),(Amber,"待复核"),(Red,"补飞")}){
            if(label=="矿权边界" && r.Mine.Length==0 || label=="工区边界" && r.Boundary.Length==0)continue;
            Fill(x,top+6,12,2,c);Text(x+15,top,label,8.3f,Ink,57);x+=75;
        }
        if(gaps.Length>0){
            var (l,gap)=gaps[0];var p=l.At(gap.Start);var q=l.At(gap.End);
            if(l.Reverse)(p,q)=(q,p);
            Fill(36,486,522,1,Grid);
            Heading(502,"A",l.Name+" 缺口详图与复核范围");
            double pad=Math.Max(60,gap.Length*.25);
            Plot(new(35,535,191,216),[new(Math.Min(p.X,q.X)-pad,Math.Min(p.Y,q.Y)-pad),new(Math.Max(p.X,q.X)+pad,Math.Max(p.Y,q.Y)+pad)],true);
            Text(239,538,l.Task.SortieName+"  /  "+l.Name+"   ·   "+(gap.Confirmed?"确认补飞":"待复核"),11,Green,312,true);
            double start=l.Reverse?l.Length-gap.End:gap.Start;
            Text(239,562,$"距实飞方向起端 {start:F2} 至 {start+gap.Length:F2} 米。",9.7f,Ink,319);
            var ll=new[]{p,q}.Select(z=>CoordinateService.GaussKrugerInverse(z.X,z.Y,r.Meridian)).ToArray();
            if(gap.First is {} one)ll[0]=(one.Longitude!.Value,one.Latitude!.Value);
            if(gap.Last is {} two)ll[1]=(two.Longitude!.Value,two.Latitude!.Value);
            for(int j=0;j<3;j++){
                int yy=589+j*23;Fill(239,yy,319,23,j==0?Ink:Light);
                string[] cells=j==0?["位置","经度","纬度"]:[j==1?"起点":"终点",$"{ll[j-1].Longitude:F7}°",$"{ll[j-1].Latitude:F7}°"];
                for(int k=0;k<3;k++)Text(247+k*100,yy+5,cells[k],9,j==0?Color.White:Ink,100);
            }
            Text(239,673,$"缺测 {gap.Length:F2} m   /   设计全线 {l.Length/1000:F2} km",10.6f,Red,315,true);
            Text(239,696,"坐标优先取缺口两侧实测点，缺失时取设计端点。补飞按原设计核定，重叠段用于一致性检查，不重复计入新增工作量。",9.5f,Ink,310,false,51);
            Text(35,753,gaps.Length>1?"详图显示最大缺口，其余区段见复核清单。":"局部放大    /    北向上",8.6f,Grey);
        }
        Text(35,774,$"图源    设计任务基准、工区资料、实测覆盖区间    /    高斯–克吕格投影，中央经线 {r.Meridian:G}°",8.4f,Grey);
    }
    // Two fixed A4 pages. Embed the same high-resolution previews to avoid office/printer dependencies.
    public void Pdf(string path)
    {
        using var stream=new FileStream(path,FileMode.CreateNew);
        void Write(string text)=>stream.Write(Encoding.ASCII.GetBytes(text));
        List<long> offsets=[];
        void Obj(string value){offsets.Add(stream.Position);Write($"{offsets.Count} 0 obj\n{value}\n");}
        Write("%PDF-1.4\n");
        Obj("<< /Type /Catalog /Pages 2 0 R >>\nendobj");
        Obj("<< /Type /Pages /Count 2 /Kids [3 0 R 6 0 R] >>\nendobj");
        for(int j=0;j<2;j++){
            using var bmp=Page(j==1);using var ms=new MemoryStream();bmp.Save(ms,ImageFormat.Jpeg);
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /I {4+j*3} 0 R >> >> /Contents {5+j*3} 0 R >>\nendobj");
            Obj($"<< /Type /XObject /Subtype /Image /Width {bmp.Width} /Height {bmp.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {ms.Length} >>\nstream");
            ms.Position=0;ms.CopyTo(stream);Write("\nendstream\nendobj\n");
            const string content="q 595 0 0 842 0 0 cm /I Do Q\n";
            Obj($"<< /Length {content.Length} >>\nstream\n{content}endstream\nendobj");
        }
        var xref=stream.Position;Write("xref\n0 9\n0000000000 65535 f \n");
        foreach(long p in offsets)Write($"{p:D10} 00000 n \n");
        Write($"trailer\n<< /Root 1 0 R /Size 9 >>\nstartxref\n{xref}\n%%EOF\n");
    }
}
