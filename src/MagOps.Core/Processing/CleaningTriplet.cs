using System.Globalization;

namespace MagOps.Core.Processing;

/// <summary>Actual side-line interpolation at the middle observation's axial position.
/// A and B are zero-based input indices in order of increasing axial position, not file
/// order. The sample is A + WeightB * (B - A). For an exact match A == B and WeightB == 0.
/// DistanceM is the positive transverse distance to the middle. Sign is the track sense.</summary>
public readonly record struct CleaningTripletSide(int A, int B, double WeightB, int Sign, double DistanceM,
    double FieldNt, double? HeightM, string? Day, bool Held);

/// <summary>One supported input comparison, before bin and independent-group selection.
/// Left and right refer to the specified positive grid bearing. All indices are zero-based.
/// Heights are side or transverse interpolation minus middle. ResidualNt is middle minus
/// background. SignedDifferenceNt applies the middle track sign for heading only.
/// Day strings retain the source text. CrossDay is null for missing or unrecognised dates.</summary>
public readonly record struct CleaningTriplet(int MiddleIndex, int MiddleSign, string? MiddleDay, bool MiddleHeld,
    double MiddleFieldNt, double? MiddleHeightM, CleaningTripletSide Left, CleaningTripletSide Right,
    double RightFieldWeight, double RightHeightWeight, double BackgroundNt, double? InterpolatedHeightM,
    double SignedDifferenceNt)
{
    public bool Held => MiddleHeld || Left.Held || Right.Held;
    public bool? CrossDay => CompareDates(MiddleDay, Left.Day, Right.Day);
    public double ResidualNt => MiddleFieldNt - BackgroundNt;
    public double? LeftHeightDeltaM => Left.HeightM - MiddleHeightM;
    public double? RightHeightDeltaM => Right.HeightM - MiddleHeightM;
    public double? InterpolatedHeightDeltaM => InterpolatedHeightM - MiddleHeightM;

    private static readonly string[] Formats = ["yyyyMMdd", "yyyy-MM-dd", "yyyy/MM/dd"];
    internal static bool? CompareDates(string? middle, string? left, string? right)
    {
        if (!Day(middle, out var m) || !Day(left, out var l) || !Day(right, out var r)) return null;
        return m != l || m != r;

        static bool Day(string? text, out DateOnly date) => DateOnly.TryParseExact(text?.Trim(),
            Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}

public static partial class CleaningEngine
{
    /// <summary>Replays a point step and synchronously streams its initial triplet support,
    /// including withheld and subsequently rejected candidates. No deduplication or buffering.
    /// The observer must not mutate the input. Discard observed rows on interruption or if the
    /// returned result does not match the archived step. This does not certify fitting use.</summary>
    public static CleaningResult ReplayTriplets(IReadOnlyList<CleaningPoint> points, string operation,
        IReadOnlyDictionary<string, string> parameters, Action<CleaningTriplet> observe, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(observe);
        token.ThrowIfCancellationRequested();
        string id = CleaningCatalog.Id(operation);
        if (id is not ("heading" or "level"))
            throw new ArgumentException("三线对照仅支持方向步骤的三线对照和邻线直接调平。", nameof(operation));
        return new CleaningRun(points, id, parameters, token).ReplayTriplets(observe);
    }
}

internal sealed partial class CleaningRun
{
    private Action<CleaningTriplet>? tripletObserver;

    internal CleaningResult ReplayTriplets(Action<CleaningTriplet> observe)
    {
        if (id == "heading" && options["method"] == "同轨反向复测")
            throw new ArgumentException("同轨反向复测使用两线，无法提供三线对照。");
        tripletObserver = observe;
        return Execute();
    }

    private void ObserveTriplet(Match match, int i, in Sample left, in Sample right, double dl, double dr,
        double fieldWeight, double heightWeight, double background, double height, double signedDifference)
    {
        cancel.ThrowIfCancellationRequested();
        ref readonly var p = ref src[i];
        tripletObserver!(new CleaningTriplet(i, match.Middle.Sign, p.Day, match.Middle.Held, p.Field, HeightOrNull(p.Altitude),
            Side(left, match.Left, dl), Side(right, match.Right!, dr), fieldWeight, heightWeight,
            background, HeightOrNull(height), signedDifference));
        cancel.ThrowIfCancellationRequested();

        static double? HeightOrNull(double h) => double.IsFinite(h) ? h : null;
        CleaningTripletSide Side(in Sample value, Track track, double distance) => new(value.A, value.B, value.Weight,
            track.Sign, distance, value.Field, HeightOrNull(value.Z), src[value.A].Day, track.Held);
    }
}
