using MagOps.Core.Coordinates;

namespace MagOps.Reporting;

internal static class QualityHorizontalCoordinates
{
    public static bool Supports(int epsg) => epsg is 4326 or 3375 or 3168;

    public static (double Lon, double Lat)? ToWgs84(double x, double y, int epsg)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !Supports(epsg)) return null;
        try
        {
            (double lon, double lat) = epsg switch
            {
                3375 => CoordinateProjectionService.Gdm2000RsoInverse(x, y),
                3168 => CoordinateProjectionService.Inverse(x, y, new(Kind: CoordinateProjectionKind.KertauRsoMalaya)),
                _ => (x, y)
            };
            return lon is >= -180 and <= 180 && lat is >= -90 and <= 90 ? (lon, lat) : null;
        }
        catch (ArgumentException) { return null; }
    }
}
