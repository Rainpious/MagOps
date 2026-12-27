namespace MagOps.Infrastructure.Services;

// Describes intervening source records only. No change to eligibility, clock, QC windows or spatial grouping.
internal sealed record ProductionGapEvidence(int Skipped, int? FirstLine, int? LastLine, string Observations)
{
    public static Dictionary<(string File, int Record),ProductionGapEvidence> Collect(
        IReadOnlyList<FieldMagFileScan> files, AuditProductionResult audit,
        IReadOnlyList<(UavMagCanonicalSample Sample, MagneticSegmentAssignment? Assignment)> exported)
    {
        var result = new Dictionary<(string,int),ProductionGapEvidence>();
        var exclusions = audit.ProductionAnomalies
            .Where(a => a.ProductionDecision is "AUTO_EXCLUDE" or "USER_EXCLUDE")
            .SelectMany(a => a.Samples.Select(s => (s.SourceFile,s.SourceRecord,a.Kind)))
            .ToLookup(x => (x.SourceFile,x.SourceRecord), x => x.Kind);
        foreach (var group in exported.Where(x => x.Assignment?.GapEvent is "RECORD_GAP" or "EXACT_REPEAT")
            .GroupBy(x => x.Sample.SourceFile))
        {
            var scan = files.FirstOrDefault(f => f.Path.Equals(group.Key,StringComparison.OrdinalIgnoreCase)
                && f.UavAcquisitionSession != null);
            var ranges = group.Select(x => (End: x.Sample.SourceRecord, Start: x.Assignment!.Value.PreviousSourceRecord!.Value+1)).ToArray();
            var wanted = new HashSet<int>();
            foreach (var r in ranges)
            {
                if (r.End-r.Start > 10000) continue;
                for (int n=r.Start-1; n<r.End; n++) wanted.Add(n);
                wanted.Add(r.End);
            }
            var raw = new Dictionary<int,UavClockReading>();
            if (scan != null && wanted.Count > 0)
            {
                try
                {
                    raw = FieldMagDataService.ReadUavRecords(scan,wanted).ToDictionary(r => r.SourceRecord);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // Never attach evidence from a missing or changed file.
                }
            }
            foreach (var r in ranges)
            {
                int count = r.End-r.Start;
                if (count <= 0) continue;
                if (count > 10000)
                {
                    result[(group.Key,r.End)] = new(count,null,null,"RANGE_NOT_CHECKED");
                    continue;
                }
                var codes = new SortedSet<string>(StringComparer.Ordinal);
                for (int n=r.Start; n<r.End; n++)
                {
                    var kinds = exclusions[(group.Key,n)];
                    bool excluded = false;
                    foreach (string kind in kinds) { codes.Add(kind); excluded = true; }
                    if (!raw.TryGetValue(n,out var row)) { codes.Add("SOURCE_UNVERIFIED"); continue; }
                    if (row.TimeQualityFlags.Contains("INVALID_SOURCE_CLOCK")) codes.Add("INVALID_SOURCE_CLOCK");
                    else if (row.SourceDateTime is DateTime local && local.TimeOfDay == TimeSpan.Zero &&
                        raw.GetValueOrDefault(r.Start-1)?.SourceDateTime is DateTime left &&
                        raw.GetValueOrDefault(r.End)?.SourceDateTime is DateTime right &&
                        left <= right && left.Date == right.Date && local.Date == left.Date && local < left)
                        codes.Add("MIDNIGHT_OUTSIDE_INTERVAL");
                    else if (row.TimeQualityFlags.Contains("ZERO_COORDINATE_FIELD")) codes.Add("ZERO_COORDINATE_FIELD");
                    else if (row.DuplicateOfSourceRecord.HasValue) codes.Add("SOURCE_REPEAT");
                    else if (row.Signal == 0) codes.Add("ZERO_SIGNAL");
                    else if (row.GpsStatus == "0") codes.Add("GPS_STATUS_ZERO");
                    else if (!excluded) codes.Add("UNRESOLVED");
                }
                result[(group.Key,r.End)] = new(count,raw.GetValueOrDefault(r.Start)?.SourceLine,
                    raw.GetValueOrDefault(r.End-1)?.SourceLine,string.Join(";", codes));
            }
        }
        return result;
    }
}
