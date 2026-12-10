using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using MagOps.Core.Analysis;

namespace MagOps.Reporting;

public sealed record OffsetImportSource(string Path, string Sha256);
public sealed record OffsetImportCrs(int Epsg, string Name);
public sealed record OffsetImportCandidate(string ArchiveEntry, string DesignLine, double MedianDistanceM, double FiniteCoverage);
public sealed record OffsetImportMatch(string ObservedLine, int Records, string Status,
    OffsetImportCandidate? Proposed, OffsetImportCandidate[] Candidates);
public sealed record OffsetImportPreview(OffsetImportSource Observed, OffsetImportSource Design,
    int? Epsg, OffsetImportCrs[] SupportedCrs, string LineColumn, string XColumn, string YColumn,
    int Records, int ObservedLines, int DesignLines, int MissingLineRecords, int? InvalidCoordinates, string Status,
    string? ConfirmationId, OffsetImportMatch[] Matches, string[] Warnings);
public sealed record OffsetCrsTrial(int Epsg, int ObservedLines, int CorrespondingLines, int InvalidCoordinates);
public sealed record OffsetCrsAssessment(OffsetImportPreview? Selected, OffsetCrsTrial[] Candidates, int? SuggestedEpsg);
public sealed record OffsetImportExport(string Directory, string InputEvidence, QualityMetricResult Metric,
    int Lines, int MatchedLines, int EndOutsidePoints);

/// <summary>Imports an already segmented CSV and a ZIP of WGS84 GPX survey endpoints.</summary>
public sealed class QualityOffsetImport
{
    internal const string OriginalObservedRole = "quality-original-observed-csv";
    private static readonly OffsetImportCrs[] Crs =
    [
        new(4326, "WGS 84（经度、纬度）"),
        new(3375, "GDM2000 / Peninsula RSO（东、北，m）"),
        new(3168, "Kertau (RSO) / RSO Malaya（东、北，m）")
    ];
    private static readonly QualityColumns Columns = new(Mother: 0, Longitude: 1, Latitude: 2);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private sealed record DesignLine(string Id, string Entry, string Name, ReportRouteGeometry Geometry, bool WaypointsOnly);
    private sealed record Prepared(OffsetImportPreview Preview, TextTable Table, DesignLine[] Lines);
    private sealed record Input(OffsetImportSource Observed, OffsetImportSource Design, TextTable Observations,
        DesignLine[] Lines, int LineColumn, string[] Warnings);

    public OffsetImportPreview Inspect(string observedCsv, string designZip, int? epsg = null) =>
        Prepare(observedCsv, designZip, epsg).Preview;

    /// <summary>Compares CRS options against the same input files and leaves the selected CRS unchanged.</summary>
    public OffsetCrsAssessment AssessCoordinates(string observedCsv, string designZip, int? selectedEpsg)
    {
        ValidateEpsg(selectedEpsg);
        var input = ReadInput(observedCsv, designZip);
        var previews = new List<OffsetImportPreview>();
        OffsetImportPreview? selected = selectedEpsg is { } epsg ? Trial(epsg) : null;
        if (selected is not null) previews.Add(selected);
        if (selected is null || selected.InvalidCoordinates > 0 || Matched(selected) != selected.ObservedLines ||
            selected.ConfirmationId is null)
            foreach (var option in Crs.Where(option => option.Epsg != selectedEpsg))
                if (Trial(option.Epsg) is { } preview) previews.Add(preview);

        var candidates = previews.Select(p => new OffsetCrsTrial(p.Epsg!.Value,
            p.ObservedLines, Matched(p), p.InvalidCoordinates!.Value)).ToArray();
        var complete = candidates.Where(p => p.ObservedLines > 0 && p.InvalidCoordinates == 0 &&
            p.CorrespondingLines == p.ObservedLines).ToArray();
        return new(selected, candidates, complete.Length == 1 && complete[0].Epsg != selectedEpsg
            ? complete[0].Epsg : null);

        OffsetImportPreview? Trial(int epsg)
        {
            var (x, y) = CoordinateColumns(input.Observations.Headers, epsg);
            return x is { } east && y is { } north ? Prepare(input, epsg, east, north).Preview : null;
        }

        static int Matched(OffsetImportPreview preview) => preview.Matches.Count(m => m.Proposed is not null);
    }

    public OffsetImportExport Run(string observedCsv, string designZip, int epsg, string confirmationId, string output)
    {
        if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException("请选择偏航距成果目录。");
        if (string.IsNullOrWhiteSpace(confirmationId)) throw new ArgumentException("请先预览并确认测线对应。");
        var prepared = Prepare(observedCsv, designZip, epsg);
        var preview = prepared.Preview;
        if (preview.ConfirmationId is null || !string.Equals(preview.ConfirmationId, confirmationId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("当前输入或测线对应与确认时不同，请重新预览。");

        string run = Path.Combine(Path.GetFullPath(output), "偏航距_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        string normalized = Path.Combine(run, "实飞点_WGS84.csv");
        string kml = Path.Combine(run, "设计参考线.kml");
        string evidence = Path.Combine(run, "偏航距输入与对应.json");
        using (var writer = new StreamWriter(normalized, false, new UTF8Encoding(true)))
        {
            writer.WriteLine("MotherLine,Longitude,Latitude");
            foreach (var row in prepared.Table.Rows)
                writer.WriteLine(string.Join(",", row.Select(Csv)));
        }
        var links = prepared.Lines.ToDictionary(x => (x.Entry, x.Name));
        var confirmed = preview.Matches.Where(m => m.Proposed is not null)
            .Select(m => (m.ObservedLine, Line: links[(m.Proposed!.ArchiveEntry, m.Proposed.DesignLine)])).ToArray();
        XNamespace ns = "http://www.opengis.net/kml/2.2";
        new XDocument(new XElement(ns + "kml", new XElement(ns + "Document",
            confirmed.Select(link => new XElement(ns + "Placemark", new XElement(ns + "name", link.ObservedLine),
                new XElement(ns + "LineString", new XElement(ns + "coordinates", string.Join(" ",
                    link.Line.Geometry.Vertices.Select(p => FormattableString.Invariant($"{p.Lon:R},{p.Lat:R}"))))))))))
            .Save(kml);

        File.WriteAllText(evidence, JsonSerializer.Serialize(preview with { Status = "CONFIRMED" }, Json));
        var result = new QualityCheckService().Compute(new()
        {
            SourcePath = normalized, SourceSha256 = QualityCheckService.Hash(normalized),
            Wgs84Confirmed = true, KmlPath = kml, Columns = Columns, Metrics = ["OFFSET"]
        });
        var metric = result.Metrics.Single();
        if (metric.Status == "BLOCKED") throw new InvalidDataException(metric.Note);
        result = result with
        {
            Sources = [.. result.Sources, new(OriginalObservedRole, preview.Observed.Path, preview.Observed.Sha256),
                new("quality-original-design-zip", preview.Design.Path, preview.Design.Sha256),
                new("quality-import-confirmation", evidence, QualityCheckService.Hash(evidence))],
            Warnings = [.. result.Warnings, .. preview.Warnings]
        };
        string exported = QualityCheckService.Export(result, run);
        return new(exported, evidence, metric, result.OffsetLines.Count(line => line.Identity.Length > 0), confirmed.Length,
            result.Details.Count(d => d.ReasonCode == "END_OUTSIDE"));
    }

    private static Prepared Prepare(string observedCsv, string designZip, int? epsg)
    {
        ValidateEpsg(epsg);
        var input = ReadInput(observedCsv, designZip);
        var (x, y) = CoordinateColumns(input.Observations.Headers, epsg);
        if (x is null || y is null)
            throw new InvalidDataException(epsg == 4326 ? "实飞 CSV 缺少经纬度列。" : "实飞 CSV 缺少所选坐标系的水平坐标列。");
        return Prepare(input, epsg, x.Value, y.Value);
    }

    private static void ValidateEpsg(int? epsg)
    {
        if (epsg is { } code && Crs.All(crs => crs.Epsg != code))
            throw new ArgumentException("实飞坐标系须选 EPSG:4326、EPSG:3375 或 EPSG:3168。");
    }

    private static Input ReadInput(string observedCsv, string designZip)
    {
        var observed = Source(observedCsv, ".csv", "实飞 CSV");
        var design = Source(designZip, ".zip", "设计航线 ZIP");
        var input = new TextTableAnalysisService().Read(observed.Path);
        int lineColumn = Column(input.Headers, "测线", "Line", "LineName", "MotherLine", "测线", "线号", "母线")
            ?? throw new InvalidDataException("实飞 CSV 缺少测线列。");
        if (input.Rows.Count == 0) throw new InvalidDataException("实飞 CSV 没有数据记录。");
        var warnings = new List<string>();
        var lines = ReadDesign(design.Path, warnings);
        if (QualityCheckService.Hash(design.Path) != design.Sha256 || QualityCheckService.Hash(observed.Path) != observed.Sha256)
            throw new IOException("实飞表或航线包在读取中发生变化，请重新导入。");
        return new(observed, design, input, lines, lineColumn, warnings.ToArray());
    }

    private static (int? X, int? Y) CoordinateColumns(string[] headers, int? epsg) => epsg switch
    {
        4326 => (Column(headers, "经度", "Longitude", "Lon", "经度", "X"),
            Column(headers, "纬度", "Latitude", "Lat", "纬度", "Y")),
        null => (Column(headers, "东坐标或经度", "X", "Easting", "Longitude", "Lon", "东坐标", "经度"),
            Column(headers, "北坐标或纬度", "Y", "Northing", "Latitude", "Lat", "北坐标", "纬度")),
        _ => (Column(headers, "东坐标", "X", "Easting", "东坐标"),
            Column(headers, "北坐标", "Y", "Northing", "北坐标"))
    };

    private static Prepared Prepare(Input sources, int? epsg, int xColumn, int yColumn)
    {
        var (observed, design, input, lines, lineColumn, storedWarnings) = sources;
        var warnings = new List<string>(storedWarnings);
        int invalid = 0, missing = 0;
        var table = new TextTable(["MotherLine", "Longitude", "Latitude"], new(input.Rows.Count), ',', ".csv");
        foreach (var row in input.Rows)
        {
            string id = Cell(row, lineColumn);
            if (id.Length == 0) missing++;
            var point = epsg is { } crs ? ConvertPoint(Cell(row, xColumn), Cell(row, yColumn), crs) : null;
            if (epsg is not null && point is null) invalid++;
            table.Rows.Add([id, point?.Lon.ToString("R", CultureInfo.InvariantCulture) ?? "", point?.Lat.ToString("R", CultureInfo.InvariantCulture) ?? ""]);
        }
        if (invalid > 0) warnings.Add($"{invalid} 条记录的坐标无效或超出所选坐标系适用范围，保留原记录号。");
        if (missing > 0) warnings.Add($"{missing} 条记录缺少测线身份，保留原记录号。");

        var matches = epsg is null ? [] : Match(table, lines);
        string state = epsg is null ? "CRS_REQUIRED" : matches.Any(m => m.Proposed is not null)
            ? "MATCH_CONFIRMATION_REQUIRED" : "NO_UNIQUE_MATCH";
        if (epsg is not null)
        {
            int unresolved = matches.Count(m => m.Proposed is null);
            if (unresolved > 0) warnings.Add($"{unresolved} 条实飞线待核对应，已确认的其他测线可继续计算。");
        }
        var preview = new OffsetImportPreview(observed, design, epsg, [.. Crs], input.Headers[lineColumn],
            input.Headers[xColumn], input.Headers[yColumn], input.Rows.Count,
            table.Rows.Select(row => row[0]).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).Count(), lines.Length, missing,
            epsg is null ? null : invalid, state, null, matches, warnings.ToArray());
        if (state == "MATCH_CONFIRMATION_REQUIRED")
            preview = preview with { ConfirmationId = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(preview, Json))) };
        return new(preview, table, lines);
    }

    private static OffsetImportMatch[] Match(TextTable table, DesignLine[] lines)
    {
        var byId = lines.ToDictionary(d => d.Id);
        var spatial = QualityRouteCatalog.SuggestSpatial(lines.Select(line =>
            (new QualityRouteEntry(line.Id, line.Name, ""), line.Geometry)).ToArray(), table, Columns).ToLookup(c => c.Identity);
        var matches = table.Rows.Where(r => r[0].Length > 0).GroupBy(r => r[0], StringComparer.Ordinal)
            .Select(group =>
            {
                var candidates = spatial[group.Key].Select(c => new OffsetImportCandidate(byId[c.KmlPath].Entry,
                    c.Placemark, c.MedianDistanceM, c.ComputablePointRatio)).ToArray();
                var best = candidates.FirstOrDefault();
                string status = best is null ? "NO_CANDIDATE" :
                    candidates.Length > 1 && (candidates[1].FiniteCoverage >= .8) == (best.FiniteCoverage >= .8) &&
                    Math.Abs(candidates[1].MedianDistanceM - best.MedianDistanceM) <= 1e-4 ? "AMBIGUOUS" : "PROPOSED";
                return new OffsetImportMatch(group.Key, group.Count(), status, status == "PROPOSED" ? best : null, candidates);
            }).ToArray();
        var conflicts = matches.Where(m => m.Proposed is not null)
            .GroupBy(m => (m.Proposed!.ArchiveEntry, m.Proposed.DesignLine))
            .Where(g => g.Count() > 1).SelectMany(g => g.Select(m => m.ObservedLine)).ToHashSet(StringComparer.Ordinal);
        return matches.Select(m => conflicts.Contains(m.ObservedLine) ? m with { Proposed = null, Status = "DESIGN_CONFLICT" } : m).ToArray();
    }

    private static DesignLine[] ReadDesign(string path, List<string> warnings)
    {
        using var zip = ZipFile.OpenRead(path);
        var lines = new List<DesignLine>();
        static bool IsGpx(ZipArchiveEntry entry) => Path.GetExtension(entry.FullName).Equals(".gpx", StringComparison.OrdinalIgnoreCase);
        static bool NeedsLegacyName(ZipArchiveEntry entry) => IsGpx(entry) && entry.FullName.Contains('�');
        // Older Chinese ZIP tools may store GBK names without the UTF-8 bit.
        using var legacyZip = zip.Entries.Any(NeedsLegacyName)
            ? ZipFile.Open(path, ZipArchiveMode.Read, CodePagesEncodingProvider.Instance.GetEncoding(54936)!)
            : null;
        var entries = zip.Entries.Select((entry, index) => NeedsLegacyName(entry) ? legacyZip!.Entries[index] : entry)
            .Where(IsGpx).OrderBy(e => e.FullName, StringComparer.Ordinal).ToArray();
        foreach (var entryGroup in entries.GroupBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
        {
            if (entryGroup.Count() != 1)
            {
                warnings.Add($"ZIP 条目重复，待核：{entryGroup.Key}");
                continue;
            }
            var entry = entryGroup.Single();
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024
            });
            XDocument doc;
            try { doc = XDocument.Load(reader); }
            catch (XmlException)
            {
                warnings.Add($"GPX 无法读取，待核：{entry.FullName}");
                continue;
            }
            if (doc.Root is not { } root || root.Name.LocalName != "gpx") continue;
            bool waypointsOnly = !root.Elements().Any(e => e.Name.LocalName is "rte" or "trk");
            var points = root.Elements(root.Name.Namespace + "wpt").Select(point =>
                (Point: point, Label: ((string?)point.Element(root.Name.Namespace + "name") ?? "").Trim().Split('/', 2)))
                .Where(p => p.Label.Length == 2 && p.Label[0] is "0" or "1" && p.Label[1].Trim().Length > 0);
            foreach (var group in points.GroupBy(p => p.Label[1].Trim(), StringComparer.Ordinal))
            {
                var endpoints = group.OrderBy(p => p.Label[0], StringComparer.Ordinal).ToArray();
                if (endpoints.Length != 2 || endpoints[0].Label[0] == endpoints[1].Label[0] ||
                    Vertex(endpoints[0].Point) is not { } start || Vertex(endpoints[1].Point) is not { } end || start == end)
                {
                    warnings.Add($"GPX 端点缺失、重复或无效，待核：{entry.FullName} / {group.Key}");
                    continue;
                }

                var geometry = new ReportRouteGeometry { Vertices = [start, end], AltitudeMode = "clampToGround" };
                lines.Add(new($"design-{lines.Count + 1:D6}", entry.FullName, group.Key, geometry, waypointsOnly));
            }
        }
        if (lines.Count == 0) throw new InvalidDataException("航线 ZIP 中没有可用的 GPX 测线端点对（0/线号、1/线号）。");
        // A route export can carry rounded copies of the dedicated endpoint waypoints.
        // Scope that preference to the same archive directory and label.
        static (string Folder, string Name) Key(DesignLine line) =>
            (line.Entry[..(line.Entry.LastIndexOf('/') + 1)], line.Name);
        var dedicated = lines.Where(line => line.WaypointsOnly).Select(Key).ToHashSet();
        var selected = lines.Where(line => line.WaypointsOnly || !dedicated.Contains(Key(line))).ToArray();
        if (selected.Length != lines.Count)
            warnings.Add($"同目录已有专用测线端点，跳过架次 GPX 内重复的 {lines.Count - selected.Length} 对端点。");
        return selected;
    }

    private static ReportRouteGeometry.Vertex? Vertex(XElement point)
    {
        var xy = ConvertPoint((string?)point.Attribute("lon") ?? "", (string?)point.Attribute("lat") ?? "", 4326);
        return xy is { } p ? new(p.Lon, p.Lat, null) : null;
    }

    private static (double Lon, double Lat)? ConvertPoint(string x, string y, int epsg)
    {
        if (!double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out double east) ||
            !double.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out double north)) return null;
        return QualityHorizontalCoordinates.ToWgs84(east, north, epsg);
    }

    private static OffsetImportSource Source(string input, string extension, string role)
    {
        if (string.IsNullOrWhiteSpace(input) || !Path.GetExtension(input).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"请选择{role}文件。");
        string path = Path.GetFullPath(input);
        return new(path, QualityCheckService.Hash(path));
    }

    private static int? Column(string[] headers, string role, params string[] names)
    {
        // Priority lets explicit geographic headings take precedence over generic X/Y in geographic mode.
        foreach (string name in names)
        {
            var indices = Enumerable.Range(0, headers.Length).Where(i => string.Equals(headers[i].Trim(),
                name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (indices.Length == 1) return indices[0];
            if (indices.Length > 1) throw new InvalidDataException($"实飞 CSV 的{role}列重复：{name}。");
        }
        return null;
    }

    private static string Cell(string[] row, int index) => index < row.Length ? row[index].Trim() : "";
    private static string Csv(string cell) => "\"" + cell.Replace("\"", "\"\"") + "\"";
}
