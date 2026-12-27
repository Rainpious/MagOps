using System.Security.Cryptography;
using System.Text.Json;

namespace MagOps.Infrastructure.Services;

/// <summary>
/// A projection of actual 19T decisions. Never retain the policy, analysis, source paths or free-text reasons.
/// The raw incremental cache is independent of the effective clock interpretation.
/// </summary>
internal sealed record FieldMagClockTrace
{
    private sealed record Decision(
        string SourceFileStableId, string AcquisitionSessionId, string InstrumentModel, string InstrumentSerialNumber,
        int FirstRecord, int LastRecord, DateTime SourceStart, DateTime SourceEnd,
        DateTimeOffset StartUtc, DateTimeOffset EndUtc,
        int OffsetMinutes, bool Confirmed, string Method, string Status, string? DecisionId,
        int? DecisionRevision, DateOnly? From, DateOnly? Through);

    private readonly string _version;
    private readonly string _original;
    private readonly string _effective;
    private readonly string _scope;
    private readonly int _revision;
    private Decision[] Decisions { get; init; }

    internal FieldMagClockTrace(string version, string original, string effective, FieldMagClockPolicy policy,
        IEnumerable<FieldMagClockSessionApplication> choices, IReadOnlyList<GsmSession> sessions)
    {
        _version = version;
        _original = original;
        _effective = effective;
        _scope = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { policy.ProjectKey, policy.WorkareaKey })));
        _revision = policy.Revision;
        var history = policy.History.ToDictionary(d => d.DecisionId);
        var bounds = sessions.ToDictionary(s => (s.SourceFile, s.SessionStableId));
        Decisions = choices.Where(c => c.IsSelectedSource && c.AppliedOffsetMinutes.HasValue)
            .DistinctBy(c => (c.Session.SourceFileStableId, c.Session.AcquisitionSessionId))
            .OrderBy(c => c.Session.AcquisitionSessionId, StringComparer.Ordinal)
            .Select(c =>
            {
                var s = c.Session;
                var r = c.Resolution;
                var span = bounds[(c.SourceFile, s.AcquisitionSessionId)];
                var d = r.DecisionId is { } id ? history[id] : null;
                string method = r.Status switch
                {
                    FieldMagClockStatus.SessionSelected => "session",
                    FieldMagClockStatus.DevicePeriod => "device_period",
                    _ => "default_utc0"
                };
                return new Decision(s.SourceFileStableId, s.AcquisitionSessionId, s.InstrumentModel,
                    s.InstrumentSerialNumber, s.FirstSourceRecord, s.LastSourceRecord,
                    s.FirstSourceDateTime!.Value, s.LastSourceDateTime!.Value, span.StartTimeUtc, span.EndTimeUtc,
                    c.AppliedOffsetMinutes!.Value, r.CanApply, method, r.Status.ToString(),
                    r.DecisionId, d?.Revision, d?.From, d?.Through);
            }).ToArray();
    }

    internal FieldMagClockTrace Slice(IReadOnlyList<Gsm19TCanonicalSample> rows)
    {
        var ids = rows.Select(p => (p.SourceFileStableId, p.SessionStableId)).ToHashSet();
        return this with { Decisions = Decisions.Where(d => ids.Contains((d.SourceFileStableId, d.AcquisitionSessionId))).ToArray() };
    }

    // Export-time grouping uses the actual input rows after slicing. Never claim a point was interpolated
    // merely because its source clock was active. A fully de-duplicated session is visible on the full analysis.
    private object Report(FieldMagFolderAnalysis input)
    {
        var rows = input.BaseSamples.ToLookup(r => (r.SourceFileStableId, r.SessionStableId));
        var entries = new List<object>();
        foreach (var d in Decisions)
        {
            var points = rows[(d.SourceFileStableId, d.AcquisitionSessionId)];
            var first = points.MinBy(p => p.SourceRecord);
            var last = points.MaxBy(p => p.SourceRecord);
            entries.Add(new
            {
                source_file_stable_id = d.SourceFileStableId,
                acquisition_session_id = d.AcquisitionSessionId,
                instrument_model = d.InstrumentModel,
                instrument_serial_number = d.InstrumentSerialNumber,
                acquisition_first_record = d.FirstRecord,
                acquisition_last_record = d.LastRecord,
                acquisition_source_start = d.SourceStart,
                acquisition_source_end = d.SourceEnd,
                acquisition_start_utc = d.StartUtc.UtcDateTime,
                acquisition_end_utc = d.EndUtc.UtcDateTime,
                offset_minutes = d.OffsetMinutes,
                confirmed = d.Confirmed,
                method = d.Method,
                status = d.Status,
                decision_id = d.DecisionId,
                decision_revision = d.DecisionRevision,
                decision_from = d.From,
                decision_through = d.Through,
                canonical_count = points.Count(),
                eligible_count = points.Count(DiurnalBaseValidityGate.IsEligible),
                first_source_record = first?.SourceRecord,
                last_source_record = last?.SourceRecord,
                source_start = first?.SourceDateTime,
                source_end = last?.SourceDateTime,
                start_utc = first?.TimestampUtc.UtcDateTime,
                end_utc = last?.TimestampUtc.UtcDateTime
            });
        }
        return new
        {
            schema_version = "magops-19t-clock-trace-1",
            effective_version = _version,
            original_scan_fingerprint = _original,
            effective_clock_fingerprint = _effective,
            policy_scope_fingerprint = _scope,
            policy_revision = _revision,
            scope = "canonical_base_input",
            base_records = input.BaseSamples.Count,
            sessions = entries
        };
    }

    internal static string Serialize<T>(FieldMagFolderAnalysis analysis, T manifest, JsonSerializerOptions options)
    {
        if (analysis.ClockTrace is not { } trace)
            return JsonSerializer.Serialize(manifest, options);
        var document = JsonSerializer.SerializeToNode(manifest, options)!.AsObject();
        document.Add("clock_trace", JsonSerializer.SerializeToNode(trace.Report(analysis), options));
        return document.ToJsonString(options);
    }
}
