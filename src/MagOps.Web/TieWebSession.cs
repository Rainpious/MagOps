using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using MagOps.Application;
using MagOps.Core.Coordinates;
using MagOps.Core.Domain;
using MagOps.Core.Routes;
using MagOps.Core.SurveyPlanning;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record LayoutRequest(string Revision, int Groups, double IntervalM, SurveyBoundaryPoint? Point,
    bool ReplaceLegacy = false, bool ReviewEdits = false, string? Draft = null, TieGeometrySettings? Settings = null);
internal sealed record SaveRequest(string Draft);
internal sealed record OpenDesktopRequest(string Revision);
internal sealed record ExportRequest(string Revision, string[] Sorties, bool IncludeElevation = false, double? AglM = null);
internal sealed class TieWebConflictException(string message) : InvalidOperationException(message);

internal sealed partial class TieWebSession
{
    private readonly string _projectPath;
    private readonly string? _boundaryPath;
    private readonly string? _terrainPath;
    private readonly RouteProjectService _projects = new();
    private readonly RouteExportService _exporter = new();
    private readonly WorkspaceService _workspace;
    private readonly ArtifactService _artifacts;
    private readonly RoutePlanningWorkflow _workflow;
    private readonly object _gate = new();
    private readonly Dictionary<string, Draft> _drafts = [];
    private readonly Dictionary<string, Dictionary<string, string>> _exports = [];

    private sealed record State(
        RouteProjectSnapshot Snapshot, string Revision, TieLineWorkspace Context, List<RouteCheckLine> Lines,
        RoutePlanResult[] Plans,
        string? Root, WorkareaRecord? Area, string ProjectName, string OutputPath);
    private sealed record Draft(string Revision, List<RouteCheckLine> Lines);

    public TieWebSession(string project, string? boundary, string? terrain)
    {
        _projectPath = Path.GetFullPath(project);
        _boundaryPath = boundary is null ? null : Path.GetFullPath(boundary);
        _terrainPath = terrain is null ? null : Path.GetFullPath(terrain);
        if (!File.Exists(_projectPath)) throw new FileNotFoundException("请选择已保存的航线工程 JSON。", _projectPath);
        var store = new JsonStore();
        _workspace = new WorkspaceService(store);
        _artifacts = new ArtifactService(store, _workspace);
        _workflow = new(new(), new(), new(), _projects, _exporter, _artifacts, new(),
            new(store, _workspace, _artifacts), new(store, _workspace, _artifacts));
    }

    public object Read()
    {
        lock (_gate)
        {
            var state = Open();
            return Describe(state, state.Lines);
        }
    }

    public object Layout(LayoutRequest input)
    {
        lock (_gate)
        {
            var (state, lines) = EditSource(new(input.Revision, input.Draft));
            var context = state.Context;
            if (input.Point is { } point && !SurveyRegionGeometryMath.ContainsOrOnBoundary(context.Region, point))
                throw new InvalidDataException("请在工区内点选第一条切割线的位置。");
            var replacing = input.Point is null ? context.LastCenteredBatch(lines) : [];
            if (input.Point is null && replacing.Length == 0 && input.ReplaceLegacy)
            {
                var legacy = lines.LastOrDefault(line => line.Design?.Layout is { CenteredBatchId: null });
                if (legacy is not null) replacing = context.PairMembers(lines, legacy);
            }

            var retained = lines.Except(replacing).ToList();
            var prior = lines.LastOrDefault(line => line.Design?.Version == context.Version)?.Design;
            var parameters = input.Settings is null ? GeometryDefaults(context, prior, state.Snapshot.Project.DesignBasis?.SurveySpacingM) : ValidateSettings(input.Settings);
            var added = context.CreatePairs(input.Groups, input.IntervalM, parameters.Bearing, parameters.Spacing,
                parameters.Before, parameters.After, parameters.Standard, parameters.Note?.Trim() ?? "", prior?.FlightBudget ?? new(),
                retained, input.Point, replacing);
            var replacements = added.ToDictionary(line => line.Id);
            var affected = replacing.Where(line =>
                (line.Design!.CutFractions.Length > 0 || line.Design.Layout!.Edited) &&
                (!replacements.TryGetValue(line.Id, out var next) ||
                    next.Design!.Approach != line.Design.Approach || next.Design.Departure != line.Design.Departure))
                .Select(line => line.Name).ToArray();
            if (affected.Length > 0 && !input.ReviewEdits)
                return new { review = affected };

            int at = replacing.Length == 0 ? retained.Count : lines.IndexOf(replacing[0]);
            retained.InsertRange(at, added);
            return StoreDraft(state, retained, input.Draft, input.Groups, input.IntervalM);
        }
    }

    public object Save(SaveRequest input)
    {
        lock (_gate)
        {
            if (!_drafts.TryGetValue(input.Draft, out var draft))
                throw new TieWebConflictException("布设预览已失效，请重新读取工程并布设。");
            var state = Open(draft.Revision);
            using var rootGuard = state.Root is null ? null : WorkspaceFileLock.AcquireForRoot(state.Root);
            if (rootGuard is not null) state = Open(draft.Revision);
            RouteProjectSnapshot next;
            try { next = _projects.UpdateCheckLines(_projectPath, state.Snapshot.Revision, draft.Lines); }
            catch (InvalidOperationException ex) { throw new TieWebConflictException(ex.Message); }
            _drafts.Remove(input.Draft);
            if (state.Root is not null && RouteProjectLocation.ContainsFile(state.Root, _projectPath))
            {
                try { _artifacts.RegisterGeneratedFile(state.Root, _projectPath, "route_project"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                { throw new InvalidOperationException("切割线已保存，工程登记未完成：" + ex.Message, ex); }
            }
            var saved = Open();
            if (saved.Snapshot.Revision != next.Revision)
                throw new TieWebConflictException("工程已保存，随后有新修改，请重新读取。");
            return Describe(saved, saved.Lines);
        }
    }

    public object Export(ExportRequest input)
    {
        lock (_gate)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(input.Revision);
            var state = Open(input.Revision);
            using var guard = state.Root is not null ? WorkspaceFileLock.AcquireForRoot(state.Root) : null;
            state = Open(input.Revision);
            var all = BuildFlights(state, state.Lines);
            var requested = input.Sorties.ToHashSet(StringComparer.Ordinal);
            var flights = all.Where(flight => requested.Contains(flight.Name)).ToArray();
            if (flights.Length == 0 || flights.Length != requested.Count)
                throw new InvalidDataException("请选择当前工程中有效的架次。");
            string? terrain = input.IncludeElevation ? ResolveTerrain(state) : null;
            if (input.IncludeElevation && !File.Exists(terrain))
                throw new InvalidDataException("请先为工区绑定地形，或启动网页时指定 DEM GeoTIFF。");
            double height = input.IncludeElevation ? input.AglM ?? ReadKmlFlightSettings(state)?.AglM ?? state.Snapshot.Project.KmzAglM : 0;
            if (!double.IsFinite(height) || height < 0)
                throw new InvalidDataException("目标 AGL 须为非负数。");
            var plan = state.Context.CreateWorkPlan(flights);
            if (terrain is not null)
            {
                var context = state.Context;
                var projection = new ProjectionParameters(context.Datum, context.Meridian);
                var boundary = context.Region.Polygons.SelectMany(polygon => polygon.OuterRing)
                    .Select(point => CoordinateProjectionService.Inverse(point.X, point.Y, projection));
                if (!new RouteTerrainCoverage(boundary, [plan]).Covers(new TerrainSetSampler(terrain), out string reason))
                    throw new InvalidDataException(reason);
            }
            string id = Guid.NewGuid().ToString("N");
            string folder = Path.Combine(state.OutputPath, $"切割线作业航线_{DateTime.Now:yyyyMMdd_HHmmss}_{id}");
            bool managed = state.Root is not null && state.Area is not null;
            var bundle = managed
                ? _workflow.Export(plan, new(state.Root!, folder, state.Area!.DisplayName, true, false,
                    new(_workspace.GetWorkspaceReadOnly(state.Root!).ProjectId, state.Area.WorkareaId),
                    terrain, height, input.IncludeElevation)).Bundle
                : _exporter.ExportAllSeparated(plan, folder, "", exportKml: true, exportCsv: false, exportKmz: false,
                    kmlTerrainGeoTiffPath: terrain, kmlAglM: height, kmlIncludeElevation: input.IncludeElevation);
            return CompleteKmlExport(state, id, Path.GetDirectoryName(bundle.OutputPaths[0])!, bundle.OutputPaths, input.IncludeElevation, height, terrain);
        }
    }

    private object AddExport(string id, string directory, IEnumerable<string> paths, KmlExportProfile? profile = null)
    {
        var files = paths.ToDictionary(path => Path.GetFileName(path)!, StringComparer.OrdinalIgnoreCase);
        const string details = "KML导出说明.json";
        var names = files.Keys.ToArray();
        if (profile is not null) files.Add(details, Path.Combine(directory, details));
        if (_exports.Count >= 24) _exports.Remove(_exports.Keys.First());
        _exports.Add(id, files);
        return new { batch = id, directory, files = names, profile, details = profile is null ? null : details };
    }

    public object OpenDesktop(OpenDesktopRequest input)
    {
        lock (_gate)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(input.Revision);
            var state = Open(input.Revision);
            if (state.Area is null)
                throw new InvalidOperationException("请先在 WPF 为该工程选择项目和工区。");
            string desktop = TieLineFrontend.FindDesktop()
                ?? throw new FileNotFoundException("请从双端试用目录打开同版本 WPF。");
            var info = new ProcessStartInfo(desktop)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(desktop)!
            };
            info.ArgumentList.Add(TieLineFrontend.DesktopRouteOption);
            info.ArgumentList.Add(_projectPath);
            info.ArgumentList.Add("--tie-boundary");
            info.ArgumentList.Add(state.Context.BoundaryPath);
            using var child = Process.Start(info)
                ?? throw new InvalidOperationException("未能启动 WPF。");
            return new { message = "已启动 WPF 并传入当前航线工程。" };
        }
    }

    public string? FindExport(string batch, string file)
    {
        lock (_gate)
            return _exports.TryGetValue(batch, out var exports) && exports.TryGetValue(file, out var path) && File.Exists(path)
                ? path : null;
    }

    private State Open(string? expected = null)
    {
        var snapshot = _projects.ReadSnapshot(_projectPath);
        var project = snapshot.Project;
        var (root, area) = RouteProjectLocation.Resolve(_workspace, _projectPath, project);
        double? confirmedMeridian = area is null ? null : _workspace.ReadWorkareaSpatialContext(root!, area.Path).CentralMeridian;
        if (confirmedMeridian.HasValue && Math.Abs(confirmedMeridian.Value - project.CentralMeridian) > 1e-8)
            throw new InvalidDataException("航线工程中央经线与当前工区设置不同，请先在 WPF 核对。");

        var subdivision = project.SubdivisionWorkspace;
        var plans = subdivision?.Partitions.Select(part => part.Plan).OfType<RoutePlanResult>().ToArray() ?? [RestoreSingle(project)];
        if (plans.Length == 0) throw new InvalidDataException("请先生成并保存正式测线架次。");
        if (subdivision is not null)
        {
            foreach (var part in subdivision.Partitions.Where(item => item.Plan is not null))
                if (!File.Exists(part.RouteSourcePath) || (!string.IsNullOrWhiteSpace(part.SourceSha256) &&
                    !HashFile(part.RouteSourcePath).Equals(part.SourceSha256, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"子区 {part.PartitionCode} 的端点来源已变化，请先在 WPF 核对。");
        }

        var lines = plans.SelectMany(plan => plan.CheckLines).Concat(project.CheckLines).DistinctBy(line => line.Id).ToList();
        var prior = lines.Select(line => line.Design).OfType<TieLineDesign>().FirstOrDefault();
        string? preferred = subdivision?.MotherKmlPath ?? prior?.BoundaryPath;
        string boundary = ResolveBoundary(root, area, preferred);
        string datum = subdivision?.Partitions.FirstOrDefault()?.Datum ?? prior?.Datum ?? area?.Boundary?.Projection?.Datum ?? "WGS84";
        var context = new TieLineWorkspace(boundary, plans, datum, subdivision?.Partitions.Count - plans.Length ?? 0);
        if (context.Mains.Length == 0) throw new InvalidDataException("航线工程没有可交会的正式测线。");
        string revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{snapshot.Revision}|{context.Version}|{HashFile(boundary)}|{root}|{area?.WorkareaId}|{boundary}")));
        if (expected is not null && !expected.Equals(revision, StringComparison.Ordinal))
            throw new TieWebConflictException("工程或工区边界已更新，请重新读取后再操作。");

        string output = area is not null
            ? new FolderLayoutService().ResolveOperationDirectory(root!, "route_export", area.Path)
            : Directory.Exists(project.OutputDirectory) ? Path.GetFullPath(project.OutputDirectory) : Path.GetDirectoryName(_projectPath)!;
        if (subdivision is { ActivePartitionCode.Length: > 0 })
            output = Path.Combine(output, subdivision.ActivePartitionCode);
        string name = root is null ? Path.GetFileNameWithoutExtension(_projectPath) : _workspace.GetWorkspaceReadOnly(root).DisplayName;
        return new(snapshot, revision, context, lines, plans, root, area, name, output);
    }

    private string ResolveBoundary(string? root, WorkareaRecord? area, string? preferred)
    {
        if (area?.Boundary is not null) return WorkspaceService.ResolveBoundBoundary(root!, area);
        if (_boundaryPath is not null) return RequireBoundary(_boundaryPath);
        if (area is not null)
        {
            var layout = new FolderLayoutService();
            var formats = new[] { (Ext: ".kml", Key: "coordinate_kml_range"), (Ext: ".ply", Key: "coordinate_oasis_ply") };
            foreach (var format in formats.OrderByDescending(item => item.Ext.Equals(Path.GetExtension(preferred), StringComparison.OrdinalIgnoreCase)))
            {
                string directory = layout.ResolveOperationDirectory(root!, format.Key, area.Path);
                if (!Directory.Exists(directory)) continue;
                foreach (string candidate in Directory.EnumerateFiles(directory, "*" + format.Ext, SearchOption.AllDirectories)
                    .OrderByDescending(path => SamePath(path, preferred))
                    .ThenByDescending(path => Path.GetFileName(path).Equals(Path.GetFileName(preferred), StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(File.GetLastWriteTimeUtc).ThenBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    try { return RequireBoundary(candidate); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException or System.Xml.XmlException or InvalidOperationException) { }
                }
            }
            if (File.Exists(preferred) && RouteProjectLocation.ContainsFile(Path.Combine(root!, area.Path), preferred!)) return RequireBoundary(preferred!);
        }
        else if (File.Exists(preferred)) return RequireBoundary(preferred!);
        throw new InvalidDataException("找不到本工程的工区边界。请在 WPF 登记工区边界，或启动网页时指定 PLY/KML。");
    }

    private static string RequireBoundary(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("找不到工区边界。", path);
        if (Path.GetExtension(path).Equals(".ply", StringComparison.OrdinalIgnoreCase))
            new PlySurveyLineService().ReadBoundary(path);
        else if (Path.GetExtension(path).Equals(".kml", StringComparison.OrdinalIgnoreCase))
        {
            var kml = new KmlSurveySubdivisionService();
            if (kml.TryResolveGeneratedChild(path, out _)) throw new InvalidDataException("请选择整个工区的边界。");
            kml.ReadRegionPolygons(path);
        }
        else throw new InvalidDataException("工区边界须为 PLY 或 KML。");
        return Path.GetFullPath(path);
    }

    private static RoutePlanResult RestoreSingle(RouteProjectFile project)
    {
        if (!File.Exists(project.CsvPath)) throw new FileNotFoundException("工程引用的端点 CSV 已不存在。", project.CsvPath);
        if (!string.IsNullOrEmpty(project.CsvLastWriteUtc) &&
            project.CsvLastWriteUtc != File.GetLastWriteTimeUtc(project.CsvPath).ToString("O"))
            throw new InvalidDataException("工程端点 CSV 已变化，请先在 WPF 重新生成并保存。");
        bool geographic = project.CoordMode switch
        {
            "经纬度（WGS84）" => true,
            "平面坐标（高斯-克吕格）" => false,
            _ => RouteCoordinateMath.IsGeographic(DelimitedTextReader.ReadRawRouteCsv(project.CsvPath, project.HeaderlessOrder))
        };
        var endpoints = project.Sorties.SelectMany(sortie => sortie.Points).Where(point => !string.IsNullOrEmpty(point.Line)).ToList();
        var order = endpoints.Select(point => point.Line).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var grouped = endpoints.GroupBy(point => point.Line, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.GroupBy(point => point.Endpoint).Select(item => item.First())
                .OrderBy(point => point.Endpoint).ToArray(), StringComparer.OrdinalIgnoreCase);
        return new()
        {
            Mode = geographic ? "geographic" : "projected", SourcePath = project.CsvPath,
            CentralMeridian = project.CentralMeridian, Sorties = project.Sorties,
            CheckLines = project.CheckLines, ActiveStartEndpoint = project.ActiveStartEndpoint, OrderedLines = order,
            Inference = new() { Grouped = grouped, OrderedLines = order, Endpoints = endpoints },
            StartPoint = project.Sorties.SelectMany(sortie => sortie.Points).FirstOrDefault(point => point.Pid == project.SelectedStartPid) ?? new(),
            Options = new()
            {
                MaxSortieKm = project.MaxSortieKm, KmzAglM = project.KmzAglM, KmzSpeedMps = project.KmzSpeedMps,
                TakeoffAnchorRef = project.TakeoffAnchorRef, CustomTakeoffX = project.CustomTakeoffX, CustomTakeoffY = project.CustomTakeoffY,
                TakeoffX = project.TakeoffX, TakeoffY = project.TakeoffY,
                TakeoffAnchorMode = Enum.TryParse<RouteTakeoffAnchorMode>(project.TakeoffAnchorMode, out var anchor) ? anchor : RouteTakeoffAnchorMode.Automatic,
                FlightDirection = Enum.TryParse<RouteFlightDirection>(project.FlightDirection, out var direction) ? direction : RouteFlightDirection.Automatic
            },
            PartitionCode = project.PartitionCode, PartitionManifestPath = project.PartitionManifestPath,
            DesignBasis = project.DesignBasis, AccessPlanning = project.AccessPlanning, ExecutionSegments = project.ExecutionSegments
        };
    }

    private object Describe(State state, List<RouteCheckLine> lines, string? draft = null, int? groups = null, double? interval = null)
    {
        var context = state.Context;
        var current = lines.Where(line => line.Design?.Version == context.Version).ToArray();
        var prior = current.LastOrDefault()?.Design;
        var pair = current.LastOrDefault(line => line.Design?.Layout is not null)?.Design;
        var centered = context.LastCenteredBatch(current);
        var coverage = TieLineDesign.Coverage(context.Mains, lines, context.Version);
        double? formalSpacing = state.Snapshot.Project.DesignBasis?.SurveySpacingM;
        return new
        {
            state.Revision, draft, project = state.ProjectName,
            formal = DescribeFormal(state),
            area = state.Area?.DisplayName ?? Path.GetFileNameWithoutExtension(context.BoundaryPath),
            projectFile = Path.GetFileName(_projectPath),
            canOpenDesktop = state.Area is not null && TieLineFrontend.FindDesktop() is not null, boundary = Path.GetFileName(context.BoundaryPath),
            polygons = context.Region.Polygons, mains = context.Mains.Select(line => new
            {
                line.LineId, line.Label, line.Geometry.Start, line.Geometry.End
            }),
            lines = current.Select(line => new
            {
                line.Id, line.Name, line.Design!.Approach, line.Design.Departure, line.Design.Inside,
                line.Design.InsideM, line.Design.ExtensionM, line.Design.TotalM,
                line.Design.ExtensionsRecommended, line.Design.Spacing, line.Design.Standard, line.Design.DesignNote,
                line.Design.Crossings, line.Design.CutFractions, line.Design.ExistingControlLineId, line.Design.Layout,
                bearing = (Math.Atan2(line.Design.Departure.Start.X - line.Design.Approach.End.X,
                    line.Design.Departure.Start.Y - line.Design.Approach.End.Y) * 180 / Math.PI + 360) % 360,
                pairIds = context.PairMembers(lines, line).Select(member => member.Id)
            }),
            sorties = BuildFlights(state, lines).Select(flight =>
            {
                var distance = context.MeasureWorkFlight(flight);
                return new
                {
                    id = flight.Name, flight.Legs, distance.WorkM, distance.FlightM,
                    steps = TieLineWorkspace.DescribeFlightSteps(flight).ToArray(), flight.ConnectionM, flight.LimitM, flight.TotalM, flight.Pairing, flight.LaunchRecovery, flight.Minutes, flight.LaunchBasis
                };
            }).ToArray(),
            bearing = context.Bearing, limit = context.MaxSortieM,
            groups = groups ?? Math.Max(1, centered.Select(line => line.Design!.Layout!.BatchId).Distinct().Count()),
            interval = interval ?? pair?.Layout?.IntervalM ?? (prior?.Spacing ?? formalSpacing ?? 100) * (prior?.Standard == TieLineDesign.RegionalStandard ? 20 : 10),
            standard = prior?.Standard ?? TieLineDesign.IndustryStandard,
            standards = new[] { TieLineDesign.IndustryStandard, TieLineDesign.RegionalStandard },
            geometry = GeometryDefaults(context, prior, formalSpacing),
            budget = prior?.FlightBudget ?? new TieFlightBudget(),
            canReplaceLegacy = centered.Length == 0 && current.Any(line => line.Design?.Layout is { CenteredBatchId: null }),
            covered = coverage.Count(kv => kv.Value >= 2), coverageTotal = coverage.Count, coverage,
            stale = lines.Count(line => line.Design is not null) - current.Length,
            pending = context.PendingPartitions,
            hasTerrain = HasTerrain(state), agl = state.Snapshot.Project.KmzAglM, kmlProfile = DescribeKmlProfile(state)
        };
    }

    private static TieGeometrySettings GeometryDefaults(TieLineWorkspace context, TieLineDesign? prior, double? plannedSpacing = null)
    {
        double spacing = prior?.Spacing ?? plannedSpacing ?? 100;
        return new(context.Bearing, spacing, prior?.Approach.Length ?? 4 * spacing,
            prior?.Departure.Length ?? 4 * spacing, prior?.Standard ?? TieLineDesign.IndustryStandard, prior?.DesignNote ?? "");
    }

    private string? ResolveTerrain(State state)
    {
        if (_terrainPath is not null) return _terrainPath;
        return state.Root is not null && state.Area is not null
            ? new WorkareaTerrainService().Resolve(state.Root, state.Area.Path, out _) : null;
    }

    private bool HasTerrain(State state)
    {
        try { return File.Exists(ResolveTerrain(state)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException) { return false; }
    }

    private static List<TieSortie> BuildFlights(State state, IReadOnlyList<RouteCheckLine> lines) =>
        TieFlightPlanner.Build(lines, state.Context.Version, state.Context.MaxSortieM, state.Context.Bearing);

    private static bool SamePath(string path, string? other) => !string.IsNullOrWhiteSpace(other) &&
        Path.GetFullPath(path).Equals(Path.GetFullPath(other), StringComparison.OrdinalIgnoreCase);
    private static string HashFile(string path) => GeneratedArtifactIdentity.Hash(path);
}
