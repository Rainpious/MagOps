namespace MagOps.Infrastructure.Services;

/// <summary>
/// One workarea and one common cohort for all candidate offsets. Null selections include all sources.
/// ConfirmedUavUtcSources is an explicit path-to-content-SHA-256 mapping for known UTC clocks.
/// It never corrects timestamps or overrides contradictory metadata.
/// </summary>
public sealed record FieldMagTimeComparisonOptions(
    int? ManualOffsetMinutes = null,
    IReadOnlyCollection<string>? SessionIds = null,
    IReadOnlyCollection<string>? UavSourceFiles = null,
    IReadOnlyDictionary<string, string>? ConfirmedUavUtcSources = null);

public enum FieldMagTimeReferenceStatus
{
    ExplicitUtc,
    ConfirmedUtc,
    Unverified,
    Conflicting,
    SourceUnavailable,
    SourceChanged
}

public sealed record FieldMagTimeReference(
    string SourceFile,
    string SourceContentSha256,
    FieldMagTimeReferenceStatus Status,
    string Evidence,
    int Records,
    int EligibleRecords,
    DateTimeOffset? FirstUtc,
    DateTimeOffset? LastUtc)
{
    public bool IsReliable => Status is FieldMagTimeReferenceStatus.ExplicitUtc or FieldMagTimeReferenceStatus.ConfirmedUtc;
    public int ReferenceRecords => IsReliable ? EligibleRecords : 0;
}

/// <summary>An uncovered run of observed rover records, never an inferred continuous sampling interval.</summary>
public sealed record FieldMagTimeGap(
    string Reason,
    DateTimeOffset FirstUtc,
    DateTimeOffset LastUtc,
    int FirstSourceRecord,
    int LastSourceRecord,
    int Records,
    DateTimeOffset? PreviousBaseUtc,
    DateTimeOffset? NextBaseUtc);

/// <summary>One original UAV source file is the flight unit available in the field scan.</summary>
public sealed record FieldMagFlightTimeEvidence(
    string SourceFile,
    DateTimeOffset FirstUtc,
    DateTimeOffset LastUtc,
    int EligibleRecords,
    int ExactRecords,
    int InterpolatedRecords,
    IReadOnlyList<FieldMagTimeGap> Gaps)
{
    public int CoveredRecords => ExactRecords + InterpolatedRecords;
    public int MissingRecords => EligibleRecords - CoveredRecords;
    public double? CoveragePercent => EligibleRecords == 0 ? null : 100d * CoveredRecords / EligibleRecords;
}

public sealed record FieldMagTimeCandidate(
    int OffsetMinutes,
    bool IsManualPreview,
    DateTimeOffset FirstUtc,
    DateTimeOffset LastUtc,
    IReadOnlyList<FieldMagFlightTimeEvidence> Flights)
{
    public int EligibleRecords => Flights.Sum(f => f.EligibleRecords);
    public int ExactRecords => Flights.Sum(f => f.ExactRecords);
    public int InterpolatedRecords => Flights.Sum(f => f.InterpolatedRecords);
    public int CoveredRecords => ExactRecords + InterpolatedRecords;
    public int MissingRecords => EligibleRecords - CoveredRecords;
    public double? CoveragePercent => EligibleRecords == 0 ? null : 100d * CoveredRecords / EligibleRecords;
}

public enum FieldMagTimeScopeStatus
{
    EvidenceOnly,
    NoReliableReference,
    NoEligibleBase,
    DateReviewRequired,
    SourceClockUnavailable
}

/// <summary>Device totals use a union of canonical base points. Never sum coverage from individual sessions.</summary>
public sealed record FieldMagTimeScope(
    string InstrumentSerialNumber,
    string? AcquisitionSessionId,
    IReadOnlyList<GsmAcquisitionSession> SourceSessions,
    IReadOnlyList<string> SourceFiles,
    DateTime? FirstSourceDateTime,
    DateTime? LastSourceDateTime,
    int BaseRecords,
    int AcceptedBaseRecords,
    int PendingDateRecords,
    int MissingSourceClockRecords,
    FieldMagTimeScopeStatus Status,
    IReadOnlyList<FieldMagTimeCandidate> Candidates);

/// <summary>No winning offset, time confidence or production data are produced by a comparison.</summary>
public sealed record FieldMagTimeComparison(
    string AnalysisFingerprint,
    IReadOnlyList<FieldMagTimeReference> References,
    IReadOnlyList<FieldMagTimeScope> Devices,
    IReadOnlyList<FieldMagTimeScope> Sessions,
    int UnassignedBaseRecords)
{
    public int EligibleReferenceRecords => References.Sum(f => f.ReferenceRecords);
}
