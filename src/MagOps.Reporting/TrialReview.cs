namespace MagOps.Reporting;

public sealed record TrialExclusion(DateTimeOffset StartUtc,DateTimeOffset EndUtc,string Reason)
{
    public bool Includes(DateTimeOffset t) => t>=StartUtc && t<=EndUtc;
}

public sealed record TrialExclusionCount(TrialExclusion Interval,int Primary,int Ground);

public sealed record TrialReview(TrialExclusionCount[] Intervals,int BeforeMatches,int BeforeWindows,
    double? BeforeNoise,PairSummary? BeforePair)
{
    public string Description => $"人工排除 {Intervals.Length} 段，时段与原因见静态试验工作簿";

    public static TrialSource Apply(TrialSource source,IReadOnlyList<TrialExclusion> intervals,int days=0,int seconds=0)
    {
        if(intervals.Count==0)return source;
        var rows=source.Rows.Select(r=>
        {
            if(r.Mag==null || (r.Coarse && !r.Estimate.HasValue))return r;
            var t=r.Effective.AddDays(days).AddSeconds(seconds);
            return intervals.Any(x=>x.Includes(t)) ? r with {Mag=null} : r;
        }).ToArray();
        return source with { Rows=rows };
    }

    public static void Validate(IReadOnlyList<TrialExclusion> intervals,DateTimeOffset start,DateTimeOffset end)
    {
        DateTimeOffset? last=null;
        foreach(var x in intervals.OrderBy(x=>x.StartUtc))
        {
            if(x.StartUtc<start || x.EndUtc>end || x.StartUtc>x.EndUtc || string.IsNullOrWhiteSpace(x.Reason))
                throw new InvalidDataException("排除区间须在试验范围内，起止时刻有序且填写原因。");
            if(last.HasValue && x.StartUtc<=last.Value)
                throw new InvalidDataException("人工排除按闭区间记录，请合并重叠时段。");
            last=x.EndUtc;
        }
    }

    public static StaticSurvey Compute(TrialSource primary,TrialSource? ground,DateTimeOffset start,
        DateTimeOffset end,long step,int days,int seconds,IReadOnlyList<TrialExclusion> intervals)
    {
        StaticSurvey Run(TrialSource a,TrialSource? b) => b!=null
            ? PairAnalysis.Compare(a,b,start,end,days,seconds)
            : StaticSurvey.Compute(a.Rows.Where(r=>(!a.Fitted||r.Estimate.HasValue) &&
                r.Effective>=start && r.Effective<=end).ToArray(),start,end,step);
        if(intervals.Count==0)return Run(primary,ground);
        Validate(intervals,start,end);
        var counts=new List<TrialExclusionCount>();
        foreach(var x in intervals.OrderBy(x=>x.StartUtc))
        {
            int a=primary.Rows.Count(r=>r.Mag.HasValue && (!r.Coarse||r.Estimate.HasValue) && x.Includes(r.Effective));
            int b=ground?.Rows.Count(r=>r.Mag.HasValue && x.Includes(r.Time.AddDays(days).AddSeconds(seconds)))??0;
            if(a+b==0)throw new InvalidDataException("排除区间内没有有效观测，请检查校正后的 UTC。");
            counts.Add(new(x,a,b));
        }
        var before=Run(primary,ground);
        var after=Run(Apply(primary,intervals),ground==null?null:Apply(ground,intervals,days,seconds));
        return after with
        {
            Review=new(counts.ToArray(),before.Picks.Count(p=>p.Value!=null),before.Windows.Length,before.Noise,before.Comparison)
        };
    }
}
