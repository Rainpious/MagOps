using System.Globalization;
using System.IO.Compression;
using Microsoft.VisualBasic.FileIO;
using MagOps.Core.Coordinates;
using MagOps.Core.Geomagnetics;

namespace MagOps.Infrastructure.Services;

public sealed record OasisMapPoint(double X, double Y, double Field);
public sealed record OasisSurveyLine(string Name, string Pass, string TaskId, List<OasisMapPoint> Points);
public sealed record OasisSurveyHeader(IReadOnlyList<string> MissingColumns, bool HasLine,
    IReadOnlyDictionary<string, string> Channels, bool DerivesFromRigai)
{
    public bool Ready => MissingColumns.Count == 0;

    public string Message => Ready
        ? $"已识别测线 {Channels["Line"]} 和磁场 {Channels["Field"]}。" +
            (DerivesFromRigai ? "将按采集日期、经纬度和实测海拔计算 IGRF、T0 与 dTgz。" : "")
        : (HasLine ? "成图表缺少字段：" : "请先完成分线。成图表缺少字段：") + string.Join("、", MissingColumns) + "。";
}

public sealed record OasisRigaiDerivation(double T0Nt, int InputRows, int ExcludedInvalidMagRows,
    string IgrfSource, string IgrfSha256)
{
    public string Formula => MagneticPreLevelProcessingService.Formula;
}

public sealed record OasisSurveyInput(List<OasisSurveyLine> Lines, bool IsLevelled, double Meridian,
    double Inclination, double GridDeclination, double TotalField, double MaxPositionErrorM)
{
    public IReadOnlyDictionary<string, string> SourceChannels { get; init; } = new Dictionary<string, string>();
    public OasisRigaiDerivation? RigaiDerivation { get; init; }

    public static bool IsSurveyFile(string path) => path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".csv.gz", StringComparison.OrdinalIgnoreCase);

    public static string FindProcessingFile(string directory, GeneratedArtifactContext context, string latestExport,
        CancellationToken token)
    {
        if (!Directory.Exists(directory)) return "";
        var paths = new DirectoryInfo(directory).EnumerateFiles()
            .Where(f => IsSurveyFile(f.Name))
            .OrderByDescending(f => f.FullName.Equals(latestExport, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var rigaiSources = new List<string>();
        foreach (var file in paths)
        {
            token.ThrowIfCancellationRequested();
            if (DiurnalArtifactBundle.Outputs.Any(entry => entry.Value.Stage != "prelevel_dtgz" &&
                (file.Name.Equals(entry.Key, StringComparison.OrdinalIgnoreCase) ||
                 file.Name.Equals(GeneratedArtifactIdentity.TaggedName(entry.Key, entry.Value.Stage), StringComparison.OrdinalIgnoreCase)))) continue;
            try
            {
                var header = InspectHeader(file.FullName);
                if (!header.Ready) continue;
                if (header.DerivesFromRigai)
                {
                    rigaiSources.Add(file.FullName);
                    continue;
                }
                Read(file.FullName, context, token);
                return file.FullName;
            }
            catch (Exception ex) when (IsInvalidCandidate(ex)) { }
        }
        foreach (string file in rigaiSources)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Read(file, context, token);
                return file;
            }
            catch (Exception ex) when (IsInvalidCandidate(ex)) { }
        }
        return "";

        static bool IsInvalidCandidate(Exception exception) => exception is IOException or InvalidDataException or
            UnauthorizedAccessException or MalformedLineException or FormatException or ArgumentException or System.Text.Json.JsonException;
    }

    public static OasisSurveyHeader InspectHeader(string path)
    {
        using var file = File.OpenRead(path);
        using Stream stream = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(file, CompressionMode.Decompress) : file;
        using var reader = new TextFieldParser(stream, System.Text.Encoding.UTF8, true);
        reader.SetDelimiters(",");
        var header = reader.ReadFields() ?? throw new InvalidDataException("CSV 没有表头。");
        return ResolveColumns(header, requireMapChannels: true).Header;
    }

    private sealed record SurveyColumns(OasisSurveyHeader Header, int Line, int Pass, int Task,
        int X, int Y, int Longitude, int Latitude, int Inclination, int Declination, int TotalField, int Field,
        int Date, int Altitude, int RawMag, bool IsLevelled);

    private static SurveyColumns ResolveColumns(string[] header, bool requireMapChannels)
    {
        var missing = new List<string>();
        var mapping = new Dictionary<string, string>();
        int Channel(string role, bool required, params string[] aliases)
        {
            int index = SurveyTableChannels.Find(header, aliases);
            if (index >= 0) mapping[role] = header[index].Trim();
            else if (required) missing.Add(string.Join(" 或 ", aliases));
            return index;
        }

        int line = Channel("Line", true, SurveyTableChannels.Line);
        int pass = Channel("LinePass", false, "LinePass"), task = Channel("LineTaskId", false, "LineTaskId");
        int x = Channel("X", true, "X", "Easting"), y = Channel("Y", true, "Y", "Northing");
        int lon = Channel("Longitude", true, SurveyTableChannels.Longitude);
        int lat = Channel("Latitude", true, SurveyTableChannels.Latitude);
        int field = Channel("Field", true, requireMapChannels ? ["dT", "dTgz", "rigai"] : ["dT", "dTgz"]);
        bool usesRigai = field >= 0 && header[field].Trim().Equals("rigai", StringComparison.OrdinalIgnoreCase);
        bool requiresIgrfColumns = requireMapChannels && !usesRigai;
        int inc = Channel("Inc", requiresIgrfColumns, "Inc");
        int dec = Channel("Dec", requiresIgrfColumns, "Dec");
        int tof = Channel("Tof", requiresIgrfColumns, "Tof");
        int date = Channel("Date", usesRigai, SurveyTableChannels.Date);
        Channel("Time", false, SurveyTableChannels.Time);
        int altitude = Channel("Altitude", usesRigai, SurveyTableChannels.Altitude);
        int rawMag = Channel("RawMag", false, SurveyTableChannels.RawMag);
        bool levelled = field >= 0 && header[field].Trim().Equals("dT", StringComparison.OrdinalIgnoreCase);
        return new(new(missing, line >= 0, mapping, usesRigai), line, pass, task, x, y, lon, lat,
            inc, dec, tof, field, date, altitude, rawMag, levelled);
    }

    public static OasisSurveyInput Read(string path) => Read(path, CancellationToken.None);
    public static OasisSurveyInput Read(string path, CancellationToken token) => Read(path, null, token);

    public static OasisSurveyInput ReadCheckLines(string path, GeneratedArtifactContext expected) =>
        Read(path, expected, CancellationToken.None, requireMapChannels: false);

    private static OasisSurveyInput Read(string path, GeneratedArtifactContext? expected, CancellationToken token, bool requireMapChannels = true)
    {
        token.ThrowIfCancellationRequested();
        if (File.Exists(path + GeneratedArtifactIdentity.Suffix) ||
            (expected is not null && Path.GetFileName(path).Contains("__MagOps_", StringComparison.OrdinalIgnoreCase)))
        {
            var identity = GeneratedArtifactIdentity.Inspect(path);
            token.ThrowIfCancellationRequested();
            if (identity.Status != "VERIFIED" || identity.IsHistoricalVersion || identity.IsProductionStale || identity.IsProjectSpatialReferenceStale)
                throw new InvalidDataException(identity.Warning ?? "源成果为历史版本或身份校验未通过。");
            var meta = identity.Metadata!;
            if (meta.ProcessingStage.Contains("REVIEW_DRAFT", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(meta.QualityStatus, "REVIEW_DRAFT", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("源成果的阶段标记为复核草稿。");
            if (expected is not null &&
                ((!string.IsNullOrEmpty(meta.ProjectId) && !string.Equals(meta.ProjectId, expected.ProjectId, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrEmpty(meta.WorkareaId) && !string.Equals(meta.WorkareaId, expected.WorkareaId, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException("源成果属于其他项目或工区。");
        }
        if (path.Contains("REVIEW_DRAFT", StringComparison.OrdinalIgnoreCase) ||
            path.Contains(".review-draft", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择已核定的处理用 CSV。当前路径标为复核草稿。");
        using var file = File.OpenRead(path);
        using Stream stream = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(file, CompressionMode.Decompress) : file;
        using var reader = new TextFieldParser(stream, System.Text.Encoding.UTF8, true);
        reader.SetDelimiters(",");
        var header = reader.ReadFields() ?? throw new InvalidDataException("CSV 没有表头。");
        var columns = ResolveColumns(header, requireMapChannels);
        if (!columns.Header.Ready) throw new InvalidDataException(columns.Header.Message);
        int line = columns.Line, pass = columns.Pass, task = columns.Task;
        int[] alternateLineColumns = Enumerable.Range(0, header.Length).Where(i => i != line &&
            header[i].Trim().Equals(header[line].Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        int x = columns.X, y = columns.Y, lon = columns.Longitude, lat = columns.Latitude;
        int inc = columns.Inclination, dec = columns.Declination, tof = columns.TotalField;
        int field = columns.Field;
        bool deriveFromRigai = columns.Header.DerivesFromRigai;
        var igrf = deriveFromRigai ? new IgrfConfigurationService().LoadCurrent() : null;
        var lines = new List<OasisSurveyLine>();
        double cm = double.NaN, maxError = 0, sumInc = 0, sumSin = 0, sumCos = 0, sumField = 0;
        double residualSum = 0;
        int count = 0, excludedInvalidMag = 0;
        while (!reader.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            long rowNumber = reader.LineNumber;
            var row = reader.ReadFields()!;
            if (row.Length != header.Length) throw new InvalidDataException($"第 {rowNumber} 行列数与表头不符。");
            bool Numeric(int i, out double value) => double.TryParse(row[i], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && double.IsFinite(value) && Math.Abs(value) < 1e30;
            double Number(int i) => Numeric(i, out double value) ? value
                : throw new InvalidDataException($"第 {rowNumber} 行 {header[i]} 缺少有效数值。");
            if (deriveFromRigai && columns.RawMag >= 0 && (!Numeric(columns.RawMag, out double rawMag) || rawMag <= 0))
            {
                excludedInvalidMag++;
                continue;
            }
            string name = row[line].Trim(), flight = pass < 0 ? "" : row[pass].Trim();
            string taskId = task < 0 ? "" : row[task].Trim();
            if (alternateLineColumns.Any(i => row[i].Trim() is not ("" or "D0") && row[i].Trim() != name))
                throw new InvalidDataException($"第 {rowNumber} 行的同名线号列互相冲突。");
            if (name.Length == 0) throw new InvalidDataException($"第 {rowNumber} 行缺少测线号。");
            var point = new OasisMapPoint(Number(x), Number(y), Number(field));
            double longitude = Number(lon), latitude = Number(lat);
            if (!double.IsFinite(cm))
            {
                double near = Math.Round(longitude / 3) * 3;
                cm = Enumerable.Range(-2, 5).Select(offset => near + offset * 3)
                    .Where(candidate => candidate >= -180 && candidate <= 180)
                    .MinBy(candidate => Error(candidate));
            }
            double Error(double candidate)
            {
                var en = CoordinateService.GaussKrugerForward(longitude, latitude, candidate);
                return double.Hypot(en.Easting - point.X, en.Northing - point.Y);
            }
            var en = CoordinateService.GaussKrugerForward(longitude, latitude, cm);
            maxError = Math.Max(maxError, double.Hypot(en.Easting - point.X, en.Northing - point.Y));
            if (maxError > 5) throw new InvalidDataException($"第 {rowNumber} 行经纬度与米制高斯投影不符，无法配准 KMZ（误差 {maxError:F1} m）。");
            if (requireMapChannels)
            {
                var north = CoordinateService.GaussKrugerForward(longitude, latitude + 0.00001, cm);
                double declination, inclination, total;
                if (igrf is not null)
                {
                    try
                    {
                        DateOnly date = DateOnly.FromDateTime(
                            IntermediateCsvSegmentationService.ParseSourceTime(row[columns.Date], "00:00:00").Date);
                        var model = IgrfSphericalHarmonicEngine.Evaluate(igrf, latitude, longitude, Number(columns.Altitude), date);
                        (declination, inclination, total) = (model.DeclinationDeg, model.InclinationDeg, model.TotalNt);
                    }
                    catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or InvalidOperationException)
                    {
                        throw new InvalidDataException($"第 {rowNumber} 行无法计算 IGRF。{ex.Message}", ex);
                    }
                    point = point with { Field = point.Field - total };
                    residualSum += point.Field;
                }
                else
                    (declination, inclination, total) = (Number(dec), Number(inc), Number(tof));
                double az = declination * Math.PI / 180 + Math.Atan2(north.Easting - en.Easting, north.Northing - en.Northing);
                sumSin += Math.Sin(az); sumCos += Math.Cos(az);
                if (Math.Abs(inclination) > 90 || total <= 0) throw new InvalidDataException($"第 {rowNumber} 行地磁方向或总场超出范围。");
                sumInc += inclination;
                sumField += total;
            }
            if (lines.Count == 0 || lines[^1].Name != name || lines[^1].Pass != flight || lines[^1].TaskId != taskId)
                lines.Add(new(name, flight, taskId, []));
            lines[^1].Points.Add(point);
            count++;
        }
        if (count == 0) throw new InvalidDataException("CSV 没有有效测点。");
        if (requireMapChannels && lines.Select(l => l.Name).Distinct().Count() < 2)
            throw new InvalidDataException("至少需要两条相邻实测线判断线间空隙。");
        OasisRigaiDerivation? derivation = null;
        if (igrf is not null)
        {
            double t0 = MagneticPreLevelProcessingService.CenteredT0(residualSum, count);
            foreach (var surveyLine in lines)
                for (int index = 0; index < surveyLine.Points.Count; index++)
                    surveyLine.Points[index] = surveyLine.Points[index] with { Field = surveyLine.Points[index].Field + t0 };
            derivation = new(t0, count + excludedInvalidMag, excludedInvalidMag,
                igrf.SourcePath ?? "", igrf.SourceSha256 ?? "");
        }
        return new(lines, columns.IsLevelled, cm, sumInc / count, Math.Atan2(sumSin, sumCos) * 180 / Math.PI, sumField / count, maxError)
        {
            SourceChannels = columns.Header.Channels,
            RigaiDerivation = derivation
        };
    }
}
