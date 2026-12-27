using MagOps.Core.Coordinates;
using MagOps.Core.Domain;

namespace MagOps.Infrastructure.Services;

public readonly record struct DailyPoint(double X,double Y)
{
    public static DailyPoint Project(double lon,double lat,double cm)
    {
        var p=CoordinateService.GaussKrugerForward(lon,lat,cm);
        return new(p.Easting,p.Northing);
    }
    public double Distance(DailyPoint b)=>double.Hypot(X-b.X,Y-b.Y);
}
public sealed record DailyGap(double Start,double End)
{
    public double Length=>End-Start;
    public UavMagCanonicalSample? First {get;set;}
    public UavMagCanonicalSample? Last {get;set;}
    public DateTime? From {get;set;}
    public DateTime? To {get;set;}
    public bool Confirmed {get;set;}
}
public sealed class DailyLine(PlannedSurveyLineTask task,DailyPoint a,DailyPoint b)
{
    public PlannedSurveyLineTask Task=>task;
    public string Name=>string.IsNullOrEmpty(task.PartitionCode)?task.LineName:task.PartitionCode+"-"+task.LineName;
    public double Length {get;}=a.Distance(b);
    public DailyPoint At(double s)=>new(a.X+(b.X-a.X)*s/Length,a.Y+(b.Y-a.Y)*s/Length);
    public List<CoverageInterval> Previous {get;}=[];
    public List<CoverageInterval> Today {get;}=[];
    public List<DailyGap> Gaps {get;}=[];
    public double Covered(IEnumerable<CoverageInterval> ranges)=>SurveyCoverage.Union(ranges).Sum(r=>r.End-r.Start)*Length;
    public double Total=>Covered(Previous.Concat(Today));
    public double Added=>Total-Covered(Previous);
    public bool Reverse {get;private set;}
    public double Station(DailyGap g)=>Reverse?Length-g.End:g.Start;
    private readonly List<(double Meter,UavMagCanonicalSample Sample)> evidence=[];
    public void Trace(Func<DateTimeOffset,DateTime> local)
    {
        foreach(var gap in Gaps){
            UavMagCanonicalSample? Near(double m)=>evidence.Where(p=>Math.Abs(p.Meter-m)<.1).OrderBy(p=>Math.Abs(p.Meter-m)).Select(p=>p.Sample).FirstOrDefault();
            gap.First=Near(Reverse?gap.End:gap.Start);gap.Last=Near(Reverse?gap.Start:gap.End);
            if(gap.First is {} x && gap.Last is {} y && x.SourceFile==y.SourceFile && x.TimestampUtc<y.TimestampUtc){
                gap.From=local(x.TimestampUtc);gap.To=local(y.TimestampUtc);
            }
        }
    }
    public int TodayPoints=>evidence.Count;
    private readonly List<double> offsets=[];
    public double CrossTrackP95 => offsets.Count==0 ? 0 : offsets.Order().ElementAt((int)Math.Ceiling(.95*offsets.Count)-1);
    public double PriorGap=>LargestGap(Previous);
    public double MaxGap=>LargestGap(Previous.Concat(Today));
    private double LargestGap(IEnumerable<CoverageInterval> ranges)
    {
        double last=0, longest=0;
        foreach(var part in SurveyCoverage.Union(ranges)){
            longest=Math.Max(longest,part.Start-last);
            last=part.End;
        }
        return Math.Max(longest,1-last)*Length;
    }
    public void Finish()
    {
        if(Today.Count==0)return;
        double last=0;
        foreach(var part in SurveyCoverage.Union(Previous.Concat(Today))){
            if((part.Start-last)*Length>10)Gaps.Add(new(last*Length,part.Start*Length));
            last=part.End;
        }
        if((1-last)*Length>10)Gaps.Add(new(last*Length,Length));
    }
    private void AppendStations(List<double> part,List<CoverageInterval> target)
    {
        if(part.Count==0)return;
        part.Sort();
        double start=part[0]<=10?0:part[0];
        for(int j=1;j<part.Count;j++)
            if(part[j]-part[j-1]>10){
                target.Add(new(start/Length,part[j-1]/Length));start=part[j];
            }
        target.Add(new(start/Length,part[^1]>=Length-10?1:part[^1]/Length));
    }

    // Already assigned output points only. Never fill missing stations from another task.
    public void MeasureExport(IEnumerable<DailyPoint> points)
    {
        if(Length<1)return;
        double ux=(b.X-a.X)/Length,uy=(b.Y-a.Y)/Length;
        var stations=new List<double>();
        foreach(var p in points)
        {
            double x=p.X-a.X,y=p.Y-a.Y,s=x*ux+y*uy;
            if(Math.Abs(x*uy-y*ux)<=10 && s>=-10 && s<=Length+10)
                stations.Add(Math.Clamp(s,0,Length));
        }
        AppendStations(stations,Today);
        Finish();
    }

    public void Match(DailyPoint[] pts,UavMagCanonicalSample[] samples,bool today,double tolerance)
    {
        double ux=(b.X-a.X)/Length,uy=(b.Y-a.Y)/Length;
        var distances=new List<double>();var part=new List<double>();var links=new List<(double,UavMagCanonicalSample)>();
        int last=-100;
        void Emit()
        {
            if(part.Count>=10 && part.Max()-part.Min()>=Math.Min(250,Length*.55))
            {
                if(today){Reverse=part[^1]<part[0];evidence.AddRange(links);offsets.AddRange(distances);}
                AppendStations(part,today?Today:Previous);
            }
            part.Clear();links.Clear();distances.Clear();
        }
        for(int j=0;j<pts.Length;j++)
        {
            var p=pts[j];double x=p.X-a.X,y=p.Y-a.Y;
            if(Math.Abs(x*uy-y*ux)>tolerance)continue;
            double s=x*ux+y*uy;
            if(s< -10 || s>Length+10)continue;
            var l=pts[Math.Max(0,j-12)];var h=pts[Math.Min(pts.Length-1,j+12)];
            double dx=h.X-l.X,dy=h.Y-l.Y,along=Math.Abs(dx*ux+dy*uy);
            if(along<=4 || Math.Abs(dx*uy-dy*ux)>.5*along)continue;
            if(samples[j].SourceRecord-last>32)Emit();
            distances.Add(Math.Abs(x*uy-y*ux));
            part.Add(Math.Clamp(s,0,Length));links.Add((part[^1],samples[j]));last=samples[j].SourceRecord;
        }
        Emit();
    }
}


public static class FieldIntervalCoverage
{
    public const string Version="field-interval-v3-gpssta";
    public static HashSet<(string File,int Record)> Quarantined(IEnumerable<UavMagCanonicalSample> samples,
        Func<DateTimeOffset,DateTime>? observationDate=null,DateTime? date=null,List<string>? notes=null)
    {
        // A T flag can precede magnetic recovery. Quarantine only gross transition values after failure.
        var transition=new HashSet<(string,int)>();
        foreach(var source in samples.GroupBy(p=>p.SourceFile)){
            var rows=source.OrderBy(p=>p.SourceRecord).ToArray();
            // A zero on a distant axis is an invalid fix. Preserve genuine crossings of 0°.
            bool awayX=rows.Any(p=>Math.Abs(p.Longitude??0)>1) && !rows.Any(p=>Math.Abs(p.Longitude??0) is >0 and <.5);
            bool awayY=rows.Any(p=>Math.Abs(p.Latitude??0)>1) && !rows.Any(p=>Math.Abs(p.Latitude??0) is >0 and <.5);
            bool nearOrigin=rows.Any(p=>p.Longitude is >-.5 and <.5 && p.Latitude is >-.5 and <.5 &&
                (p.Longitude!=0 || p.Latitude!=0));
            foreach(var p in rows)
                if((p.Longitude==0 && (awayX || (p.Latitude==0 && !nearOrigin))) || (p.Latitude==0 && awayY) ||
                    p.SensorStatus is "F" or "FAIL" || p.GpsStatus=="0" || p.Signal==0)
                    transition.Add((source.Key,p.SourceRecord));
            for(int j=1;j<rows.Length;j++){
                if(rows[j-1].SensorStatus!="F" || rows[j].SensorStatus!="T")continue;
                var around=rows.Skip(j).Take(24).Where(p=>p.SensorStatus=="T" && p.Signal!=0 && p.MagneticFieldNt.HasValue)
                    .Select(p=>p.MagneticFieldNt!.Value).Order().ToArray();
                if(around.Length<8)continue;
                double med=around[around.Length/2];
                for(int k=j;k<Math.Min(j+8,rows.Length);k++){
                    if(rows[k].MagneticFieldNt is double m && Math.Abs(m-med)<=Math.Max(1000,Math.Abs(med)*.2) && rows[k].Signal!=0)break;
                    transition.Add((source.Key,rows[k].SourceRecord));
                    if(observationDate?.Invoke(rows[k].TimestampUtc)==date)notes?.Add($"恢复过渡隔离 · {Path.GetFileName(source.Key)} 记录 {rows[k].SourceRecord} · {rows[k].MagneticFieldNt} nT");
                }
            }
        }
        return transition;
    }

    public static DailyLine[] Compute(FieldRouteSnapshot route,FieldMagFolderAnalysis data,DateTime date,
        TimeZoneInfo zone,double cm,List<string>? notes=null)
    {
        DailyPoint Project(GeoCoordinate c)=>DailyPoint.Project(c.Longitude,c.Latitude,cm);
        var lines=route.SurveyLines.Where(t=>!t.IsQualityRepeat).Select(t=>new DailyLine(t,Project(t.Start),Project(t.End))).ToArray();
        if(lines.Length==0 || lines.Any(l=>l.Length<1))throw new InvalidDataException("请核对测线端点。");
        DateTime Local(DateTimeOffset t)=>TimeZoneInfo.ConvertTime(t,zone).DateTime;
        var transition=Quarantined(data.UavSamples,t=>Local(t).Date,date.Date,notes);
        var all=data.UavSamples.Where(p=>!transition.Contains((p.SourceFile,p.SourceRecord)) &&p.Longitude is >=-180 and <=180 && p.Latitude is >=-90 and <=90 &&
            p.GpsStatus!="0" && p.SensorStatus!="F" && p.Signal!=0 &&
            p.MagneticFieldNt is double mag && double.IsFinite(mag) && mag!=0).GroupBy(p=>(p.SourceFile,Day:Local(p.TimestampUtc).Date));
        foreach(var group in all.Where(g=>g.Key.Day<=date.Date))
        {
            var items=group.OrderBy(p=>p.SourceRecord).ToArray();
            var pts=items.Select(p=>DailyPoint.Project(p.Longitude!.Value,p.Latitude!.Value,cm)).ToArray();

            foreach(var l in lines)l.Match(pts,items,group.Key.Day==date.Date,10);
        }
        foreach(var l in lines){l.Finish();l.Trace(Local);}
        return lines;
    }
}
