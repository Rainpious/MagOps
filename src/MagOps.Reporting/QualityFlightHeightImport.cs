using System.Globalization;
using System.Text;
using System.Text.Json;
using MagOps.Core;
using MagOps.Core.Analysis;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

public sealed record QualityFlightHeightColumns(int? Line, int? X, int? Y, int? Altitude);

public sealed record QualityFlightHeightLine(string Name, int TotalPoints, int ValidPoints, int NegativePoints,
    double? MeanHeightM, string Status);

public sealed record QualityFlightHeightResult(string Csv, QualityFlightHeightColumns Columns, int? Epsg,
    DemHeightSnapshot Height, IReadOnlyList<string> PointLines, IReadOnlyList<QualityFlightHeightLine> Lines);

/// <summary>DEM-based flight height for an already selected and labelled set of survey observations.</summary>
public static class QualityFlightHeightImport
{
    public static QualityFlightHeightColumns SuggestColumns(TextTable table, int? epsg) =>
        SuggestColumns(table.Headers, epsg) with { Line = QualityHeaderRecognition.Suggest(table).Single(s => s.Field=="mother").Column };

    public static QualityFlightHeightColumns SuggestColumns(IReadOnlyList<string> headers, int? epsg)
    {
        var suggestions = QualityHeaderRecognition.Suggest(headers).ToDictionary(item => item.Field, item => item.Column);
        bool projected = epsg is not null and not 4326;
        return new(suggestions["mother"],
            projected ? Unique(["X", "Easting", "东坐标"]) : suggestions["lon"],
            projected ? Unique(["Y", "Northing", "北坐标"]) : suggestions["lat"],
            suggestions["alt"]);

        int? Unique(string[] aliases)
        {
            var matches = Enumerable.Range(0, headers.Count)
                .Where(index => aliases.Contains(headers[index].Trim(), StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
    }

    public static string ReadDemDatum(string path)
    {
        if (!File.Exists(path)) return "";
        if (!path.EndsWith(".terrain.json", StringComparison.OrdinalIgnoreCase))
            return KnownDatum(new GeoTiffDemSampler(path).VerticalDatum);
        var datums = TerrainLibraryService.ReadSelection(path).Tiles.Select(tile => KnownDatum(tile.HeightDatum))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return datums.Length == 1 ? datums[0] : "";

        static string KnownDatum(string datum) => datum.Trim() is "未确认" or "未声明" ? "" : datum.Trim();
    }

    public static QualityFlightHeightResult Calculate(string csv, string csvSha256, TextTable table,
        QualityFlightHeightColumns columns, int? epsg, DemHeightOptions options, CancellationToken token = default)
    {
        if (table.Rows.Count == 0) throw new InvalidDataException("实飞 CSV 没有观测记录。");
        if (epsg is { } coordinateSystem && !QualityHorizontalCoordinates.Supports(coordinateSystem))
            throw new ArgumentException("未支持所选实飞坐标系。");
        EnsureSourceCurrent(csv, csvSha256);
        if (options.CompatibilityConfirmed && !string.IsNullOrWhiteSpace(options.DemPath))
        {
            string declared = "";
            try { declared = ReadDemDatum(options.DemPath); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            { /* The DEM sampler returns the pointwise availability status. */ }
            if (declared.Length > 0 && !declared.Equals(options.DemHeightDatum.Trim(), StringComparison.OrdinalIgnoreCase))
                options = options with { CompatibilityConfirmed = false, DemHeightDatum = declared };
        }

        var pointLines = new string[table.Rows.Count];
        var samples = new UavMagCanonicalSample[pointLines.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var row = table.Rows[i];
            var coordinate = epsg is { } system && Number(row, columns.X) is { } x && Number(row, columns.Y) is { } y
                ? QualityHorizontalCoordinates.ToWgs84(x, y, system) : null;
            pointLines[i] = Field(row, columns.Line);
            samples[i] = new(default, coordinate?.Lon, coordinate?.Lat, Number(row, columns.Altitude),
                null, null, null, "", null, "", csv, i + 1, []);
        }
        var height = DemHeightService.Calculate(new FieldMagFolderAnalysis { UavSamples = samples, Fingerprint = csvSha256 },
            options, token);
        var lines = height.Points.GroupBy(point => pointLines[point.InputIndex], StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key.Length == 0).ThenBy(group => group.Key, SurveyLineNameOrder.Comparer)
            .Select(group =>
            {
                double[] valid = group.Select(point => point.AboveGroundHeightM).OfType<double>().ToArray();
                string status = group.Key.Length == 0 ? "缺少测线号" : valid.Length == 0 ? "待补飞高" :
                    valid.Length < group.Count() ? "部分有效" : "有效";
                return new QualityFlightHeightLine(group.Key, group.Count(), valid.Length, valid.Count(value => value < 0),
                    group.Key.Length > 0 && valid.Length > 0 ? valid.Average() : null, status);
            }).ToArray();
        EnsureSourceCurrent(csv, csvSha256);
        return new(csv, columns, epsg, height, pointLines, lines);
    }

    public static string Export(QualityFlightHeightResult result, string directory)
    {
        EnsureSourceCurrent(result.Csv, result.Height.SourceFingerprint);
        if (result.Height.DemSha256.Length > 0 && !DemHeightService.DemIsCurrent(result.Height))
            throw new InvalidDataException("DEM 已改变或不可读取，请重新计算后导出。");
        string target = Path.Combine(directory, "飞高_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") +
            "_" + Guid.NewGuid().ToString("N")[..6]);
        string staging = Path.Combine(directory, ".flight-height-" + Guid.NewGuid().ToString("N"));
        try
        {
            var trace = QualityHeightTrace.Capture(result);
            WriteCsv("飞高逐点明细.csv", "数据记录序号,测线号,经度,纬度,实测海拔（m）,DEM高程（m）,离地飞高（m）,状态",
                result.Height.Points.Select(point => string.Join(",", point.InputIndex + 1,
                    Quote(result.PointLines[point.InputIndex]), Num(point.Source.Longitude), Num(point.Source.Latitude),
                    Num(point.Source.AltitudeM), Num(point.TerrainElevationM), Num(point.AboveGroundHeightM),
                    Quote(DemHeightService.Describe(point.Status)))));
            string basis = Path.Combine(staging, QualityHeightTrace.BasisName);
            AtomicFileWriter.Write(basis, stream => JsonSerializer.Serialize(stream, new
            {
                Algorithm = DemHeightSnapshot.AlgorithmVersion,
                Trace = trace,
                Csv = Path.GetFullPath(result.Csv), result.Columns, result.Epsg, result.Height.SourceFingerprint, result.Height.DemSha256,
                Options = result.Height.DemSha256.Length == 0 ? result.Height.Options :
                    result.Height.Options with { DemPath = Path.GetFullPath(result.Height.Options.DemPath) },
                result.Height.Summary, result.Height.Notice,
                StatusCounts = result.Height.Points.GroupBy(point => point.Status)
                    .ToDictionary(group => group.Key.ToString(), group => group.Count()),
                Statistics = "按已分线 CSV 的测线号汇总有效点的算术平均值。负值保留并计数，缺测线号只列缺项。"
            }, new JsonSerializerOptions { WriteIndented = true }));
            string basisHash = QualityCheckService.Hash(basis);
            WriteCsv(QualityHeightTrace.TableName, QualityHeightTrace.Header,
                result.Lines.Select(line => string.Join(",", Quote(line.Name),
                    line.MeanHeightM?.ToString("F3", CultureInfo.InvariantCulture) ?? "", line.ValidPoints,
                    line.TotalPoints, line.TotalPoints - line.ValidPoints, line.NegativePoints, Quote(line.Status),
                    result.Height.SourceFingerprint, trace.BatchId, basisHash)));
            QualityHeightTrace.Seal(staging, trace, result.Height, basisHash);
            EnsureSourceCurrent(result.Csv, result.Height.SourceFingerprint);
            Directory.Move(staging, target);
        }
        catch
        {
            if (Directory.Exists(staging))
            {
                foreach (string path in Directory.EnumerateFiles(staging)) File.Delete(path);
                Directory.Delete(staging);
            }
            throw;
        }
        return target;

        void WriteCsv(string name, string header, IEnumerable<string> rows) =>
            AtomicFileWriter.Write(Path.Combine(staging, name), stream =>
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(true), leaveOpen: true);
                writer.WriteLine(header);
                foreach (string row in rows) writer.WriteLine(row);
            });
    }

    private static void EnsureSourceCurrent(string path, string sha256)
    {
        if (!File.Exists(path) || QualityCheckService.Hash(path) != sha256)
            throw new InvalidDataException("实飞 CSV 已改变或不可读取，请重新导入后计算。");
    }

    private static string Field(string[] row, int? column) =>
        column is { } index && index >= 0 && index < row.Length ? row[index].Trim() : "";

    private static double? Number(string[] row, int? column) =>
        double.TryParse(Field(row, column), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
        double.IsFinite(value) ? value : null;

    private static string Num(double? value) => value?.ToString("G17", CultureInfo.InvariantCulture) ?? "";
    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}
