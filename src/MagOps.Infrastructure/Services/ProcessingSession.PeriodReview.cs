using System.Globalization;
using System.Text;
using MagOps.Core.Processing;
using MagOps.Infrastructure.Storage;

namespace MagOps.Infrastructure.Services;

public sealed record PeriodReviewResult(string Directory,int Total,int Matched,int LockedBlocks,int SkippedPoints,
    double? BeforeNt,double? CandidateNt)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FlightComparison? CrossDay {get;init;}
}
public sealed record FlightComparison(double? FlightNt,string Method,TenPointFlightReview.Template[] Templates);

public sealed partial class ProcessingSession
{
    private readonly record struct OpticalKey(DateTime Time,double Lon,double Lat,double Mag);
    private sealed record OpticalPoint(OpticalKey Key,int Record,int PhysicalLine,bool Good);
    private static IEnumerable<OpticalPoint> OpticalFile(string path,CancellationToken token)
    {
        using var reader=new StreamReader(path);
        if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(reader.ReadLine()?.Trim() ?? ""))) != "FBCB657D0B31F4C6C445034D137280E2D188F6436393B78176E4DFF446DD8419" ||
            reader.ReadLine()?.Trim()!="UTCData UTCTime GPSSta Satellite Longitude Latitude Altitude LaserAltimeter Mag Signal Senser_sta")
            throw new InvalidDataException("当前只读对照限已核实的 指定仪器 v5.0 原始整秒文件。");
        int record=0,line=2;
        while(reader.ReadLine() is {} text)
        {
            token.ThrowIfCancellationRequested();
            line++;
            if(string.IsNullOrWhiteSpace(text))continue;
            var f=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(f.Length!=11 || !DateTime.TryParseExact(f[0]+" "+f[1],"yyyy/MM/dd HH:mm:ss",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
                throw new InvalidDataException($"无法核实 {Path.GetFileName(path)} 原始行 {line}。");
            var key=new OpticalKey(time,ParseNumber(f[4]),ParseNumber(f[5]),ParseNumber(f[8]));
            yield return new(key,++record,line,f[10]=="T" && ParseNumber(f[9])>0 && double.IsFinite(key.Mag) && key.Mag>0);
        }
    }

    public PeriodReviewResult ReviewTenPoint(string stationary,DateTime startUtc,DateTime endExclusive,
        IReadOnlyList<string> flights,CancellationToken token=default,bool compareFlight=false)
    {
        CheckSource(token);
        flights=flights.ToArray();
        if(!new[]{"DateUtc","TimeUtc","RawMagNt","Longitude","Latitude","LinePass","MagOpsSegment"}.All(Source.Columns.Contains))
            throw new InvalidDataException("请使用含原始总场、UTC、经纬度、趟次和连续段的标准处理表。");
        if(flights.Count==0 || endExclusive<=startUtc || startUtc.Ticks%TimeSpan.TicksPerSecond!=0 ||
            endExclusive.Ticks%TimeSpan.TicksPerSecond!=0)throw new InvalidDataException("请选实飞原件并指定整秒静态时段。");
        string hash=FileHash(stationary,token);
        var sample=OpticalFile(stationary,token).Where(x=>x.Key.Time>=startUtc&&x.Key.Time<endExclusive).ToArray();
        if(sample.Length<1000 || sample.Length%10!=0 || sample[0].Key.Time!=startUtc ||
            sample[^1].Key.Time!=endExclusive.AddSeconds(-1) || sample.Any(x=>!x.Good) ||
            sample.Zip(sample.Skip(1)).Any(x=>x.Second.Record!=x.First.Record+1 ||
                (x.Second.Key.Time-x.First.Key.Time).TotalSeconds is <0 or >1) ||
            sample.GroupBy(x=>x.Key.Time).Any(g=>g.Count() is <7 or >8) ||
            sample.Length*128!=(endExclusive-startUtc).TotalMilliseconds)
            throw new InvalidDataException("静态窗口需覆盖完整整秒，7–8 点/秒，128 ms 等效点数且为 10 的倍数，状态 T，信号有效。");
        var template=TenPointReview.Fold(sample.Select(x=>x.Key.Mag).ToArray());
        var originals=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var hashes=new HashSet<string>(StringComparer.OrdinalIgnoreCase){hash};
        var matches=new Dictionary<OpticalKey,(int File,OpticalPoint? Point)>();
        for(int i=0;i<flights.Count;i++)
        {
            string file=flights[i],digest=FileHash(file,token);
            if(!hashes.Add(digest))throw new InvalidDataException("静态与实飞文件不得重复。");
            originals.Add(file,digest);
            foreach(var item in OpticalFile(file,token))
                if(!matches.TryAdd(item.Key,(i,item)))matches[item.Key]=(-1,null);
        }
        OpticalKey Key(InputRow r)
        {
            if(!DateTime.TryParseExact(r.Point.Day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day) ||
                !double.IsFinite(r.Point.Seconds) || r.Point.Seconds%1!=0 || r.Point.Seconds is <0 or >=86400 ||
                !double.IsFinite(r.Point.RawMag))throw new InvalidDataException($"第 {r.Number} 行缺少可核实的原始总场或 UTC 整秒时标。");
            return new(day.AddSeconds(r.Point.Seconds),r.Lon,r.Lat,r.Point.RawMag);
        }
        var binding=rows.Select(r=>matches.GetValueOrDefault(Key(r),(File:-1,Point:(OpticalPoint?)null))).ToArray();
        var repeated=binding.Where(x=>x.Point!=null).GroupBy(x=>(x.File,x.Point!.Record))
            .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        string? Skip(int i)
        {
            var (file,pt)=binding[i];
            if(pt==null)return "NO_UNIQUE_SOURCE";
            if(repeated.Contains((file,pt.Record)))return "REPEATED_BINDING";
            if(!pt.Good)return "BAD_SENSOR";
            if(rows[i].Point.Masked || rows[i].Point.Protected)return "MASK_OR_PROTECTION";
            return null;
        }
        int matched=binding.Count(x=>x.Point!=null && !repeated.Contains((x.File,x.Point.Record)));
        if(matched==0)throw new InvalidDataException("实飞原件未唯一匹配任何测点，请核实设备、UTC、经纬度与原始总场。");
        bool Adjacent(int i)
        {
            var prior=binding[i-1];
            var next=binding[i];
            return prior.File==next.File && rows[i-1].Point.Line==rows[i].Point.Line &&
                next.Point!.Record==prior.Point!.Record+1 && next.Point.Key.Time.Date==prior.Point.Key.Time.Date &&
                (next.Point.Key.Time-prior.Point.Key.Time).TotalSeconds is >=0 and <=1;
        }
        double[] ReadValues(int first)=>Enumerable.Range(first,TenPointReview.BlockLength).Select(j=>rows[j].Point.RawMag).ToArray();
        DateOnly Day(int first)=>DateOnly.FromDateTime(binding[first].Point!.Key.Time);
        IEnumerable<(int Start,int End,string Reason,TenPointReview.Block? Block)> Segments()
        {
            for(int i=0;i<rows.Length;)
            {
                token.ThrowIfCancellationRequested();
                if(Skip(i) is {} reason){yield return (i,i+1,reason,null);i++;continue;}
                int end=i+1;
                while(end<rows.Length && Skip(end)==null && Adjacent(end))end++;
                for(;i+TenPointReview.BlockLength<=end;i+=TenPointReview.BlockLength)
                {
                    token.ThrowIfCancellationRequested();
                    var values=ReadValues(i);
                    int record=binding[i].Point!.Record;
                    var block=TenPointReview.Inspect(values,record,template);
                    yield return (i,i+values.Length,block.Decision,block);
                }
                if(i<end)yield return (i,end,"SHORT_TAIL",null);
                i=end;
            }
        }
        var segments=Segments();
        var templates=new Dictionary<DateOnly,TenPointFlightReview.Template>();
        if(compareFlight)
        {
            segments=segments.ToArray();
            templates=TenPointFlightReview.Estimate(segments.Where(x=>x.Block?.Accepted==true)
                .Select(x=>new TenPointFlightReview.Input(Day(x.Start),binding[x.Start].Point!.Record,x.Block!.FirstPhase,ReadValues(x.Start))),token);
        }
        var flightNoise=new List<double>();
        int locked=0;
        var before=new List<double>();
        var after=new List<double>();
        string dir=Path.Combine(Home,"diagnostics","TenPoint_"+Stamp());
        return AtomicDirectoryBundle.Execute(dir,Write,(stage,result)=>
        {
            token.ThrowIfCancellationRequested();
            if(!File.Exists(Path.Combine(stage,"review.json")) || result.Directory!=dir)
                throw new IOException("十点对照记录未完整生成。");
        });

        PeriodReviewResult Write(string stage)
        {
            using(var output=new StreamWriter(Path.Combine(stage,"points.csv"),false,Encoding.UTF8))
            using(var log=new StreamWriter(Path.Combine(stage,"blocks.csv"),false,Encoding.UTF8))
            {
                output.WriteLine("InputRecord,SourceNumber,SourceRecord,PhysicalLine,RawMagNt,Decision,CandidateOffsetNt"+(compareFlight?",FlightOffsetNt":""));
                log.WriteLine("FirstRecord,LastRecord,Decision,Phase1,Phase2,Score1,Score2,BeforeNt,CandidateNt"+(compareFlight?",HeldOutUtcDate,FlightCandidateNt":""));
                foreach(var (first,end,reason,block) in segments)
                {
                    token.ThrowIfCancellationRequested();
                    TenPointFlightReview.Template? held=null;
                    double? candidate=null;
                    if(block?.Accepted==true)
                    {
                        locked++;
                        var values=ReadValues(first);
                        int record=binding[first].Point!.Record;
                        void Accumulate(List<double> target)
                        {
                            for(int j=4;j<values.Length;j++)
                                target.Add(MagOps.Core.Analysis.MagneticNoiseMath.FourthDifference(values[j-4],values[j-3],values[j-2],values[j-1],values[j]));
                        }
                        Accumulate(before);
                        if(templates.TryGetValue(Day(first),out held))
                        {
                            int index=flightNoise.Count;
                            for(int j=0;j<values.Length;j++)values[j]+=TenPointReview.Offset(record+j,block.FirstPhase,held.Values);
                            Accumulate(flightNoise);
                            candidate=Noise(flightNoise.GetRange(index,flightNoise.Count-index));
                            values=ReadValues(first);
                        }
                        for(int j=0;j<values.Length;j++)values[j]+=TenPointReview.Offset(record+j,block.FirstPhase,template);
                        Accumulate(after);
                    }
                    log.WriteLine(FormattableString.Invariant($"{first+1},{end},{reason},{block?.FirstPhase},{block?.SecondPhase},{block?.FirstScore:R},{block?.SecondScore:R},{block?.BeforeNt:R},{block?.CandidateNt:R}")+
                        (compareFlight?FormattableString.Invariant($",{held?.HeldOut:yyyy-MM-dd},{candidate:R}"):""));
                    for(int j=first;j<end;j++)
                    {
                        var (file,pt)=binding[j];
                        double? offset=block?.Accepted==true ? TenPointReview.Offset(pt!.Record,block.FirstPhase,template) : null;
                        double? delta=held==null?null:TenPointReview.Offset(pt!.Record,block!.FirstPhase,held.Values);
                        output.WriteLine(FormattableString.Invariant($"{j+1},{(file<0?null:(int?)file+1)},{pt?.Record},{pt?.PhysicalLine},{rows[j].Point.RawMag:R},{reason},{offset:R}")+(compareFlight?FormattableString.Invariant($",{delta:R}"):""));
                    }
                }
            }
            CheckSource(token);
            if(hash!=FileHash(stationary,token)||originals.Any(f=>FileHash(f.Key,token)!=f.Value))
                throw new IOException("原始文件变化，诊断未完成。");
            static double? Noise(List<double> values)=>MagOps.Core.Analysis.MagneticNoiseMath.SampleStandardDeviation(values)/Math.Sqrt(70);
            var outcome=new PeriodReviewResult(dir,rows.Length,matched,locked,rows.Length-locked*TenPointReview.BlockLength,Noise(before),Noise(after))
            {
                CrossDay=compareFlight?new(Noise(flightNoise),"LEAVE_ONE_UTC_DAY_OUT_STATIC_PHASE_CENTERED_11_MEDIAN",templates.Values.ToArray()):null
            };
            Save(Path.Combine(stage,"review.json"),new {schema=compareFlight?2:1,status="DIAGNOSTIC_ONLY",Source.Csv,Source.Sha256,stationary,hash,
                startUtc,endExclusive,firstStaticRecord=sample[0].Record,lastStaticRecord=sample[^1].Record,template,
                sources=flights.Select((path,i)=>new {number=i+1,path,sha256=originals[path]}),
                outcome,windows=before.Count,formula=MagOps.Core.Analysis.MagneticNoiseMath.DynamicFormula,
                pointsSha256=FileHash(Path.Combine(stage,"points.csv"),token),blocksSha256=FileHash(Path.Combine(stage,"blocks.csv"),token)});
            return outcome;
        }
    }
}
