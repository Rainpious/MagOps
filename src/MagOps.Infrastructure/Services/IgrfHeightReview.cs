namespace MagOps.Infrastructure.Services;

/// <summary>Advisory only. Heights are the original IGRF inputs, never inferred AGL values.</summary>
public sealed record HeightExcursion(string SourceName, string LineName, int Pass, int Interval,
    int FirstRecord, int LastRecord, int FirstCsvRow, int LastCsvRow, DateTimeOffset StartUtc,
    double LeftM, double MinM, double MaxM, double RightM);

internal sealed class IgrfHeightReview
{
    private readonly record struct Point(UavMagCanonicalSample Sample, MagneticSegmentAssignment Assignment, int CsvRow)
    {
        public double Height => Sample.AltitudeM!.Value;
    }

    private readonly List<Point> window = new(6);
    internal List<HeightExcursion> Events { get; } = [];
    private double? firstLaser;
    private bool allEqual = true;
    private int laserCount;
    internal double? ConstantLaser => allEqual && laserCount >= 100 ? firstLaser : null;

    internal void Observe(UavMagCanonicalSample row, MagneticSegmentAssignment? segment, int csvRow, bool hasModel)
    {
        if (row.LaserAltitudeM is double laser && double.IsFinite(laser))
        {
            firstLaser ??= laser;
            allEqual &= laser == firstLaser;
            laserCount++;
        }
        else allEqual = false;

        if (!hasModel || row.AltitudeM is not double h || !double.IsFinite(h) ||
            segment is not { LinePass: int pass, ValidInterval: int interval } current)
        {
            window.Clear();
            return;
        }
        if (window.Count > 0)
        {
            var prev = window[^1];
            if (prev.Assignment.LineTaskId != current.LineTaskId || prev.Assignment.LinePass != pass ||
                prev.Assignment.ValidInterval != interval || prev.Sample.SourceFile != row.SourceFile ||
                prev.Sample.SourceRecord+1 != row.SourceRecord || prev.Sample.TimestampUtc > row.TimestampUtc ||
                prev.Sample.TimestampUtc.UtcDateTime.Date != row.TimestampUtc.UtcDateTime.Date)
                window.Clear();
        }
        if (window.Count == 6) window.RemoveAt(0);
        window.Add(new(row,current,csvRow));
        // 1–4 consecutive spikes with a return to the local level. No absolute altitude cutoff.
        for (int i=window.Count-3; i>=0; --i)
        {
            var left = window[i];
            if ((row.TimestampUtc-left.Sample.TimestampUtc).TotalSeconds > 2) break;
            if (Math.Abs(left.Height-h) > 10) continue;
            var first = window[i+1];
            double min = first.Height, max = min;
            for (int j=i+2; j<window.Count-1; ++j)
            {
                min = Math.Min(min,window[j].Height);
                max = Math.Max(max,window[j].Height);
            }
            if (Math.Min(left.Height,h)-max < 100 && min-Math.Max(left.Height,h) < 100) continue;
            Events.Add(new(Path.GetFileName(row.SourceFile), current.LineName, pass, interval,
                first.Sample.SourceRecord, row.SourceRecord-1, first.CsvRow, csvRow-1,
                first.Sample.TimestampUtc, left.Height,min,max,h));
            window.RemoveRange(0,window.Count-1);
            break;
        }
    }
}
