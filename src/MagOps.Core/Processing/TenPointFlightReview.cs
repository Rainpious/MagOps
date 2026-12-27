namespace MagOps.Core.Processing;

/// <summary>Shape training uses only other UTC dates. Phase and acceptance always use the static reference.</summary>
public static class TenPointFlightReview
{
    public sealed record Input(DateOnly Day,int FirstRecord,int Phase,double[] Raw);
    public sealed record Template(DateOnly HeldOut,int TrainingDays,int TrainingBlocks,int Residuals,double[] Values);

    public static Dictionary<DateOnly,Template> Estimate(IEnumerable<Input> blocks,CancellationToken token=default)
    {
        var counts=new SortedDictionary<DateOnly,int>();
        var bins=Enumerable.Range(0,10).Select(_=>new List<(DateOnly Day,double Value)>()).ToArray();
        foreach (var block in blocks)
        {
            token.ThrowIfCancellationRequested();
            var raw=block.Raw;
            if (raw.Length!=TenPointReview.BlockLength || block.Phase is <0 or >9 || block.FirstRecord<1 ||
                raw.Any(x=>!double.IsFinite(x))) throw new ArgumentException("实飞模板须使用完整、已锁相的连续块。");
            counts[block.Day]=counts.GetValueOrDefault(block.Day)+1;
            for(int i=5;i<raw.Length-5;i++)
            {
                // 11-point centered average, half weight at each end. Subtract the center
                // first to retain precision on top of a large background field.
                double residual=0;
                for(int k=-5;k<=5;k++) residual+=(raw[i]-raw[i+k])*(Math.Abs(k)==5?.05:.1);
                int phase=((block.FirstRecord-1)%10+i+10-block.Phase)%10;
                bins[phase].Add((block.Day,residual));
            }
        }
        if(counts.Count<2)return [];
        foreach(var bin in bins)bin.Sort((a,b)=>a.Value.CompareTo(b.Value));
        var result=new Dictionary<DateOnly,Template>();
        int total=counts.Values.Sum();
        foreach(var (day,count) in counts)
        {
            token.ThrowIfCancellationRequested();
            var values=new double[10];
            for(int i=0;i<10;i++)
            {
                var bin=bins[i];
                int n=bin.Count(r=>r.Day!=day);
                int pos=0;
                foreach(var item in bin)
                {
                    if(item.Day==day)continue;
                    if(pos==(n-1)/2)values[i]=item.Value;
                    if(pos++==n/2){values[i]=(values[i]+item.Value)*.5;break;}
                }
            }
            double center=values.Average();
            for(int i=0;i<10;i++)values[i]-=center;
            if(values.Any(x=>!double.IsFinite(x)) || values.Max()-values.Min()<1e-9) return [];
            result.Add(day,new(day,counts.Count-1,total-count,(total-count)*(TenPointReview.BlockLength-10),values));
        }
        return result;
    }
}
