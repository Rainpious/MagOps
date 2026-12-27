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
            (DerivesFromRigai ? "将按站差计算 IGRF、T0 与 dTgz。" : "")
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
    public OasisProjectionCheck? ProjectionCheck { get; init; }
    public IReadOnlyDictionary<string, string> SourceChannels { get; init; } = new Dictionary<string, string>();
    public OasisRigaiDerivation? RigaiDerivation { get; init; }
    internal bool ConfirmLegacyField { get; init; }
    // Physical rows of the immediate CSV, in native SampleId order (not raw instrument IDs).
    internal IReadOnlyList<long>? InputRows { get; init; }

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
        var magnetic = new SurveyMagneticColumns(header);
        if (magnetic.HasDeclaration)
            magnetic.Check(reader.ReadFields() ?? throw new InvalidDataException("有效测点表没有声明记录。"), 2);
        return ResolveColumns(path, header, magnetic, requireMapChannels: true).Header;
    }

    private sealed record SurveyColumns(OasisSurveyHeader Header, int Line, int Pass, int Task,
        int X, int Y, int Longitude, int Latitude, int Inclination, int Declination, int TotalField, int Field,
        int Date, int Altitude, int RawMag, bool IsLevelled);

    private static SurveyColumns ResolveColumns(string path, string[] header, SurveyMagneticColumns magnetic, bool requireMapChannels, CancellationToken token = default)
    {
        ProcessingSession.CheckAuditColumns(header);
        var missing = new List<string>();
        var mapping = new Dictionary<string, string>();
        int Channel(string role, bool required, params string[] aliases)
        {
            int index = SurveyTableChannels.Find(magnetic.Names, aliases);
            if (index >= 0) mapping[role] = header[index].Trim();
            else if (required) missing.Add(string.Join(" 或 ", aliases));
            return index;
        }

        int line = SurveyTableChannels.ResolveLegacyLine(path, header, Channel("Line", true, SurveyTableChannels.Line), token);
        if (line >= 0) mapping["Line"] = header[line].Trim();
        int pass = Channel("LinePass", false, "LinePass"), task = Channel("LineTaskId", false, "LineTaskId");
        int x = Channel("X", true, "X", "Easting"), y = Channel("Y", true, "Y", "Northing");
        int lon = Channel("Longitude", true, SurveyTableChannels.Longitude);
        int lat = Channel("Latitude", true, SurveyTableChannels.Latitude);
        string[] available = requireMapChannels
            ? ["dT", "dTgz", "rigai", "RmiFinalNt", "RmiMicrolevelledNt", "RmiPreLevelNt",
                "RmiIgrfCorrectedNt", "RoverBaseDifferenceNt", "miclev"] : ["dT", "dTgz"];
        int field;
        if (magnetic.HasDeclaration)
        {
            if (magnetic.Quantity is not ("站差" or "调平前异常" or "已调平异常") ||
                !requireMapChannels && magnetic.Quantity == "站差")
                throw new InvalidDataException($"当前有效测点表声明为“{magnetic.Quantity}”。不能当作实测异常或站差，请在「数据处理与成图」中核对。");
            field = magnetic.Active;
            mapping["Field"] = header[field].Trim();
        }
        else
        {
            field = Channel("Field", true, available);
            if (field >= 0 && SurveyMagneticColumns.NeedsReview(path,header[field],header))
                throw new InvalidDataException($"文件名或列名提示成品回采。快速入口无法确认 {header[field].Trim()} 的含义，请在「数据处理与成图」中明确输入通道。");
            if (field < 0 && SurveyTableChannels.Find(magnetic.Names, "GridSampledRmiNt") >= 0)
                throw new InvalidDataException("网格回采值不能作为实测磁异常，请在「数据处理与成图」中核验母网格。");
        }
        string name = field < 0 ? "" : magnetic.Names[field].ToLowerInvariant();
        bool usesRigai = name is "rigai" or "roverbasedifferencent";
        bool requiresIgrfColumns = requireMapChannels && !usesRigai;
        int inc = Channel("Inc", requiresIgrfColumns, "Inc", "IgrfInclinationDeg");
        int dec = Channel("Dec", requiresIgrfColumns, "Dec", "IgrfDeclinationDeg");
        int tof = Channel("Tof", requiresIgrfColumns, "Tof", "IgrfTotalFieldNt");
        int date = Channel("Date", usesRigai, SurveyTableChannels.Date);
        Channel("Time", false, SurveyTableChannels.Time);
        int altitude = Channel("Altitude", usesRigai, SurveyTableChannels.Altitude);
        int rawMag = Channel("RawMag", false, SurveyMagneticColumns.Raw);
        bool levelled = name is "dt" or "rmifinalnt" or "rmimicrolevellednt" or "miclev";
        return new(new(missing, line >= 0, mapping, usesRigai), line, pass, task, x, y, lon, lat,
            inc, dec, tof, field, date, altitude, rawMag, levelled);
    }

    public static OasisSurveyInput Read(string path) => Read(path, CancellationToken.None);
    public static OasisSurveyInput Read(string path, CancellationToken token) => Read(path, null, token);

    public static OasisSurveyInput Read(string path, OasisProjectionMode projection, CancellationToken token) =>
        Read(path, null, token, projection: projection);

    public static OasisSurveyInput ReadCheckLines(string path, GeneratedArtifactContext expected) =>
        Read(path, expected, CancellationToken.None, requireMapChannels: false, projection: OasisProjectionMode.GaussKruger);

    internal static void ValidateSource(string path, GeneratedArtifactContext? expected, CancellationToken token)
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
    }

    private static OasisSurveyInput Read(string path, GeneratedArtifactContext? expected, CancellationToken token, bool requireMapChannels = true,
        OasisProjectionMode projection = OasisProjectionMode.Auto)
    {
        ValidateSource(path, expected, token);
        using var file = File.OpenRead(path);
        using Stream stream = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(file, CompressionMode.Decompress) : file;
        using var reader = new TextFieldParser(stream, System.Text.Encoding.UTF8, true);
        reader.SetDelimiters(",");
        var header = reader.ReadFields() ?? throw new InvalidDataException("CSV 没有表头。");
        var magnetic = new SurveyMagneticColumns(header);
        long firstNumber = reader.LineNumber;
        string[]? first = null;
        if (magnetic.HasDeclaration)
        {
            first = reader.ReadFields() ?? throw new InvalidDataException("有效测点表没有声明记录。");
            magnetic.Check(first,firstNumber);
        }
        var columns = ResolveColumns(path, header, magnetic, requireMapChannels, token);
        if (!columns.Header.Ready) throw new InvalidDataException(columns.Header.Message);
        int line = columns.Line, pass = columns.Pass, task = columns.Task;
        int mapPass = requireMapChannels ? SurveyTableChannels.Find(header, OasisPassPlan.Column) : -1;
        int surveySegment = mapPass >= 0 ? SurveyTableChannels.Find(header, "MagOpsSurveySegment") : -1;
        string? previousSegment = null;
        int[] alternateLineColumns = Enumerable.Range(0, header.Length).Where(i => i != line &&
            header[i].Trim().Equals(header[line].Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        int x = columns.X, y = columns.Y, lon = columns.Longitude, lat = columns.Latitude;
        int inc = columns.Inclination, dec = columns.Declination, tof = columns.TotalField;
        int field = columns.Field;
        var zeroTotal = requireMapChannels ? SurveyMagneticColumns.ZeroTotalCheck(header,field) : null;
        bool deriveFromRigai = columns.Header.DerivesFromRigai;
        var igrf = deriveFromRigai ? new IgrfConfigurationService().LoadCurrent() : null;
        var lines = new List<OasisSurveyLine>();
        var coordinates = new OasisProjection(projection);
        double sumInc = 0, sumField = 0;
        double residualSum = 0;
        int count = 0, excludedInvalidMag = 0;
        var inputRows = requireMapChannels && !columns.IsLevelled ? new List<long>() : null;
        while (first != null || !reader.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            long rowNumber = first == null ? reader.LineNumber : firstNumber;
            var row = first ?? reader.ReadFields()!;
            if (first == null) magnetic.Check(row,rowNumber);
            first = null;
            bool Numeric(int i, out double value) => double.TryParse(row[i], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && double.IsFinite(value) && Math.Abs(value) < 1e30;
            double Number(int i) => Numeric(i, out double value) ? value
                : throw new InvalidDataException($"第 {rowNumber} 行 {header[i]} 缺少有效数值。");
            if (zeroTotal?.Invoke(row) == true)
                throw new InvalidDataException($"第 {rowNumber} 行原始总场为零，已传入站差和 {header[field]}。请在“数据处理与成图”中复核屏蔽点，或从原始资料重新处理。");
            if (deriveFromRigai && columns.RawMag >= 0 && (!Numeric(columns.RawMag, out double rawMag) || rawMag <= 0))
            {
                excludedInvalidMag++;
                if (mapPass >= 0) previousSegment = null;
                continue;
            }
            string name = row[line].Trim(), flight = pass < 0 ? "" : row[pass].Trim();
            string taskId = task < 0 ? "" : row[task].Trim();
            if (mapPass >= 0 && taskId.Length > 0 && flight.Length > 0 && row[mapPass].Trim().Length > 0)
                flight = row[mapPass].Trim();
            if (alternateLineColumns.Any(i => row[i].Trim() is not ("" or "D0") && row[i].Trim() != name))
                throw new InvalidDataException($"第 {rowNumber} 行的同名线号列互相冲突。");
            if (name.Length == 0) throw new InvalidDataException($"第 {rowNumber} 行缺少测线号。");
            var point = new OasisMapPoint(Number(x), Number(y), Number(field));
            double longitude = Number(lon), latitude = Number(lat);
            double? trueDeclination = null;
            if (requireMapChannels)
            {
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
                trueDeclination = declination;
                if (Math.Abs(inclination) > 90 || total <= 0) throw new InvalidDataException($"第 {rowNumber} 行地磁方向或总场超出范围。");
                sumInc += inclination;
                sumField += total;
            }
            coordinates.Check(longitude, latitude, point.X, point.Y, rowNumber, trueDeclination);
            string segment = surveySegment >= 0 ? row[surveySegment].Trim() : "";
            if (lines.Count == 0 || previousSegment != segment || lines[^1].Name != name || lines[^1].Pass != flight || lines[^1].TaskId != taskId)
                lines.Add(new(name, flight, taskId, []));
            previousSegment = segment;
            lines[^1].Points.Add(point);
            inputRows?.Add(rowNumber);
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
        var (check, gridDeclination) = coordinates.Result();
        return new(lines, columns.IsLevelled, check.Parameters.CentralMeridian!.Value, sumInc / count,
            gridDeclination, sumField / count, check.MaxErrorM)
        {
            ProjectionCheck = check, InputRows = inputRows,
            SourceChannels = columns.Header.Channels,
            RigaiDerivation = derivation,
            ConfirmLegacyField = !magnetic.HasDeclaration &&
                magnetic.Names[field].ToLowerInvariant() is "rigai" or "dt" or "dtgz"
        };
    }
}
