using MagOps.Core.Analysis;

namespace MagOps.Core.Processing;

/// <summary>Instrument-specific ten-record component. Candidate offsets never modify working observations.</summary>
public static class TenPointReview
{
    public const int BlockLength = 402;
    public sealed record Block(int FirstPhase, int SecondPhase, double FirstScore, double SecondScore,
        string Decision, double BeforeNt, double? CandidateNt)
    {
        public bool Accepted => Decision=="LOCKED";
    }

    public static double[] Fold(IReadOnlyList<double> field)
    {
        if (field.Count < 1000 || field.Count%10!=0 || field.Any(x=>!double.IsFinite(x)))
            throw new ArgumentException("静态段须连续，至少 1000 点，点数为 10 的整数倍。");
        var bins=new double[10];
        double center=field.Average();
        for(int i=0;i<field.Count;i++) bins[i%10]+=(field[i]-center)/(field.Count/10);
        if (bins.Max()-bins.Min()<1e-9) throw new InvalidDataException("静态段缺少可分辨的十点分量。");
        return bins;
    }

    public static double Offset(int sourceRecord, int phase, IReadOnlyList<double> template)
    {
        if (sourceRecord<=0 || phase is <0 or >9 || template.Count!=10) throw new ArgumentOutOfRangeException();
        return -template[((sourceRecord-1)%10+10-phase)%10];
    }

    public static Block Inspect(double[] raw,int firstRecord,double[] template)
    {
        if (raw.Length!=BlockLength || firstRecord<=0 || firstRecord>int.MaxValue-BlockLength ||
            template.Length!=10 || raw.Concat(template).Any(x=>!double.IsFinite(x)) || Math.Abs(template.Average())>1e-7)
            throw new ArgumentException("需要连续 402 个原始观测和零均值十点模板。");
        var reference=Enumerable.Range(0,10).Select(k=>template[(k+9)%10]-2*template[k]+template[(k+1)%10]).ToArray();
        double norm=Math.Sqrt(reference.Sum(x=>x*x));
        if (norm<1e-9)throw new InvalidDataException("模板无有效变化。");
        (int Phase,double Score) Fit(int start)
        {
            var folded=new double[10];
            var values=new double[20];
            for(int k=0;k<10;k++)
            {
                for(int j=0;j<20;j++)
                {
                    int i=start+10*j+k;
                    values[j]=raw[i-1]-2*raw[i]+raw[i+1];
                }
                Array.Sort(values);
                folded[(firstRecord-1+start+k)%10]=(values[9]+values[10])/2;
            }
            double mean=folded.Average();
            double length=Math.Sqrt(folded.Sum(x=>(x-mean)*(x-mean)));
            if(length<1e-9)return (-1,0);
            var scores=new double[10];
            for(int p=0;p<10;p++)
                for(int k=0;k<10;k++)scores[p]+=(folded[k]-mean)*reference[(k+10-p)%10]/(length*norm);
            int phase=Array.IndexOf(scores,scores.Max());
            if(scores.Count(x=>x>=scores[phase]-1e-10)>1)return (-1,0);
            return (phase,Math.Clamp(scores[phase],-1,1));
        }
        static double Noise(double[] v)=>MagneticNoiseMath.SampleStandardDeviation(
            Enumerable.Range(4,v.Length-4).Select(i=>MagneticNoiseMath.FourthDifference(v[i-4],v[i-3],v[i-2],v[i-1],v[i])))!.Value/Math.Sqrt(70);
        var a=Fit(1);
        var b=Fit(201);
        string decision=a.Score<=.8 || b.Score<=.8 ? "LOW_SCORE" : a.Phase!=b.Phase ? "PHASE_CONFLICT" : "LOCKED";
        return new(a.Phase,b.Phase,a.Score,b.Score,decision,Noise(raw),
            decision=="LOCKED"?Noise(raw.Select((x,i)=>x+Offset(firstRecord+i,a.Phase,template)).ToArray()):null);
    }
}
