using System.Globalization;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private sealed record PointMapSource(string Context, IReadOnlyList<FinalProcessingCsvRow> Rows,
        double Reference, IReadOnlyList<PlannedSurveyLineTask> Tasks, double? Meridian, bool Draft);
    private PointMapSource? _pointMap;

    private void ShowDiurnalPointMap()
    {
        if (_pointMap is not { } source || source.Context!=ProcessingContextKey() || !double.IsFinite(source.Reference))
            throw new InvalidOperationException("请在当前工区先生成处理用 CSV。");
        var cols=MagneticPreLevelProcessingService.ProcessingColumns.ToList();
        int ix=cols.IndexOf("X"),iy=cols.IndexOf("Y"),iv=cols.IndexOf("rigai"),it=cols.IndexOf("LineTaskId");
        double Read(string s)=>double.Parse(s,CultureInfo.InvariantCulture);
        var points=source.Rows.Select(r=>(Task:r.Values[it],P:new DailyPoint(Read(r.Values[ix]),Read(r.Values[iy])),
            Value:Read(r.Values[iv])+source.Reference)).ToArray();
        var byTask=points.ToLookup(p=>p.Task);
        var lines=new List<DailyLine>();
        if(source.Meridian is double cm)
            foreach(var t in source.Tasks.Where(t=>!t.IsQualityRepeat && byTask.Contains(t.SurveyTaskStableId)))
            {
                var line=new DailyLine(t,DailyPoint.Project(t.Start.Longitude,t.Start.Latitude,cm),
                    DailyPoint.Project(t.End.Longitude,t.End.Latitude,cm));
                line.MeasureExport(byTask[t.SurveyTaskStableId].Select(p=>p.P));
                if(line.Today.Count>0)lines.Add(line);
            }
        var gaps=lines.SelectMany(l=>l.Gaps.Select(g=>(Line:l,Gap:g))).OrderByDescending(x=>x.Gap.Length).ToList();
        string coverage=lines.Count==0?"无设计线覆盖统计":
            $"按设计线复算 {lines.Count} 条   {lines.Sum(l=>l.Total)/1000:F3} km    线内及端点缺口 {gaps.Count} 处";
        string status=source.Draft?"待复核草稿":"核验输出";
        using var dialog=new Form {Text=$"日改总场检查 · {status}",StartPosition=FormStartPosition.CenterParent,
            Size=new Size(1120,760),MinimumSize=new Size(700,480),BackColor=Color.White,Font=Font};
        var canvas=new PictureBox {Dock=DockStyle.Fill,BackColor=Color.White};
        dialog.Controls.Add(canvas);
        var west=points.Min(p=>p.P.X);var east=points.Max(p=>p.P.X);
        var south=points.Min(p=>p.P.Y);var north=points.Max(p=>p.P.Y);
        var min=points.Min(p=>p.Value);var max=points.Max(p=>p.Value);
        Color[] colors=[Color.FromArgb(43,57,139),Color.FromArgb(10,126,184),Color.FromArgb(21,161,145),
            Color.FromArgb(225,182,67),Color.FromArgb(230,100,42),Color.FromArgb(157,22,68)];
        Color Shade(int i)
        {
            double v=i*(colors.Length-1)/255d;
            int a=Math.Min((int)v,colors.Length-2);
            int Mix(int l,int h)=>(int)Math.Round(l+(h-l)*(v-a));
            Color c=colors[a],d=colors[a+1];
            return Color.FromArgb(Mix(c.R,d.R),Mix(c.G,d.G),Mix(c.B,d.B));
        }
        canvas.Paint+=(_,e)=>
        {
            var g=e.Graphics;
            float u=dialog.DeviceDpi/96f,w=canvas.Width/u,h=canvas.Height/u;
            g.ScaleTransform(u,u);
            using var title=new Font(Font.FontFamily,14,FontStyle.Bold,GraphicsUnit.Pixel);
            using var normal=new Font(Font.FontFamily,13,GraphicsUnit.Pixel);
            using var ink=new SolidBrush(Color.FromArgb(26,59,78));
            g.DrawString($"日改总场   /   {status}     {points.Length:N0} 点     {coverage}",title,ink,18,12);
            g.DrawString($"上次导出快照   ·   站差 + 本批有效基站均值 {source.Reference:F3} nT   ·   北向上，实测点未插值",normal,ink,18,39);
            float scale=(float)Math.Min((w-80)/Math.Max(1,east-west),(h-183)/Math.Max(1,north-south));
            if(scale<=0)return;
            PointF Screen(DailyPoint p)=>new(w/2+(float)(p.X-(east+west)/2)*scale,
                (h-37)/2-(float)(p.Y-(north+south)/2)*scale);
            var palette=Enumerable.Range(0,256).Select(i=>new SolidBrush(Shade(i))).ToArray();
            try
            {
                foreach(var p in points)
                {
                    var xy=Screen(p.P);
                    int bin=Math.Clamp((int)(255*(p.Value-min)/Math.Max(.001,max-min)),0,255);
                    g.FillRectangle(palette[bin],xy.X-1.6f,xy.Y-1,3.2f,2);
                }
                for(int i=0;i<256;i++)g.FillRectangle(palette[i],w/2-192+1.5f*i,h-76,2,12);
            }
            finally { foreach(var brush in palette)brush.Dispose(); }
            using var pen=new Pen(Color.Firebrick,1.6f){DashStyle=System.Drawing.Drawing2D.DashStyle.Dash};
            foreach(var (l,gap) in gaps)
                g.DrawLine(pen,Screen(l.At(gap.Start)),Screen(l.At(gap.End)));
            g.DrawString($"{min:F1}",normal,ink,w/2-258,h-80);
            g.DrawString($"{max:F1} nT",normal,ink,w/2+199,h-80);
            string message=gaps.Count==0?"按 10 m 容差复核已导出测线。":
                $"红虚线为超过 10 m 的缺口。最大缺口   {gaps[0].Line.Name}   {gaps[0].Gap.Length:F2} m";
            g.DrawString(message,normal,ink,18,h-42);
        };
        canvas.Resize+=(_,_)=>canvas.Invalidate();
        dialog.ShowDialog(this);
    }
}
