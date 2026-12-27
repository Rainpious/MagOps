using System.Globalization;
using MagOps.Core.Coordinates;

namespace MagOps.Reporting;

public readonly record struct ReportXY(double East, double North);
public sealed record ReportMapPath(string Kind, string Id, IReadOnlyList<ReportXY> Points);
public sealed record BasicMaterialMap(double Meridian, IReadOnlyList<ReportMapPath> Paths, string Block)
{
    public const string Boundary = "工作范围", Hole = "内环", Design = "主测线设计",
        Measured = "实测主线", Check = "重复线实测", Tie = "联络线实测", TieDesign = "联络线设计";

    // The drawing is a layout and observation record. It never computes a completion area.
    public static BasicMaterialMap Build(ReportSnapshot snapshot, BasicReportData data)
    {
        if (snapshot.Survey == null || !snapshot.Survey.Points.Any(p => p.Role == "SURVEY"))
            throw new InvalidDataException("缺少有母线身份的实测主线。");
        if (data.Corners.Count == 0 || data.Corners.Select(p => p.Block.Trim()).Distinct().Count() != 1)
            throw new InvalidDataException("自动制图需要单一区块的工作范围。多区块请分区引用已核实的实际材料图。");
        string block = data.Corners[0].Block.Trim();
        double? project = snapshot.CentralMeridian;
        if (double.TryParse(snapshot.Inputs.BoundaryCentralMeridian, NumberStyles.Float, CultureInfo.InvariantCulture, out double adopted))
        {
            if (project.HasValue && Math.Abs(adopted - project.Value) > 1e-9)
                throw new InvalidDataException("设计边界与本项目的中央经线不一致，请先核对空间基准。");
            project = adopted;
        }
        if (project is not { } meridian || !double.IsFinite(meridian) || meridian is < -180 or > 180)
            throw new InvalidDataException("自动绘制实际材料图需要确认中央经线。");
        if (!snapshot.Inputs.BoundaryDatum.Equals("WGS84", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("当前自动制图只接受 WGS84 经、纬度。其他基准请核实后使用外部图件。");
        var projection = CoordinateProjectionService.Normalize(new ProjectionParameters("WGS84", meridian));
        ReportXY Point(double lon, double lat)
        {
            if (!double.IsFinite(lon) || !double.IsFinite(lat) || lon is < -180 or > 180 || lat is <= -90 or >= 90 ||
                Math.Abs(Math.IEEERemainder(lon - meridian, 360)) > 6)
                throw new InvalidDataException("存在异常坐标或经度远离所选中央经线，请核对数据范围。");
            var (e, n) = CoordinateProjectionService.Forward(lon, lat, projection);
            if (!double.IsFinite(e) || !double.IsFinite(n)) throw new InvalidDataException("无法将图件数据转换到所选投影。");
            return new(e, n);
        }
        var layers = new List<ReportMapPath>();
        foreach (var ring in data.Corners.GroupBy(p => p.Ring))
        {
            if (ring.Key < 1 || ring.Any(p => p.Longitude == null || p.Latitude == null))
                throw new InvalidDataException("工作范围拐点或环号不完整。");
            var points = ring.Select(p => Point(p.Longitude!.Value, p.Latitude!.Value)).ToList();
            if (points.Distinct().Count() < 3) throw new InvalidDataException("工作范围拐点不足。");
            if (points[0] != points[^1]) points.Add(points[0]);
            layers.Add(new(ring.Key == 1 ? Boundary : Hole, ring.Key.ToString(CultureInfo.InvariantCulture), points));
        }
        if (!layers.Any(p => p.Kind == Boundary)) throw new InvalidDataException("缺少工作范围外环。");
        foreach (var task in snapshot.Inputs.SurveyTasks.Where(t => t.Confirmed && !string.IsNullOrWhiteSpace(t.Evidence) && t.Role is "SURVEY" or "TIE"))
        {
            string layer = task.Role == "TIE" ? TieDesign : Design;
            if (task.DesignStartLon is { } x0 && task.DesignStartLat is { } y0 && task.DesignEndLon is { } x1 && task.DesignEndLat is { } y1)
                layers.Add(new(layer, task.TaskId, new[] { Point(x0, y0), Point(x1, y1) }));
            else if (!string.IsNullOrWhiteSpace(task.KmlPath))
            {
                var source = snapshot.Sources.FirstOrDefault(s => s.Role == "survey-kml" &&
                    string.Equals(s.Path, Path.GetFullPath(task.KmlPath), StringComparison.OrdinalIgnoreCase));
                if (source == null || ReportSnapshotBuilder.Hash(source.Path) != source.Sha256)
                    throw new IOException("自动制图时测线 KML 不属于本次快照或文件有变化。");
                var geometry = ReportRouteGeometry.Read(source.Path, task.Placemark);
                if (ReportSnapshotBuilder.Hash(source.Path) != source.Sha256) throw new IOException("测线 KML 在制图时发生变化。");
                layers.Add(new(layer, task.TaskId, geometry.Vertices.Select(v => Point(v.Lon, v.Lat)).ToArray()));
            }
        }
        if (!layers.Any(p => p.Kind == Design)) throw new InvalidDataException("缺少经确认的主线设计几何。");
        foreach (var run in snapshot.Survey.Points.Where(p => p.Role is "SURVEY" or "CHECK" or "TIE")
                     .GroupBy(p => (p.Role, p.MotherId, p.TaskId, p.Pass, p.Fragment)))
        {
            if (string.IsNullOrWhiteSpace(run.Key.Fragment)) throw new InvalidDataException("实测点缺少连续航段标识。");
            string kind = run.Key.Role switch { "CHECK" => Check, "TIE" => Tie, _ => Measured };
            // Never bridge gaps between tasks, passes or disconnected fragments.
            layers.Add(new(kind, run.Key.Fragment, run.OrderBy(p => p.CsvRow).Select(p => Point(p.Longitude, p.Latitude)).ToArray()));
        }
        return new(meridian, layers, block);
    }
}

public sealed partial class BasicReportStore
{
    public BasicMaterialMap Material(ReportSnapshot snapshot, BasicReportData data)
    {
        CheckContext();
        if (snapshot.ProjectId != projectId || snapshot.WorkareaId != areaId)
            throw new InvalidDataException("实测点集不属于当前报告项目或工区。");
        var map = BasicMaterialMap.Build(snapshot, data);
        var selected = data.DesignLines.Where(l => l.Kind == ReportLineDesign.Tie && l.Basis != ReportLineDesign.Mother).ToList();
        if (selected.Count == 0) return map;
        var evidence = data.Evidence.SingleOrDefault(s => s.Role == "联络线设计文件");
        if (evidence == null || !File.Exists(evidence.Path) || ReportSnapshotBuilder.Hash(evidence.Path) != evidence.Sha256)
            throw new InvalidDataException("本版联络线设计的来源缺失或已变化。");
        var design = ReadTieDesign(evidence.Path);
        if (design.ReferenceOnly || design.Count != selected.Count ||
            selected.Any(l => l.Version != design.Version || l.ReferenceOnly))
            throw new InvalidDataException("自动制图前请选用当前工区已保存的联络线设计。");
        var layers = map.Paths.Where(l => l.Kind != BasicMaterialMap.TieDesign).ToList();
        foreach (var line in design.Lines)
        {
            var row = selected.SingleOrDefault(r => r.Id == line.Id);
            var geometry = line.Design!;
            if (row == null || row.LengthKm != geometry.InsideM / 1000 || row.ExtensionKm != geometry.ExtensionM / 1000
                || !geometry.Datum.Equals("WGS84", StringComparison.OrdinalIgnoreCase) ||
                Math.Abs(geometry.Meridian - map.Meridian) > 1e-9)
                throw new InvalidDataException("联络线设计的身份、长度或投影与图件不一致。");
            var segments = geometry.Inside.AsEnumerable();
            if (row.Basis == ReportLineDesign.IncludingExtension)
                segments = segments.Prepend(geometry.Approach).Append(geometry.Departure);
            foreach (var segment in segments.Where(s => s.Length > 0))
                layers.Add(new(BasicMaterialMap.TieDesign, line.Id,
                    new ReportXY[] { new(segment.Start.X, segment.Start.Y), new(segment.End.X, segment.End.Y) }));
        }
        return map with { Paths = layers };
    }

    public ReportSnapshot ReadStaticTrials(ReportInputs source)
    {
        CheckContext();
        var inputs = new ReportInputs
        {
            StaticTrials = source.StaticTrials,
            ProjectName = source.ProjectName,
            WorkareaName = source.WorkareaName,
            ReportDate = source.ReportDate
        };
        List<ReportSource> sources = [];
        List<ReportFact> facts = [];
        List<string> warnings = [];
        var trials = ReportStaticStatistics.Build(inputs, sources, facts, warnings);
        return new("magops-report-static-1", DateTimeOffset.UtcNow, projectId, areaId, null, inputs, sources, facts, [], [], warnings)
        { StaticTrials = trials };
    }
}
