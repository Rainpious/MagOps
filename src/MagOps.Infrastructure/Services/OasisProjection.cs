using System.Text.Json.Serialization;
using MagOps.Core.Coordinates;

namespace MagOps.Infrastructure.Services;

[JsonConverter(typeof(JsonStringEnumConverter<OasisProjectionMode>))]
public enum OasisProjectionMode { Auto, GaussKruger, Gdm2000Rso, KertauRsoMalaya, Wgs84PeninsulaRso, Wgs84Utm }

public sealed record OasisProjectionAlternative(string Label, double MaxErrorM, double RmsErrorM);

public sealed record OasisProjectionCheck(OasisProjectionMode Mode, ProjectionParameters Parameters, int PointCount,
    double MaxErrorM, double MeanDeltaEastM, double MeanDeltaNorthM, double MeanConvergenceDeg,
    double RmsErrorM, OasisProjectionAlternative? Alternative)
{
    public int? Epsg => Mode switch
    {
        OasisProjectionMode.Gdm2000Rso => 3375,
        OasisProjectionMode.KertauRsoMalaya => 3168,
        OasisProjectionMode.Wgs84Utm => (Parameters.SouthernHemisphere ? 32700 : 32600) + Parameters.UtmZone,
        _ => null
    };
    public bool IsRso => Mode is OasisProjectionMode.Gdm2000Rso or OasisProjectionMode.KertauRsoMalaya or OasisProjectionMode.Wgs84PeninsulaRso;
    [JsonIgnore] public bool RequiresConfirmation => IsRso || Mode == OasisProjectionMode.Wgs84Utm;
    public string Label => RequiresConfirmation ? CoordinateProjectionService.Label(Parameters)
        : $"高斯-克吕格 · {Parameters.Datum} · 中央经线 {Parameters.CentralMeridian:G}°";
    public string ShortLabel => Epsg is int code ? $"EPSG:{code}" : Label;
    public string? CrsDefinition => Mode == OasisProjectionMode.Wgs84PeninsulaRso
        ? CoordinateProjectionService.CustomRsoProj : Epsg is int code ? $"EPSG:{code}" : null;
    public string Comparison => Alternative is { } other
        ? $"{other.Label} 也通过，最大残差 {other.MaxErrorM:0.000###} m。按全表均方根残差推荐。" : "";
    public string Summary => $"{Label}　{PointCount:N0} 点，最大残差 {MaxErrorM:0.000###} m（限值 {OasisProjection.ToleranceM} m）";
    public string Note => Mode switch
    {
        OasisProjectionMode.Gdm2000Rso => CoordinateProjectionService.GdmWarning,
        OasisProjectionMode.KertauRsoMalaya => CoordinateProjectionService.RsoWarning,
        OasisProjectionMode.Wgs84PeninsulaRso => CoordinateProjectionService.CustomRsoWarning,
        OasisProjectionMode.Wgs84Utm => "已按经纬度和原始 XY 核验 UTM 带号及半球，请对照工区坐标定义确认。",
        _ => ""
    };
}

// The supplied X,Y are the grid coordinates. The projection is used only to verify
// them, find the direction of true north and georeference the exported overlays.
internal sealed class OasisProjection(OasisProjectionMode requested, bool includeUtm = false)
{
    internal const double ToleranceM = 5;
    private readonly List<Candidate> candidates = [];
    private int count;

    private sealed class Candidate(OasisProjectionMode mode, ProjectionParameters parameters)
    {
        public readonly ProjectionParameters Parameters = CoordinateProjectionService.Normalize(parameters);
        public double Squares { get; private set; }
        private double maximum, eastSum, northSum, convergenceSum, sumSin, sumCos;
        public double Declination => Math.Atan2(sumSin, sumCos) * 180 / Math.PI;
        public OasisProjectionCheck Get(int n, OasisProjectionAlternative? other) =>
            new(mode, Parameters, n, maximum, eastSum / n, northSum / n, convergenceSum / n, Math.Sqrt(Squares / n), other);

        public double Accumulate(double lon, double lat, double x, double y, double? declination)
        {
            var en = CoordinateProjectionService.Forward(lon, lat, Parameters);
            double dx = x - en.Easting, dy = y - en.Northing;
            double error = double.Hypot(dx, dy);
            if (!double.IsFinite(error) || error > ToleranceM) return error;
            maximum = Math.Max(maximum, error);
            Squares += error * error;
            eastSum += dx;
            northSum += dy;
            if (declination.HasValue)
            {
                // The grid azimuth of projected true north is -gamma. Measure from
                // the modelled point to avoid adding the CSV residual to this vector.
                const double step = 1e-5;
                double sign = 1;
                (double Easting, double Northing) neighbour;
                try { neighbour = CoordinateProjectionService.Forward(lon, lat + step, Parameters); }
                catch (ArgumentException)
                {
                    sign = -1;
                    neighbour = CoordinateProjectionService.Forward(lon, lat - step, Parameters);
                }
                double north = Math.Atan2(sign * (neighbour.Easting - en.Easting), sign * (neighbour.Northing - en.Northing));
                if (!double.IsFinite(north)) throw new ArgumentException("格网方向无效。");
                convergenceSum -= north * 180 / Math.PI;
                double az = declination.Value * Math.PI / 180 + north;
                sumSin += Math.Sin(az);
                sumCos += Math.Cos(az);
            }
            return error;
        }
    }

    private void Start(double lon, double lat)
    {
        void Add(OasisProjectionMode mode, CoordinateProjectionKind kind, double? cm = null)
        {
            if (requested == OasisProjectionMode.Auto || requested == mode)
                candidates.Add(new(mode, new(CentralMeridian: cm, Kind: kind)));
        }
        double near = Math.Round(lon / 3) * 3;
        for (int i = -2; i <= 2; i++)
        {
            double cm = near + i * 3;
            if (cm is >= -180 and <= 180) Add(OasisProjectionMode.GaussKruger, CoordinateProjectionKind.GaussKruger, cm);
        }
        Add(OasisProjectionMode.Gdm2000Rso, CoordinateProjectionKind.Gdm2000Rso);
        Add(OasisProjectionMode.KertauRsoMalaya, CoordinateProjectionKind.KertauRsoMalaya);
        Add(OasisProjectionMode.Wgs84PeninsulaRso, CoordinateProjectionKind.Wgs84PeninsulaRso);
        // The workspace also accepts historical UTM exports. Existing shortcut defaults
        // retain their original candidate set and all candidates must pass the full table.
        if (requested == OasisProjectionMode.Wgs84Utm || (includeUtm && requested == OasisProjectionMode.Auto))
        {
            int zone = Math.Clamp((int)Math.Floor((lon + 180) / 6) + 1,1,60);
            for (int i = -1; i <= 1; i++)
                candidates.Add(new(OasisProjectionMode.Wgs84Utm,new(Kind:CoordinateProjectionKind.Utm,
                    UtmZone:(zone + i + 59) % 60 + 1,SouthernHemisphere:lat < 0)));
        }
    }

    // Eliminate any definition exceeding the limit on even one row. Select the best
    // remaining full-file RMS only after seeing all points, including the final line.
    internal void Check(double lon, double lat, double x, double y, long row, double? declination)
    {
        if (lon is < -180 or > 180 || lat is <= -90 or >= 90)
            throw new InvalidDataException($"第 {row} 行经纬度越界。");
        if (count == 0) Start(lon, lat);
        double minimum = double.PositiveInfinity;
        string? reason = null;
        for (int i = candidates.Count - 1; i >= 0; i--)
        {
            var c = candidates[i];
            try
            {
                double error = c.Accumulate(lon, lat, x, y, declination);
                if (error <= ToleranceM) continue;
                if (error < minimum)
                {
                    minimum = error;
                    reason = $"{CoordinateProjectionService.Label(c.Parameters)} 残差 {error:0.000###} m，超过 {ToleranceM} m。";
                }
            }
            catch (ArgumentException ex) { reason ??= ex.Message; }
            candidates.RemoveAt(i);
        }
        if (candidates.Count == 0)
            throw new InvalidDataException($"第 {row} 行经纬度与 XY 不符。{reason}请核对投影、东距 X、北距 Y 及单位。");
        count++;
    }

    internal (OasisProjectionCheck Check, double GridDeclination) Result()
    {
        var ranked = candidates.OrderBy(c => c.Squares).ToList();
        if (ranked.Count == 0) throw new InvalidDataException("缺少可核验的坐标。");
        if (ranked.Count > 1 && ranked[0].Squares == ranked[1].Squares)
            throw new InvalidDataException("多个投影的全表残差相同，请明确指定成图投影。");
        var other = ranked.Count > 1 ? ranked[1].Get(count, null) : null;
        return (ranked[0].Get(count, other == null ? null : new(other.Label, other.MaxErrorM, other.RmsErrorM)),
            ranked[0].Declination);
    }
}
