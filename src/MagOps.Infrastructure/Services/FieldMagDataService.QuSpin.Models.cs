namespace MagOps.Infrastructure.Services;

/// <summary>
/// Lightweight, file-scoped clock evidence. The raw count includes malformed clock records and exact repeats.
/// The canonical count is computed after selection and de-duplication across the workarea.
/// </summary>
public sealed record UavAcquisitionSession(
    string AcquisitionSessionId, string InstrumentModel, string InstrumentSerialNumber, string SoftwareVersion,
    int? InstrumentHeaderLine, int? ColumnHeaderLine,
    string SourceTimeBasis, int? SourceUtcOffsetMinutes, FieldMagTimeReferenceStatus ReferenceStatus, string Evidence,
    int RawRecordCount, int CanonicalRecordCount, int InvalidRecordCount, int PendingRecordCount, int ExactDuplicateCount,
    int SameSecondRecordCount, int SuspiciousZeroCount, int MergedLineCount, IReadOnlyList<string> TimeQualityFlags)
{
    public int MissingSensorStatusCount { get; init; }
    public int ZeroSignalCount { get; init; }
    public bool WholeSecondOnly { get; init; }
    public DateTime? FirstSourceDateTime { get; init; }
    public DateTime? LastSourceDateTime { get; init; }
}

/// <summary>
/// On-demand source observation, including rows excluded from the canonical series. Positions start at one.
/// A timestamp is exposed only when the source clock is usable as explicit UTC evidence.
/// </summary>
public sealed record UavClockReading(
    int SourceRecord, int SourceLine, int SourceColumn, int RecordInLine, int SameSecondOrdinal,
    string RawDateText, string RawTimeText, string RawOffsetText,
    DateTime? SourceDateTime, double SourceTimeResolutionMs, int? SourceUtcOffsetMinutes, DateTimeOffset? TimestampUtc,
    double? MagneticFieldNt, double? Signal, string SensorStatus, int? DuplicateOfSourceRecord, IReadOnlyList<string> TimeQualityFlags)
{
    public string GpsStatus { get; init; } = "";
    public bool IsSubsecondReconstructed => false;
}
