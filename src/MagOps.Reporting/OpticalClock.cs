using MagOps.Core.Analysis;

namespace MagOps.Reporting;

/// <summary>Conditional on seconds being truncated. Never rewrites the acquisition clock.</summary>
public static class OpticalClock
{
    public const long Step = 128 * TimeSpan.TicksPerMillisecond;
    const long Block = 16 * TimeSpan.TicksPerSecond;
    public const string Method = "整秒截断假设 · 16 s / 125 点相位中值 · 非实测亚秒";

    public static TrialRow[] Recover(IReadOnlyList<TrialRow> input)
    {
        var output = input.Select(r => r with { Coarse=true, Estimate=null }).ToArray();
        int valid=0;
        for(int i=0;i<output.Length;i++)
        {
            if(output[i].Time.UtcTicks%TimeSpan.TicksPerSecond!=0 ||
                i>0 && output[i].Time<output[i-1].Time)
                throw new InvalidDataException($"原始行 {output[i].Line} 混合精度或逆序，不能按整秒恢复。");
        }
        for(int first=0, next;first<output.Length;first=next)
        {
            var epoch=output[first].Time.UtcTicks/Block*Block;
            next=first+1;
            while(next<output.Length && output[next].Time.UtcTicks<epoch+Block && output[next].Segment==output[first].Segment)next++;
            if(next-first!=125)continue;
            long lower=0, upper=TimeSpan.TicksPerSecond;
            for(int i=first;i<next;i++)
            {
                if(i>first && output[i].Record!=output[i-1].Record+1){upper=0;break;}
                long residual=output[i].Time.UtcTicks-epoch-(i-first)*Step;
                lower=Math.Max(lower,residual);
                upper=Math.Min(upper,residual+TimeSpan.TicksPerSecond);
            }
            if(lower>=upper)continue;
            for(int i=first;i<next;i++)
                output[i]=output[i] with { Estimate=new DateTimeOffset(epoch+(lower+upper)/2+(i-first)*Step,TimeSpan.Zero) };
            valid++;
        }
        if(valid==0)throw new InvalidDataException("重复时标不符合 16 秒 125 点节拍。原始行保留，请核对设备和数据区间。");
        return output;
    }

    public static bool Continuous(TrialRow a, TrialRow b)
    {
        if(!a.Estimate.HasValue || !b.Estimate.HasValue || a.Segment!=b.Segment || b.Record!=a.Record+1)return false;
        long dt=(b.Effective-a.Effective).Ticks;
        return dt==Step || a.Time.UtcTicks/Block!=b.Time.UtcTicks/Block &&
            Math.Abs(dt-Step)==8*TimeSpan.TicksPerMillisecond;
    }

    internal static StaticSurvey Compute(IReadOnlyList<TrialRow> rows,DateTimeOffset start,DateTimeOffset end,
        long step,IReadOnlyList<TrialRow>? other)
    {
        var air=rows.Where(r=>r.Estimate.HasValue && r.Effective>=start && r.Effective<=end).ToArray();
        var picks=new List<TrialPick>();
        var windows=new List<TrialWindow>();
        int breaks=0;
        if(other!=null)
        {
            int j=0;
            var anchor=other.FirstOrDefault(x=>x.Time>=start)?.Time??start;
            foreach(var station in other)
            {
                if(station.Time<start || station.Time>end || (station.Time-anchor).Ticks%step!=0)continue;
                while(j+1<air.Length && air[j+1].Effective<=station.Time)j++;
                if(j>=air.Length)break;
                if(j+1<air.Length && (air[j+1].Effective-station.Time).Duration()<(air[j].Effective-station.Time).Duration())j++;
                if((air[j].Effective-station.Time).Duration().Ticks>68*TimeSpan.TicksPerMillisecond)continue;
                picks.Add(new((station.Time-anchor).Ticks/step,station.Time,air[j],station,air[j].Mag-station.Mag));
                j++;
            }
            var values=picks.Select(p=>p.Value).OfType<double>().ToArray();
            return new(picks.ToArray(),[],null,values.Length>1?values.Max()-values.Min():null,0)
                {TargetCount = anchor>end?0:(end-anchor).Ticks/step+1};
        }
        // Native sequence only. A nominal 512 ms stride cannot represent a 500 ms trial.
        if(step!=Step)return new([],[],null,null,0);
        int length=0;
        for(int i=0;i<air.Length;i++)
        {
            var r=air[i];
            if(i>0 && !Continuous(air[i-1],r)){breaks++;length=0;}
            length=r.Mag.HasValue?length+1:0;
            picks.Add(new(i,r.Effective,r,null,r.Mag));
            if(length>=5)windows.Add(new(i-4,MagneticNoiseMath.FourthDifference(air[i-4].Mag!.Value,
                air[i-3].Mag!.Value,air[i-2].Mag!.Value,air[i-1].Mag!.Value,r.Mag!.Value)));
        }
        return new(picks.ToArray(),windows.ToArray(),windows.Count<2?null:
            MagneticNoiseMath.SampleStandardDeviation(windows.Select(w=>w.D4/16)),null,breaks)
            {TargetCount=rows.LongCount(r=>r.Effective>=start && r.Effective<=end)};
    }
}
