namespace MagOps.Core.Processing;

/// <summary>
/// One observation in acquisition order. X/Y and Altitude are in metres, Field is the current working
/// magnetic channel in nT. Line is a continuous run identifier. LineName is the original survey label.
/// Missing optional numbers are NaN. The original RawMag channel is never changed.
/// </summary>
public readonly record struct CleaningPoint(
    double X, double Y, double Field, int Line, double Altitude = double.NaN,
    double RawMag = double.NaN, double Signal = double.NaN, double Seconds = double.NaN,
    string? Status = null, string? LineName = null, string? Day = null, string? Flight = null,
    string? Device = null, bool Masked = false, bool Protected = false, bool AltitudeMasked = false,
    string? Block = null);

/// <summary>Per-operation reason flags. Masks and user protection are retained on the point.</summary>
[Flags]
public enum CleaningFlags
{
    None = 0, InvalidField = 1, InvalidStatus = 2, InvalidPosition = 4, LowSignal = 8,
    Stationary = 16, Spike = 32, AltitudeAnomaly = 64, FlatAltitude = 128,
    Step = 256, Masked = 512, AltitudeMasked = 1024, Interpolated = 2048,
    Constant = 4096, Heading = 8192, Levelling = 16384, Stitch = 32768,
    Protected = 65536, Limited = 131072, ExcludedDirection = 262144, Holdout = 524288,
    Estimated = 1048576, Corrected = 2097152, AltitudeCorrected = 4194304, Crossover = 8388608,
    GradientRejected = 16777216, HeightRejected = 33554432, InsufficientSupport = 67108864
}

/// <summary>
/// Index-preserving trial. Corrections are signed magnetic increments (nT), zero at excluded or
/// unmodified records. AltitudeCorrections are separate (m) and empty for all other operations.
/// Replacing a missing altitude by interpolation has no finite increment and is reported as NaN.
/// </summary>
public sealed record CleaningResult(
    CleaningPoint[] Points, double[] Corrections, CleaningFlags[] Flags,
    IReadOnlyDictionary<string, string> Statistics, IReadOnlyList<string> Warnings)
{
    public double[] AltitudeCorrections { get; init; } = [];
}
