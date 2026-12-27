namespace MagOps.Core.Processing;

public enum SeamMode { Continuation, Parallel }

/// <summary>One original observation, with two comparable magnetic channels (nT).
/// X/Y and AltitudeM are metres. Pass NaN for unavailable or incompatible altitude.
/// Masked excludes a point if either stage cannot use it. Protection and holdout are annotations.</summary>
public readonly record struct SeamSample(int RecordId, long SourceRow, double X, double Y,
    double BeforeNt, double AfterNt, double AltitudeM = double.NaN,
    bool Protected = false, bool Holdout = false, bool Masked = false);

/// <summary>A user-selected leg in original record order. SourceKey identifies the source table
/// across its processing versions. Identifiers and original data row numbers are local to that source.</summary>
public sealed record SeamLeg(string SourceKey, int SegmentId, string Line,
    IReadOnlyList<SeamSample> Points, string? Day = null, string? Flight = null);

/// <summary>Only common valid observations. Ranges are inclusive and preserve gaps.
/// Extrapolation is measured outside the interval of supported bin centres, not raw endpoints.</summary>
public sealed record SeamSupport(int Count, int Bins, int Protected, int Holdout, int HeightCount,
    string RecordIds, string SourceRows, double? MinAlongM, double? MaxAlongM, double? ExtrapolationM);

/// <summary>First minus second. A continuation compares fits at AlongM, with a stated window.
/// A parallel comparison uses observed medians in the 10 m bin starting at AlongM.</summary>
public sealed record SeamComparison(int? WindowM, double AlongM, SeamSupport First, SeamSupport Second,
    double? BeforeNt, double? AfterNt, double? HeightDifferenceM);

/// <summary>Signed and absolute medians over the same comparable windows or bins.
/// Positive GapM means separation, zero means contact, negative means overlap.
/// GapM uses original positions, BinGapM uses comparable terminal bin centres.
/// Full-leg support is separate from the actual support in each detail.</summary>
public sealed record SeamResult(SeamMode Mode, double Azimuth, bool FirstAtHigherAlong,
    double? GapM, double? BinGapM, double? JoinAlongM, double CrossSpacingM,
    double? BeforeNt, double? AfterNt, double? MedianAbsBeforeNt, double? MedianAbsAfterNt,
    int Comparable, int Increased, SeamSupport First, SeamSupport Second,
    IReadOnlyList<SeamComparison> Details, IReadOnlyList<string> Warnings)
{
    public double? JoinX { get; init; }
    public double? JoinY { get; init; }
}
