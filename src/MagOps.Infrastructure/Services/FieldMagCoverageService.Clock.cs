namespace MagOps.Infrastructure.Services;

public sealed record FieldClockCoverageChange(string SourceFile, DateOnly WorkDate, int Eligible,
    int Previous, int Current, int Gained, int Lost, int? FirstLostRecord, string FirstLostReason);

public static partial class FieldMagCoverageService
{
    /// <summary>Compare two complete base timelines over exactly the same screening of the same flights.
    /// Same-size gains and losses must remain visible even when the daily total does not change.</summary>
    public static IReadOnlyList<FieldClockCoverageChange> CompareBaseTimelines(
        IReadOnlyList<UavMagCanonicalSample> rover, IReadOnlyList<Gsm19TCanonicalSample> previous,
        IReadOnlyList<Gsm19TCanonicalSample> current, TimeZoneInfo zone, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Dictionary<DateTime,BaseDayCoverage> Days(IReadOnlyList<Gsm19TCanonicalSample> rows) =>
            DiurnalBaseValidityGate.Accepted(rows).GroupBy(s=>s.TimestampUtc.UtcDateTime.Date)
                .ToDictionary(g=>g.Key,g=>BuildBaseDayCoverage(g.Key,g.OrderBy(p=>p.TimestampUtc).ToList()));
        var old = Days(previous);
        var next = Days(current);
        var results = new List<FieldClockCoverageChange>();
        foreach (var flight in rover.Where(IsEligibleRover).GroupBy(p => (p.SourceFile,
                     Date: DateOnly.FromDateTime(ProjectTime.Date(p.TimestampUtc,zone)))))
        {
            token.ThrowIfCancellationRequested();
            int count=0, before=0, after=0, gained=0, lost=0;
            int? start=null;
            string reason="";
            foreach (var p in flight)
            {
                if ((count++ & 2047)==0) token.ThrowIfCancellationRequested();
                string currentStatus=ClassifyCoverage(p.TimestampUtc,next);
                bool wasCovered=ClassifyCoverage(p.TimestampUtc,old)=="COVERED";
                bool covered=currentStatus=="COVERED";
                if(wasCovered) before++;
                if(covered) after++;
                if(!wasCovered && covered) gained++;
                if(wasCovered && !covered)
                {
                    lost++;
                    if (start==null || p.SourceRecord<start) { start=p.SourceRecord; reason=currentStatus; }
                }
            }
            results.Add(new(flight.Key.SourceFile,flight.Key.Date,count,before,after,gained,lost,start,reason));
        }
        return results.OrderBy(x=>x.WorkDate).ThenBy(x=>x.SourceFile,StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
