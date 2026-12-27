using System.Globalization;

namespace MagOps.Infrastructure.Services;

public sealed partial class FieldOperationsAnalysisService
{
    // Legacy field progress only. Source discovery and row selection must agree on
    // which tables declare UTC, including when the file name carries another day.
    private sealed record LegacyUtcHeader(int Date,int Time,int Stamp,bool Ambiguous)
    {
        public static LegacyUtcHeader? Read(string[] fields)
        {
            var names=fields.Select(NormalizeHeader).ToArray();
            int[] Find(params string[] labels)=>Enumerable.Range(0,names.Length)
                .Where(i=>labels.Contains(names[i])).ToArray();
            var dates=Find("utcdate","utcdata","dateutc");
            var times=Find("utctime","timeutc");
            var stamps=Find("timestamputc","utctimestamp","datetimeutc","utcdatetime");
            if(dates.Length+times.Length+stamps.Length==0)return null;
            if(dates.Length==0 && times.Length==1)dates=Find("date","日期");
            if(times.Length==0 && dates.Length==1)times=Find("time","时间","时刻");
            bool split=dates.Length==1 && times.Length==1;
            bool single=dates.Length==0 && times.Length==0;
            bool valid=(single || split) && stamps.Length<=1 && (split || stamps.Length==1);
            return new(split?dates[0]:-1,split?times[0]:-1,stamps.Length==1?stamps[0]:-1,!valid);
        }

        public DateTimeOffset? Parse(string[] row)
        {
            if(Ambiguous || Math.Max(Stamp,Math.Max(Date,Time))>=row.Length)return null;
            DateTimeOffset? result=null;
            if(Stamp>=0)
            {
                var text=row[Stamp].Trim();
                if(!DateTimeOffset.TryParseExact(text,
                    ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK","yyyy-MM-dd HH:mm:ss.FFFFFFFK",
                     "yyyy-MM-dd'T'HH:mm:ssK","yyyy-MM-dd HH:mm:ssK"],
                    CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var value) ||
                    value.Offset!=TimeSpan.Zero)return null;
                result=value;
            }
            if(Date<0)return result;
            string clock=row[Time].Trim();
            if(clock.EndsWith('Z'))clock=clock[..^1];
            else if(clock.EndsWith("+00:00",StringComparison.Ordinal))clock=clock[..^6];
            try
            {
                var stamp=IntermediateCsvSegmentationService.ParseSourceTime(row[Date],clock);
                return result==null || result==stamp ? stamp : null;
            }
            catch(FormatException){return null;}
        }
    }

    public static (DateTime[] Days,int Invalid) LegacyProjectDates(string root,TimeZoneInfo zone,
        IEnumerable<string> manual)
    {
        var sources=DiscoverDailyFiles(root,ProjectTime.Date(DateTimeOffset.UtcNow,zone),strict:true,utcOnly:true)
            .Where(path=>Classify(path).Length>0).ToList();
        AddManualFiles(sources,manual.Where(path=>File.Exists(path) && HasLegacyUtcHeader(path)));
        var dates=new SortedSet<DateTime>();
        int invalid=0;
        foreach(string file in sources)
        {
            LegacyUtcHeader? header=null;
            char separator=',';
            foreach(string line in File.ReadLines(file))
            {
                if(string.IsNullOrWhiteSpace(line) || IsComment(line))continue;
                if(header==null)
                {
                    separator=DetectDelimiter(line);
                    header=LegacyUtcHeader.Read(Split(line,separator));
                    if(header==null)throw new IOException("兼容表头已变化，请重新读取。");
                    continue;
                }
                if(header.Parse(Split(line,separator)) is {} stamp)dates.Add(ProjectTime.Date(stamp,zone));
                else invalid++;
            }
        }
        return (dates.ToArray(),invalid);
    }

    private static bool HasLegacyUtcHeader(string file)
    {
        if(Path.GetExtension(file).ToLowerInvariant() is not (".csv" or ".tsv"))return false;
        using var reader=new StreamReader(file);
        while(reader.ReadLine() is {} line)
        {
            if(string.IsNullOrWhiteSpace(line) || IsComment(line))continue;
            return LegacyUtcHeader.Read(Split(line,DetectDelimiter(line)))!=null;
        }
        return false;
    }
}
