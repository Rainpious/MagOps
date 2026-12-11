using System.Globalization;
using System.Text.RegularExpressions;
using MagOps.Core.Coordinates;
using MagOps.Core.Routes;

namespace MagOps.Infrastructure.Services;

public sealed record CoordinateFileImport(
    string InputText, CoordinateInputMode Mode, int Count,
    XyAxisOrder? AxisOrder = null, bool GeographicKml = false,
    bool IsRange = true, bool ConnectPoints = true, IReadOnlyList<SpatialPolygon>? FullBoundary = null, double? EncodedMeridian = null);

public static class CoordinateFileImportService
{
    public static readonly string[] Extensions = [".kml", ".ply", ".csv", ".txt"];

    public static CoordinateFileImport Read(string path, CoordinateInputMode currentMode, string? separators = null)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".kml" => ReadKml(path),
            ".ply" => ReadPly(path),
            ".csv" or ".txt" => ReadTable(path, currentMode, separators),
            _ => throw new InvalidDataException("请选择 KML、Oasis PLY、CSV 或 TXT 坐标文件。")
        };
    }

    private static CoordinateFileImport ReadKml(string path)
    {
        var polygons = SpatialGeometryService.ParseKmlPolygons(path, requireCompleteRings: true);
        if (polygons.Count > 0)
        {
            if (polygons.Count > 1 || polygons[0].InnerRings.Count > 0)
                return new("", CoordinateInputMode.DecimalDegrees, polygons.Sum(p => p.OuterRing.Count +
                    p.InnerRings.Sum(r => r.Count)), GeographicKml: true, FullBoundary: polygons);

            var ring = polygons[0].OuterRing;
            return new(FormatRows(ring.Select(p => new CoordinateInputPair(Number(p.Longitude), Number(p.Latitude)))),
                CoordinateInputMode.DecimalDegrees, ring.Count, GeographicKml: true);
        }

        var geometries = SpatialGeometryService.ParseKml(path);
        bool pointSet = geometries.Count > 0 && geometries.All(g => g.Type == "Point");
        if (!pointSet && (geometries.Count != 1 || geometries[0].Type is not ("LineString" or "Track")))
            throw new InvalidDataException("请选择含边界、点集或一条轨迹的 KML。包含多条独立轨迹时，请按轨迹分别导入。");
        var rows = geometries.SelectMany(g => g.Coordinates.Select(p => new CoordinateInputPair(
            Number(p.Longitude), Number(p.Latitude), pointSet ? g.Name : null))).ToArray();
        return new(FormatRows(rows), CoordinateInputMode.DecimalDegrees, rows.Length,
            GeographicKml: true, IsRange: false, ConnectPoints: !pointSet);
    }

    private static CoordinateFileImport ReadPly(string path)
    {
        var points = new PlySurveyLineService().ReadBoundary(path);
        if (points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            throw new InvalidDataException("PLY 坐标中含非有限数值。");
        bool HasBand(double value) => Math.Abs(value) >= 10_000_000 && RouteCoordinateMath.IsGkEastingLike(value);
        bool bandFirst = points.All(p => HasBand(p.X));
        bool bandSecond = points.All(p => HasBand(p.Y));
        var axes = points.Select(p => RouteCoordinateMath.ResolveProjectedEN(p.X, p.Y).Axis).Distinct().ToArray();
        XyAxisOrder? axis = (bandSecond && !bandFirst) || axes is ["X=N / Y=E"] ? XyAxisOrder.NorthingEasting :
            (bandFirst && !bandSecond) || axes is ["X=E / Y=N"] ? XyAxisOrder.EastingNorthing : null;
        double? meridian = null;
        double prefix = 0;
        if (bandFirst != bandSecond)
        {
            var bands = points.Select(p => Math.Floor(Math.Abs(bandFirst ? p.X : p.Y) / 1_000_000)).Distinct().ToArray();
            if (bands.Length != 1) throw new InvalidDataException("PLY 含多个高斯带号，请按投影带分别导入。");
            meridian = 3 * bands[0];
            prefix = bands[0] * 1_000_000;
        }

        int count = points.Count > 1 && points[0] == points[^1] ? points.Count - 1 : points.Count;
        if (points.Take(count).Distinct().Count() < 3) throw new InvalidDataException("PLY 工区边界至少需要三个不同的点。");
        return new(FormatRows(points.Take(count).Select(p => new CoordinateInputPair(
                Number(bandFirst && prefix > 0 ? p.X - Math.CopySign(prefix, p.X) : p.X),
                Number(bandSecond && prefix > 0 ? p.Y - Math.CopySign(prefix, p.Y) : p.Y)))),
            CoordinateInputMode.ProjectedXY, count, AxisOrder: axis, EncodedMeridian: meridian);
    }

    private static CoordinateFileImport ReadTable(string path, CoordinateInputMode currentMode, string? separators)
    {
        var (records, encoding, _) = DelimitedTextReader.ReadRows(path);
        string[] headers = records[0].Length == 1
            ? SplitColumns(records[0][0])
            : records[0];
        var names = headers.Select(Header).ToArray();
        int Find(params string[] aliases) => Array.FindIndex(names, name => aliases.Contains(name, StringComparer.Ordinal));
        int lon = Find("经度", "经度十进制度", "londeg", "lon", "longitude", "lng", "经度度分秒");
        int lat = Find("纬度", "纬度十进制度", "latdeg", "lat", "latitude", "纬度度分秒");
        int east = Find("e", "east", "easting", "东", "东坐标", "东坐标m", "eastingm");
        int north = Find("n", "north", "northing", "北", "北坐标", "北坐标m", "northingm");
        int x = Find("x", "xm", "x坐标", "横坐标");
        int y = Find("y", "ym", "y坐标", "纵坐标");
        int id = Find("点号", "点名", "点编号", "点位", "序号", "编号", "pointid", "coordinateid", "point", "id", "name");
        int parameter = Find("参数");
        bool firstIsPoint = headers.Length is 2 or 3 && FiniteNumber(headers[^2]) && FiniteNumber(headers[^1]);
        bool named = !firstIsPoint && (lon >= 0 || lat >= 0 || east >= 0 || north >= 0 || x >= 0 || y >= 0);
        if (named)
        {
            bool geographic = lon >= 0 && lat >= 0;
            bool namedAxes = east >= 0 && north >= 0;
            int first = geographic ? lon : namedAxes ? east : x;
            int second = geographic ? lat : namedAxes ? north : y;
            if (first < 0 || second < 0)
                throw new InvalidDataException("坐标表需要一对完整的经度/纬度、东/北或 X/Y 列。");
            var extracted = new List<CoordinateInputPair>();
            for (int index = 1; index < records.Count; index++)
            {
                var row = records[index].Length == 1 && records[0].Length == 1
                    ? SplitColumns(records[index][0]) : records[index];
                if (row.Length <= Math.Max(first, second))
                    throw new InvalidDataException($"坐标表数据行 {index} 的列数不足。");
                if (parameter >= 0 && parameter < row.Length && row[parameter].Length > 0 &&
                    row[first].Length == 0 && row[second].Length == 0)
                    continue; // MagOps coordinate exports append parameter-only rows.
                if (row[first].Length == 0 || row[second].Length == 0)
                    throw new InvalidDataException($"坐标表数据行 {index} 缺少坐标。");
                extracted.Add(new(row[first], row[second], id >= 0 && id < row.Length ? row[id] : null));
            }
            if (extracted.Count == 0) throw new InvalidDataException("坐标表没有可导入的点。");
            var mode = geographic
                ? (names[lon] == "经度度分秒" || names[lat] == "纬度度分秒" ||
                    !extracted.All(p => FiniteNumber(p.First) && FiniteNumber(p.Second))
                    ? CoordinateInputMode.Dms : CoordinateInputMode.DecimalDegrees)
                : CoordinateInputMode.ProjectedXY;
            var axis = namedAxes && !geographic ? XyAxisOrder.EastingNorthing : (XyAxisOrder?)null;
            return CheckedRows(extracted, mode, separators, axis);
        }

        // Keep the paste parser for free-form DMS and one-coordinate-per-line input.
        var flat = records.Select(row => row.Length == 1 ? SplitColumns(row[0]) : row).ToArray();
        if (flat.All(row => row.Length is 2 or 3 && FiniteNumber(row[^2]) && FiniteNumber(row[^1])))
        {
            var points = flat.Select(row => new CoordinateInputPair(row[^2], row[^1], row.Length == 3 ? row[0] : null)).ToArray();
            var mode = points.All(p => InRange(p.First, 180) && InRange(p.Second, 90))
                ? CoordinateInputMode.DecimalDegrees : currentMode;
            if (mode == CoordinateInputMode.Dms &&
                points.Any(p => Math.Abs(ParseNumber(p.First)) > 1000 || Math.Abs(ParseNumber(p.Second)) > 1000) &&
                !CanReadDms(points, separators))
                mode = CoordinateInputMode.ProjectedXY;
            return CheckedRows(points, mode, separators);
        }

        string text = File.ReadAllText(path, encoding).Trim();
        var inferred = CoordinateBatchParser.ResolveInputMode(text, currentMode, separators);
        var parsed = CoordinateBatchParser.ParseRows(text, inferred, separators);
        if (parsed.Count == 0) throw new InvalidDataException("坐标文件没有可导入的点。");
        return CheckedRows(parsed, inferred, separators);
    }

    private static CoordinateFileImport CheckedRows(IReadOnlyList<CoordinateInputPair> rows, CoordinateInputMode mode,
        string? separators, XyAxisOrder? axis = null)
    {
        for (int index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            bool valid = mode switch
            {
                CoordinateInputMode.DecimalDegrees => InRange(row.First, 180) && InRange(row.Second, 90),
                CoordinateInputMode.ProjectedXY => FiniteNumber(row.First) && FiniteNumber(row.Second),
                _ => CanReadDms([row], separators)
            };
            if (!valid) throw new InvalidDataException($"第 {index + 1} 个坐标与输入格式不符。请核对经度/纬度或 X/Y 列和坐标格式。");
        }
        var normalized = mode == CoordinateInputMode.Dms ? rows : rows.Select(p => p with
        {
            First = Number(ParseNumber(p.First)),
            Second = Number(ParseNumber(p.Second))
        });
        return new(FormatRows(normalized), mode, rows.Count, AxisOrder: axis);
    }

    private static bool CanReadDms(IReadOnlyList<CoordinateInputPair> points, string? separators)
    {
        try
        {
            foreach (var p in points)
            {
                CoordinateService.ParseDms(p.First, "lon", separators);
                CoordinateService.ParseDms(p.Second, "lat", separators);
            }
            return true;
        }
        catch (FormatException) { return false; }
    }

    private static string FormatRows(IEnumerable<CoordinateInputPair> rows) =>
        string.Join(Environment.NewLine, rows.Select(p => string.IsNullOrWhiteSpace(p.PointId)
            ? $"{p.First}\t{p.Second}"
            : $"{Regex.Replace(p.PointId.Trim(), @"[\t\r\n]+", " ")}\t{p.First}\t{p.Second}"));
    private static string[] SplitColumns(string value) =>
        Regex.Split(value.Trim(), @"[\s，；]+", RegexOptions.CultureInvariant);
    private static string Header(string value) => Regex.Replace(value.Trim().ToLowerInvariant(), @"[\s_()（）]+", "");
    private static string Number(double value) => value.ToString("0.#################", CultureInfo.InvariantCulture);
    private static double ParseNumber(string value) => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
    private static bool FiniteNumber(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v);
    private static bool InRange(string value, double limit) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && Math.Abs(v) <= limit;
}
