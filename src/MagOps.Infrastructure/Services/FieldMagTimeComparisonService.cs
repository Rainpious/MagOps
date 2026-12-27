using MagOps.Core.Diurnal;

namespace MagOps.Infrastructure.Services;

/// <summary>Read-only comparison of 19T wall clocks against a common set of verified UAV UTC observations.</summary>
public static partial class FieldMagTimeComparisonService
{
    private sealed record SessionInput(GsmAcquisitionSession Session, string[] Paths)
    {
        public List<Gsm19TCanonicalSample> Rows { get; } = [];
        public int MissingClockRows { get; set; }
    }

    public static FieldMagTimeComparison Compare(FieldMagFolderAnalysis analysis,
        FieldMagTimeComparisonOptions? options = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        token.ThrowIfCancellationRequested();
        options ??= new();
        if (options.ManualOffsetMinutes is < -840 or > 840)
            throw new ArgumentOutOfRangeException(nameof(options), "源时区偏移须在 UTC−14 至 UTC+14 之间。");
        var references = GetReferences(analysis, options, token);
        var selected = options.SessionIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = analysis.Files.Where(f => f.SensorFamily == FieldMagSensorFamily.Gsm19T)
            .SelectMany(f => f.GsmAcquisitionSessions.Select(s => (File: f, Session: s)))
            .GroupBy(p => p.Session.AcquisitionSessionId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => new SessionInput(g.First().Session,
                g.Select(p => p.File.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()), StringComparer.OrdinalIgnoreCase);
        if (selected != null && selected.Except(all.Keys, StringComparer.OrdinalIgnoreCase).Any())
            throw new ArgumentException("所选 19T 会话不属于当前分析或缺少原始时钟，请重新扫描。", nameof(options));
        int unassigned = 0, index = 0;
        foreach (var row in analysis.BaseSamples)
        {
            if ((index++ & 4095) == 0) token.ThrowIfCancellationRequested();
            if (!all.TryGetValue(row.SessionStableId, out var input))
            {
                unassigned++;
                continue;
            }
            if (input.Session.RequiresDateReview) continue;
            if (row.SourceDateTime is not { Kind: DateTimeKind.Unspecified } ||
                !input.Session.SourceFileStableId.Equals(row.SourceFileStableId, StringComparison.OrdinalIgnoreCase) ||
                row.SourceRecord < input.Session.FirstSourceRecord || row.SourceRecord > input.Session.LastSourceRecord)
                input.MissingClockRows++;
            else input.Rows.Add(row);
        }

        var inputs = all.Values.Where(s => selected == null || selected.Contains(s.Session.AcquisitionSessionId)).ToArray();
        var sessions = new Dictionary<string, FieldMagTimeScope>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in inputs)
        {
            token.ThrowIfCancellationRequested();
            sessions.Add(item.Session.AcquisitionSessionId, Evaluate([item], item.Session.AcquisitionSessionId,
                references.Flights, options.ManualOffsetMinutes, token));
        }
        var devices = new List<FieldMagTimeScope>();
        // An absent serial is never inferred from a survey ID, path or another recording.
        foreach (var group in inputs.GroupBy(x => string.IsNullOrEmpty(x.Session.InstrumentSerialNumber)
            ? "unknown:" + x.Session.AcquisitionSessionId : "serial:" + x.Session.InstrumentSerialNumber,
            StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var members = group.ToArray();
            devices.Add(members.Length == 1
                ? sessions[members[0].Session.AcquisitionSessionId] with { AcquisitionSessionId = null }
                : Evaluate(members, null, references.Flights, options.ManualOffsetMinutes, token));
        }
        token.ThrowIfCancellationRequested();
        return new(analysis.Fingerprint, references.References, devices.ToArray(), sessions.Values.ToArray(), unassigned);
    }

    private static FieldMagTimeScope Evaluate(SessionInput[] inputs, string? sessionId, Flight[] flights,
        int? manual, CancellationToken token)
    {
        var sources = inputs.Select(i => i.Session).ToArray();
        int pending = inputs.Where(i => i.Session.RequiresDateReview).Sum(i => i.Session.RecordCount);
        int unavailable = inputs.Sum(i => i.MissingClockRows);
        // A partially lost clock could join observations on opposite sides of the loss. Omit that entire block.
        var rows = inputs.Where(i => !i.Session.RequiresDateReview && i.MissingClockRows == 0)
            .SelectMany(i => i.Rows).ToArray();
        int accepted = rows.Count(DiurnalBaseValidityGate.IsEligible);
        DateTime? first = rows.Min(x => x.SourceDateTime);
        DateTime? last = rows.Max(x => x.SourceDateTime);
        var status = rows.Length == 0
            ? pending > 0 ? FieldMagTimeScopeStatus.DateReviewRequired : FieldMagTimeScopeStatus.SourceClockUnavailable
            : accepted == 0 ? FieldMagTimeScopeStatus.NoEligibleBase
            : flights.Length == 0 ? FieldMagTimeScopeStatus.NoReliableReference
            : FieldMagTimeScopeStatus.EvidenceOnly;
        var candidates = new List<FieldMagTimeCandidate>();
        if (first.HasValue && last.HasValue)
        {
            int[] offsets = manual is null or 0 or 480 ? [0, 480] : [0, 480, manual.Value];
            foreach (int minutes in offsets)
            {
                token.ThrowIfCancellationRequested();
                TimeSpan offset = TimeSpan.FromMinutes(minutes);
                candidates.Add(new(minutes, minutes == manual, Utc(first.Value, offset), Utc(last.Value, offset),
                    EvaluateFlights(rows, flights, offset, token)));
            }
        }
        return new(sources[0].InstrumentSerialNumber, sessionId, sources,
            inputs.SelectMany(s => s.Paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            first, last, rows.Length, accepted, pending, unavailable, status, candidates.ToArray());
    }

    // Only the immutable source clock participates. Repeating the same preview cannot subtract the offset twice.
    private static DateTimeOffset Utc(DateTime clock, TimeSpan offset) =>
        new DateTimeOffset(clock, offset).ToUniversalTime();

    private static FieldMagFlightTimeEvidence[] EvaluateFlights(Gsm19TCanonicalSample[] source,
        Flight[] flights, TimeSpan offset, CancellationToken token)
    {
        if (flights.Length == 0) return [];
        var days = new Dictionary<DateTime, List<Gsm19TCanonicalSample>>();
        int index = 0;
        foreach (var sample in source)
        {
            if ((index++ & 2047) == 0) token.ThrowIfCancellationRequested();
            if (!DiurnalBaseValidityGate.IsEligible(sample)) continue;
            var stamp = Utc(sample.SourceDateTime!.Value, offset);
            if (!days.TryGetValue(stamp.UtcDateTime.Date, out var day))
                days.Add(stamp.UtcDateTime.Date, day = []);
            day.Add(sample with { TimestampUtc = stamp });
        }
        var result = new List<FieldMagFlightTimeEvidence>();
        var service = new DiurnalCorrectionExportService();
        var production = new DiurnalCorrectionOptions(
            MaxInterpolationGapSeconds: FieldMagCoverageService.MaxInterpolationGapSeconds,
            RejectInterpolationAcrossLargeGap: true);
        foreach (var flight in flights)
        {
            token.ThrowIfCancellationRequested();
            int exact = 0, interpolated = 0;
            var gaps = new List<FieldMagTimeGap>();
            var rover = flight.Rows;
            foreach (var part in flight.Days)
            {
                token.ThrowIfCancellationRequested();
                var first = rover[part.Start];
                var last = rover[part.End - 1];
                if (!days.TryGetValue(part.UtcDate, out var station))
                {
                    gaps.Add(new("NO_VALID_BASE_FOR_UTC_DATE", first.TimestampUtc.ToUniversalTime(),
                        last.TimestampUtc.ToUniversalTime(), first.SourceRecord, last.SourceRecord,
                        part.End - part.Start, null, null));
                    continue;
                }
                DiurnalCorrectedSample? firstMissing = null, lastMissing = null;
                int missing = 0;
                void FinishGap()
                {
                    if (firstMissing == null || lastMissing == null) return;
                    gaps.Add(new(firstMissing.QualityFlags[0], firstMissing.TimestampUtc.ToUniversalTime(),
                        lastMissing.TimestampUtc.ToUniversalTime(), firstMissing.RoverSourceRow, lastMissing.RoverSourceRow,
                        missing, firstMissing.BasePreviousUtc, firstMissing.BaseNextUtc));
                    firstMissing = lastMissing = null;
                    missing = 0;
                }

                // Bound cancellation latency. Include this flight-day's real endpoints in every batch so the
                // production engine's day-wide overlap decision is invariant to chunking. Count each point once.
                const int batchSize = 16384;
                for (int start = part.Start; start < part.End; start += batchSize)
                {
                    token.ThrowIfCancellationRequested();
                    int end = Math.Min(part.End, start + batchSize);
                    int prefix = start == part.Start ? 0 : 1;
                    int suffix = end == part.End ? 0 : 1;
                    var chunk = new UavMagCanonicalSample[end - start + prefix + suffix];
                    Array.Copy(rover, start, chunk, prefix, end - start);
                    if (prefix != 0) chunk[0] = first;
                    if (suffix != 0) chunk[^1] = last;
                    var batch = new FieldMagFolderAnalysis { UavSamples = chunk, BaseSamples = station };
                    var corrections = service.Correct(batch, production).Samples;
                    for (int i = prefix; i < corrections.Count - suffix; i++)
                    {
                        var row = corrections[i];
                        if (row.Mode != DiurnalCorrectionMode.Uncorrected)
                        {
                            FinishGap();
                            if (row.Mode == DiurnalCorrectionMode.Exact) exact++;
                            else interpolated++;
                            continue;
                        }
                        if (firstMissing != null && (firstMissing.QualityFlags[0] != row.QualityFlags[0] ||
                            firstMissing.BasePreviousUtc != row.BasePreviousUtc || firstMissing.BaseNextUtc != row.BaseNextUtc))
                            FinishGap();
                        firstMissing ??= row;
                        lastMissing = row;
                        missing++;
                    }
                }
                FinishGap();
            }
            result.Add(new(flight.SourceFile, rover[0].TimestampUtc.ToUniversalTime(), rover[^1].TimestampUtc.ToUniversalTime(),
                rover.Length, exact, interpolated, gaps.ToArray()));
        }
        return result.ToArray();
    }
}
