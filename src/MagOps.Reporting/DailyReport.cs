using MagOps.Core.Coordinates;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using System.Xml.Linq;
using System.Globalization;

namespace MagOps.Reporting;

public sealed class DailyReport
{
    public required string Area {get;init;}
    public required DateTime Day {get;init;}
    public required double Meridian {get;init;}
    public required DailyLine[] Lines {get;init;}
    public required string Fingerprint {get;init;}
    public DailyPoint[] Boundary {get;set;}=[];
    public DailyPoint[] Mine {get;set;}=[];
    public List<(DateTime Time,double Value)> Base {get;}=[];
    public List<string> Notes {get;}=[];
    public string TimeLabel {get;init;}="";
    public string Supplement {get;set;}="";
    public string Next {get;set;}="";
    public DailyLine[] Active=>Lines.Where(l=>l.Today.Count>0).ToArray();
    public IEnumerable<(DailyLine Line,DailyGap Gap)> Issues=>Active.SelectMany(l=>l.Gaps.Select(g=>(l,g)));
    public double Planned=>Lines.Sum(l=>l.Length);
    public double Added=>Lines.Sum(l=>l.Added);
    public double Total=>Lines.Sum(l=>l.Total);
    public string CoverageNames{
        get{
            var series=new List<string>();
            var active=Active;
            for(int i=0;i<active.Length;i++){
                int j=i;
                while(j+1<active.Length && active[j+1].Task.Order==active[j].Task.Order+1 && active[j+1].Task.PartitionCode==active[i].Task.PartitionCode)j++;
                series.Add(j==i?active[i].Name:active[i].Name+"–"+active[j].Name);i=j;
            }
            return string.Join("、",series);
        }
    }
    public string Summary=>$"{Area}   {Day:yyyy-MM-dd}   航磁外业日报\n当日涉及 {CoverageNames} 共 {Active.Length} 条测线，新增覆盖约 {Added/1000:F2} km，占设计里程 {Added/Planned:P2}。\n按当前数据累计覆盖 {Total/1000:F2} / {Planned/1000:F2} km，剩余 {(Planned-Total)/1000:F2} km。\n"+
        (Issues.Any()?string.Join("；",Issues.Select(p=>$"{p.Line.Name} 缺口 {p.Gap.Length:F0} m，{(p.Gap.Confirmed?"安排补飞":"待复核")}")):"本日匹配测线未见超过 10 m 的缺口。")+"\n"+GroundText+"\n"+Supplement+"\n下一步："+Next;
    public string EventText{
        get{
            var g=Issues.OrderByDescending(p=>p.Gap.Length).FirstOrDefault().Gap;
            if(g?.From is not {} t1 || g.To is not {} t2)return "";
            var values=Base.Where(p=>p.Time>=t1 && p.Time<=t2).Select(p=>p.Value).ToArray();
            return $"{t1:HH:mm:ss}–{t2:HH:mm:ss}"+(values.Length>1?$"   同期地面场极差 {values.Max()-values.Min():F2} nT":"");
        }
    }
    public double? GroundStep=>Base.Count>1 && Base[^1].Time>Base[0].Time &&
        Base.Zip(Base.Skip(1),(x,y)=>y.Time-x.Time).Distinct().Count()==1?(Base[1].Time-Base[0].Time).TotalSeconds:null;
    public string GroundText=>Base.Count<2?"地面站观测待核对。":$"地面站 {Base.First().Time:HH:mm:ss}–{Base.Last().Time:HH:mm:ss}，共 {Base.Count:N0} 点"+(GroundStep is {} dt?$"，间隔 {dt:G} 秒。":"，间隔待核。");
    public static DailyReport Build(FieldRouteSnapshot route,FieldMagFolderAnalysis data,DateTime date,TimeZoneInfo zone,string area,string folder,double cm)
    {
        if(route.IsPartialWorkspace || !route.HasSurveyLineIdentity)throw new InvalidOperationException("请加载完整测线任务基准。");
        var notes=new List<string>();
        var lines=FieldIntervalCoverage.Compute(route,data,date,zone,cm,notes);
        var report=new DailyReport{Day=date.Date,Area=area,Lines=lines,Meridian=cm,Fingerprint=route.Fingerprint,TimeLabel=zone.Id is "China Standard Time" or "Asia/Shanghai"?"北京时间":zone.Id};
        DateTime Local(DateTimeOffset t)=>TimeZoneInfo.ConvertTime(t,zone).DateTime;
        report.Notes.AddRange(notes);
        if(report.Active.Length==0)throw new InvalidDataException("所选日未匹配有效测线，请检查日期、时区和测线基准。");
        report.Base.AddRange(data.BaseSamples.Where(b=>Local(b.TimestampUtc).Date==date.Date).Select(b=>(Local(b.TimestampUtc),b.MagneticFieldNt)));
        report.Base.Sort((a,b)=>a.Time.CompareTo(b.Time));
        if(report.Base.Count>1){
            var dt=report.Base.Zip(report.Base.Skip(1),(x,y)=>(y.Time-x.Time).TotalSeconds).Distinct().ToList();
            if(dt.Count!=1 || dt[0]<=0)report.Notes.Add("地面站存在变间隔或重复时刻，请复核。");
        }
        foreach(var q in data.QualityIssues.Where(i=>i.Severity is "WARNING" or "ERROR").GroupBy(i=>i.Code))
            report.Notes.Add($"扫描目录 · {q.Key} × {q.Count()}");
        DailyPoint[] Read(string sub,string pattern)
        {
            var dir=Path.Combine(folder,sub);
            if(!Directory.Exists(dir))return [];
            var files=Directory.GetFiles(dir,pattern,SearchOption.AllDirectories);
            if(files.Length!=1){report.Notes.Add(pattern+" 未唯一定位，图中省略。");return [];}
            try{
                var el=XDocument.Load(files[0]).Descendants().First(x=>x.Name.LocalName=="coordinates");
                return el.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Split(','))
                    .Select(p=>DailyPoint.Project(double.Parse(p[0],CultureInfo.InvariantCulture),double.Parse(p[1],CultureInfo.InvariantCulture),cm)).ToArray();
            }catch(Exception){report.Notes.Add(pattern+" 边界无法读取。");return [];}
        }
        report.Boundary=Read(".magops","工区边界.kml");report.Mine=Read("01_原始资料","*矿权范围*.kml");
        report.Next=report.Issues.Any()?"核查缺测区段及设备状态，优先安排复测，继续推进剩余测线施工。":"继续推进剩余测线施工，逐架次核查数据质量。";
        if(report.Issues.Count()==1){
            var (line,gap)=report.Issues.Single();
            var delta=line.At(line.Length).Y-line.At(0).Y;
            var dir=Math.Abs(delta)>line.Length*.95?((delta>0)!=line.Reverse?"由南向北":"由北向南"):"按原方向";
            report.Next=$"复查设备状态，优先核对 {line.Name} 缺口，必要时{dir}补飞全线。\n利用重叠段检查磁场一致性，继续推进剩余测线施工。";
        }
        return report;
    }
}