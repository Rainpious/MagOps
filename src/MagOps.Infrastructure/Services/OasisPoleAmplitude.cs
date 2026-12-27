using System.Globalization;

namespace MagOps.Infrastructure.Services;

/// <summary>Derived from the actual MAGMAP command. This is not engine telemetry.</summary>
public sealed record OasisPoleAmplitude(double RequestedDegrees, double EquivalentDegrees, string Basis)
{
    public static OasisPoleAmplitude? From(string method, string? command, double inclination)
    {
        if (method != "rtp" || string.IsNullOrWhiteSpace(command)) return null;
        var parts = command.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !parts[0].Equals("REDP", StringComparison.OrdinalIgnoreCase) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var requested) ||
            !double.IsFinite(requested) || Math.Abs(requested) > 90 ||
            !double.IsFinite(inclination) || Math.Abs(inclination) > 90) return null;
        return new(requested, Math.Abs(requested) < Math.Abs(inclination) ? inclination : requested,
            "Oasis montaj MAGMAP REDP (fft2con_redp.htm): |Ia| < |I| => Ia = I");
    }

    public string Description => FormattableString.Invariant(
        $"化极振幅倾角设置为 {RequestedDegrees:0.######}°，按 Oasis REDP 规则折算为 {EquivalentDegrees:0.######}°");
}
