using MagOps.Infrastructure.Services;
using MagOps.Core.Analysis;

namespace MagOps.Reporting;

public record PairStats(int Count,double? Mean,double? Sd,double? Range,int Alerts);
public record PairSummary(PairStats Nearest,PairStats Centered,int Days,int Seconds,bool Fitted);
public record PairDetail(TrialRow Station,TrialRow? Air,double? Delta,double? AverageDelta,int Count,int? First,int? Last,string Reason);

public static class PairAnalysis
{
    // Only available to the paired trial. Never replace source clocks in production data.
    internal static TrialSource Fit(string path,string hash,int offset,IReadOnlyList<UavClockReading> input)
    {
        if(input.Count<125 || input.Any(r=>r.RawOffsetText.Length>0 || r.SourceDateTime?.Ticks%TimeSpan.TicksPerSecond>0))
            throw new InvalidDataException("无法确认整秒光泵时间格式。");
        var zone=TimeSpan.FromHours(offset);
        var rows=input.Select(o=>new TrialRow(o.SourceDateTime is {} t ?
            new DateTimeOffset(DateTime.SpecifyKind(t,DateTimeKind.Unspecified),zone).ToUniversalTime():DateTimeOffset.MinValue,
            o.MagneticFieldNt is double m && double.IsFinite(m)?m:null,o.SourceLine,o.SourceRecord)
            {Coarse=true,RawStamp=o.RawDateText+" "+o.RawTimeText}).ToArray();
        var anchors=rows.Select((r,i)=>(r,i)).Where(z=>z.r.Time!=DateTimeOffset.MinValue &&
            z.r.Time.ToOffset(zone).TimeOfDay!=TimeSpan.Zero).ToArray();
        if(anchors.Length<rows.Length*.95)throw new InvalidDataException("可靠整秒锚点不足，无法推算。");
        var origins=anchors.Select(z=>z.r.Time.UtcTicks-z.i*OpticalClock.Step).Order().ToArray();
        long origin=(origins[(origins.Length-1)/2]+origins[origins.Length/2])/2+TimeSpan.TicksPerSecond/2;
        DateTimeOffset Epoch(int i)=>new(origin+i*OpticalClock.Step,TimeSpan.Zero);
        var stable=anchors.Where(z=>Math.Abs((z.r.Time.AddSeconds(.5)-Epoch(z.i)).TotalSeconds)<=.85).ToArray();
        if(stable.Length<anchors.Length*.99)throw new InvalidDataException("128 ms 拟合残差过大，请分段核对。");
        foreach(var (left,right) in stable.Zip(stable.Skip(1)))
        {
            if(right.i-left.i>16)continue;
            for(int i=left.i;i<=right.i;i++)
            {
                if(i>0 && (rows[i].Line!=rows[i-1].Line+1 || rows[i].Record!=rows[i-1].Record+1))
                    throw new InvalidDataException($"第 {rows[i].Line} 行前记录中断，请分段核对。");
                rows[i]=rows[i] with {Estimate=Epoch(i)};
            }
        }
        if(ReportSnapshotBuilder.Hash(path)!=hash)throw new IOException("来源变化，请重新导入。");
        return new(path,hash,offset,rows,OpticalClock.Step){Fitted=true};
    }

    public static StaticSurvey Compare(TrialSource air,TrialSource ground,DateTimeOffset start,DateTimeOffset end,int days,int seconds)
    {
        if(end<=start)throw new InvalidDataException("检查 UTC 时段。");
        var a=air.Rows.Where(r=>!r.Coarse || r.Estimate.HasValue).ToArray();
        var step=air.Step;
        long limit=air.Recovered?680000:step/2;
        var picks=new List<TrialPick>();
        var details=new List<PairDetail>();
        int pos=0,l=0,h=0;
        foreach(var b in ground.Rows)
        {
            var t=b.Time.AddDays(days).AddSeconds(seconds);
            if(t<start || t>end)continue;
            while(pos+1<a.Length && a[pos+1].Effective<=t)pos++;
            int k=pos;
            if(k+1<a.Length && (a[k+1].Effective-t).Duration()<(a[k].Effective-t).Duration())k++;
            var r=a[k];
            bool match=Math.Abs((r.Effective-t).Ticks)<=limit;
            double? d=match?r.Mag-b.Mag:null;
            var begin=t.AddSeconds(-.5);var finish=t.AddSeconds(.5);
            while(l<a.Length && a[l].Effective<begin)l++;
            h=Math.Max(h,l);
            while(h<a.Length && a[h].Effective<=finish)h++;
            bool Continuous(int j)=>air.Recovered?OpticalClock.Continuous(a[j-1],a[j]):
                a[j].Segment==a[j-1].Segment && a[j].Record==a[j-1].Record+1 && (a[j].Time-a[j-1].Time).Ticks==step;
            bool full=h-l>=2 && (a[l].Effective==begin || l>0 && Continuous(l)) &&
                (a[h-1].Effective==finish || h<a.Length && Continuous(h));
            double sum=0;
            for(int j=l;j<h && full;j++)
            {
                if(a[j].Mag is not double v || j>l && !Continuous(j))full=false;
                else sum+=v;
            }
            double? avg=full?sum/(h-l)-b.Mag:null;
            string reason=!match?"时差超限":d==null?"磁场缺值":"";
            if(!full)reason+=" 窗口不完整";
            details.Add(new(b,match?r:null,d,avg,h-l,h>l?a[l].Line:null,h>l?a[h-1].Line:null,reason.Trim()));
            if(match)picks.Add(new(details.Count-1,t,r,b,d));
        }
        var data=details.ToArray();
        int[] alerts=new int[2];
        for(int i=0;i<data.Length;i++)
        {
            var row=data[i];int radius=(int)(30/ground.Seconds);
            if(radius<1 || i<radius || i+radius>=data.Length)continue;
            var group=data[(i-radius)..(i+radius+1)];
            if(group.Any(x=>x.Station.Segment!=row.Station.Segment) ||
               group.Where((x,j)=>(x.Station.Time-row.Station.Time).Ticks!=(j-radius)*ground.Step).Any())continue;
            for(int mode=0;mode<2;mode++)
            {
                var values=group.Select(x=>mode==0?x.Delta:x.AverageDelta).OfType<double>().ToArray();
                if(values.Length!=group.Length || Math.Abs(values[radius]-values.Order().ElementAt(radius))<=.3)continue;
                alerts[mode]++;
                data[i]=data[i] with {Reason=(data[i].Reason+(mode==0?" 最近点偏离":" 均值偏离")).Trim()};
            }
        }
        PairStats Stats(IEnumerable<double?> values,int mode)
        {
            var v=values.OfType<double>().ToArray();
            return new(v.Length,v.Length>0?v.Average():null,v.Length>1?MagneticNoiseMath.SampleStandardDeviation(v):null,
                v.Length>1?v.Max()-v.Min():null,alerts[mode]);
        }
        var summary=new PairSummary(Stats(data.Select(x=>x.Delta),0),Stats(data.Select(x=>x.AverageDelta),1),days,seconds,air.Fitted);
        return new(picks.ToArray(),[],null,summary.Nearest.Range,data.Count(x=>x.Delta==null || x.AverageDelta==null))
            {TargetCount=data.Length,Comparison=summary,Details=data};
    }
}
