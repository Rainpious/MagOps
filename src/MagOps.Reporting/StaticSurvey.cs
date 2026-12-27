using System.Globalization;
using MagOps.Core.Analysis;
using MagOps.Infrastructure.Services;
using Microsoft.VisualBasic.FileIO;

namespace MagOps.Reporting;

public record TrialRow(DateTimeOffset Time, double? Mag, int Line, int Record, string Segment = "")
{
    public string? RawStamp {get;init;}
    public double? Sq {get;init;}
    public bool Coarse {get;init;}
    public DateTimeOffset? Estimate {get;init;}
    public DateTimeOffset Effective => Estimate ?? Time;
}
public record TrialSource(string Path, string Hash, int Offset, TrialRow[] Rows, long Step)
{
    public bool Fitted {get;init;}
    internal const string FittedClock = "连续记录 128 ms 中位拟合 · 人工确认 · 非实测亚秒";
    public string Clock => Fitted ? FittedClock : Recovered ? OpticalClock.Method : "原始时标";
    public bool Recovered => Rows.Length>0 && Rows[0].Coarse;
    public double Seconds => Step / 1e7;
    public static TrialSource Load(string path, bool ground, int offset, bool pairAir=false)
    {
        var hash = ReportSnapshotBuilder.Hash(path);
        var rows = new List<TrialRow>();
        var zone = TimeSpan.FromHours(offset);
        using var csv = new TextFieldParser(path);
        csv.SetDelimiters(",");
        var names = csv.ReadFields() ?? [];
        int date = Array.IndexOf(names,"DateUtc"), time = Array.IndexOf(names,"TimeUtc"), mag = Array.IndexOf(names,"RawMagNt");
        if (date >= 0 && time >= 0 && mag >= 0)
        {
            if(offset != 0) throw new InvalidDataException("标准 UTC 表请选择 UTC+0。");
            while(!csv.EndOfData)
            {
                int line = (int)csv.LineNumber;
                var fields = csv.ReadFields();
                if(fields == null) break;
                if(fields.Length != names.Length || !DateTimeOffset.TryParse(fields[date]+"T"+fields[time],
                    CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var stamp))
                    throw new InvalidDataException($"第 {line} 行 UTC 或列数异常。");
                rows.Add(new(stamp,double.TryParse(fields[mag],NumberStyles.Float,CultureInfo.InvariantCulture,out double value)
                    && double.IsFinite(value) ? value : null,line,rows.Count+1,
                    Array.IndexOf(names,"Segment") is int k && k>=0 ? fields[k] : ""));
            }
        }
        else if(ground)
        {
            foreach(var block in GsmGroundInputReader.ReadStaticBase(path))
            {
                if(block.AcquisitionDate is not {} day || !block.SurveyType.Equals("b",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("需带日期的 19T Base 记录。");
                var midnight = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue),zone);
                foreach(var o in block.Observations)
                {
                    var t = midnight.Add(o.Clock);
                    if(o.ExplicitNextDayMidnight && o.Clock == TimeSpan.Zero) t=t.AddDays(1);
                    if(rows.Count>0 && rows[^1].Segment==block.RawSessionId && (rows[^1].Time-t).TotalHours>12)
                    { midnight=midnight.AddDays(1); t=t.AddDays(1); }
                    rows.Add(new(t.ToUniversalTime(),o.MagneticFieldNt,o.PhysicalLine,o.SourceRecord,block.RawSessionId){Sq=o.Sq});
                }
            }
        }
        else
        {
            var optical=FieldMagDataService.ReadStaticOptical(path);
            if(pairAir && (optical.Any(o=>o.SourceDateTime==null) ||
                optical.Zip(optical.Skip(1)).Any(p=>p.Second.SourceDateTime<p.First.SourceDateTime)))
                return PairAnalysis.Fit(path,hash,offset,optical);
            foreach(var o in optical)
            {
                if(o.SourceDateTime is not {} clock || o.SourceUtcOffsetMinutes is int z && z!=offset*60 ||
                    o.RawOffsetText.Length>0 && o.SourceUtcOffsetMinutes==null)
                    throw new InvalidDataException($"第 {o.SourceLine} 行时间无效或与所选时区冲突。");
                rows.Add(new(new DateTimeOffset(DateTime.SpecifyKind(clock,DateTimeKind.Unspecified),zone).ToUniversalTime(),
                    o.MagneticFieldNt is double v && double.IsFinite(v)?v:null,o.SourceLine,o.SourceRecord));
            }
        }
        if(rows.Count<2 || rows.All(r=>r.Mag==null)) throw new InvalidDataException("未识别有效磁场序列。请检查仪器类型或使用 DateUtc、TimeUtc、RawMagNt 表。");
        if(hash!=ReportSnapshotBuilder.Hash(path)) throw new IOException("读取期间文件变化。");
        if(!ground && rows.Zip(rows.Skip(1)).Any(pair=>pair.First.Time==pair.Second.Time))
            return new(path,hash,offset,OpticalClock.Recover(rows),OpticalClock.Step);
        return new(path,hash,offset,rows.ToArray(),StaticSurvey.Cadence(rows));
    }
}

public record TrialPick(long Bin, DateTimeOffset Target, TrialRow Row, TrialRow? Other, double? Value);
public record TrialWindow(int First, double D4);
public record StaticSurvey(TrialPick[] Picks, TrialWindow[] Windows, double? Noise, double? Range, int Breaks)
{
    public TrialReview? Review {get;init;}
    public PairSummary? Comparison {get;init;}
    public PairDetail[] Details {get;init;}=[];
    public long? TargetCount {get;init;}
    public TrialPeak[] Peaks {get;init;}=[];
    public static long Cadence(IReadOnlyList<TrialRow> rows)
    {
        var counts = new Dictionary<long,int>();
        for(int i=1;i<rows.Count;i++)
        {
            var dt=(rows[i].Time-rows[i-1].Time).Ticks;
            if(dt<=0) throw new InvalidDataException($"原始行 {rows[i].Line} 时间重复或逆序，请核对时标精度及采集段。");
            counts[dt]=counts.GetValueOrDefault(dt)+1;
        }
        return counts.OrderByDescending(x=>x.Value).FirstOrDefault().Key;
    }

    public static StaticSurvey Compute(IReadOnlyList<TrialRow> rows, DateTimeOffset start, DateTimeOffset end,
        long step, IReadOnlyList<TrialRow>? other=null)
    {
        if(step<=0 || end<=start) throw new InvalidDataException("检查计算间隔及 UTC 范围。");
        if(rows.Count>0 && rows[0].Coarse)return OpticalClock.Compute(rows,start,end,step,other);
        long native=Cadence(rows);
        var pairs=other?.Where(r=>r.Mag.HasValue).ToDictionary(r=>r.Time);
        var picks=new List<TrialPick>();
        var windows=new List<TrialWindow>();
        int segment=0, breaks=0;
        for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i];
            if(r.Time<start || r.Time>end) continue;
            if(i>0 && rows[i-1].Time>=start && (r.Segment!=rows[i-1].Segment || r.Mag==null || (r.Time-rows[i-1].Time).Ticks!=native))
            { segment=picks.Count; breaks++; }
            long ticks=(r.Time-start).Ticks;
            // Exact acquisition epochs only. No interpolation or implicit phase search.
            if(ticks%step!=0) continue;
            TrialRow? b=pairs?.GetValueOrDefault(r.Time);
            var value=pairs==null?r.Mag:r.Mag-b?.Mag;
            long bin=ticks/step;
            if(picks.Count>0 && (picks[^1].Bin+1!=bin || picks[^1].Value==null)) segment=picks.Count;
            picks.Add(new(bin,start.AddTicks(ticks),r,b,value));

            if(value==null || pairs!=null || picks.Count-segment<5 || native<=0 || step%native!=0) continue;
            windows.Add(new(picks.Count-5, MagneticNoiseMath.FourthDifference(picks[^5].Value!.Value,picks[^4].Value!.Value,
                picks[^3].Value!.Value,picks[^2].Value!.Value,value.Value)));
        }
        var valid=picks.Select(p=>p.Value).OfType<double>().ToArray();
        return new(picks.ToArray(),windows.ToArray(),windows.Count<2?null:
            MagneticNoiseMath.SampleStandardDeviation(windows.Select(w=>w.D4/16)),
            pairs!=null && valid.Length>1?valid.Max()-valid.Min():null,breaks);
    }
}
