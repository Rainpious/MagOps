namespace MagOps.Reporting;

public record TrialPeak(string Name, double Frequency, int Windows, int Hits, double MedianAmplitude, double MedianRatio)
{
    // Diagnostic only. Local spectral contrast, never an instrument grade.
    public static TrialPeak[] Inspect(IReadOnlyList<TrialRow> source,long step,double? stationSeconds)
    {
        double rate=TimeSpan.TicksPerSecond/(double)step;
        if(rate<1 || rate>200)return [];
        int size=(int)Math.Round(160*rate);
        var probes=new List<(string Label,double Hz)>{("10点 · 三次",rate*.3),("10点 · 四次",rate*.4)};
        if(stationSeconds>0 && 1/stationSeconds<rate/2)probes.Add(("地面站节拍",1/stationSeconds.Value));
        var amplitudes=probes.Select(_=>new List<double>()).ToArray();
        var ratios=probes.Select(_=>new List<double>()).ToArray();
        var window=Enumerable.Range(0,size).Select(i=>.5-.5*Math.Cos(2*Math.PI*i/(size-1))).ToArray();
        var values=new double[size];
        int length=0;
        for(int i=0;i<source.Count;i++)
        {
            var r=source[i];
            if(r.Mag==null || r.Coarse && r.Estimate==null){length=0;continue;}
            if(length>0 && (r.Coarse?!OpticalClock.Continuous(source[i-1],r):
                r.Segment!=source[i-1].Segment || (r.Time-source[i-1].Time).Ticks!=step))length=0;
            values[length++]=r.Mag.Value;
            if(length<size)continue;
            length=0;
            double avg=values.Average();
            for(int j=0;j<size;j++)values[j]=(values[j]-avg)*window[j];
            double Amp(double bin)
            {
                double k=2*Math.Cos(2*Math.PI*bin/size),a=0,b=0;
                foreach(double x in values){double next=x+k*a-b;b=a;a=next;}
                return 4*Math.Sqrt(Math.Max(0,a*a+b*b-k*a*b))/(size-1);
            }
            for(int j=0;j<probes.Count;j++)
            {
                double bin=probes[j].Hz*size/rate;
                if(bin<=6 || bin+6>=size/2d)continue;
                var background=Enumerable.Range(-6,13).Where(k=>Math.Abs(k)>=2).Select(k=>Amp(bin+k)).Order().ToArray();
                double amp=Amp(bin);
                amplitudes[j].Add(amp);
                ratios[j].Add(amp/Math.Max(1e-10,(background[4]+background[5])/2));
            }
        }
        static double Median(List<double> a){a.Sort();return (a[(a.Count-1)/2]+a[a.Count/2])/2;}
        return probes.Select((p,i)=>ratios[i].Count==0?null:new TrialPeak(p.Label,p.Hz,ratios[i].Count,
            ratios[i].Count(x=>x>4),Median(amplitudes[i]),Median(ratios[i]))).OfType<TrialPeak>().ToArray();
    }
}
