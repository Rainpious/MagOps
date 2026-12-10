using System.Globalization;
using MagOps.Application;
using MagOps.Core.Analysis;
using MagOps.Core.Coordinates;
using MagOps.Core.Domain;
using MagOps.Core.Routes;
using MagOps.Core.SurveyPlanning;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record OpenWorkspaceRequest(string Path, string Context);
internal sealed record SelectWorkareaRequest(string Id, string Context);
internal sealed record OpenRouteRequest(string Id, string Context);
internal sealed record GenerateRouteRequest(string Context, double Azimuth, double SpacingM, double MaxSortieKm,
    RouteStartDirection StartDirection, int InitialLine = 1, int LineStep = 1, bool SplitGaps = false, bool CheckTerrain = false,
    string? EndpointCsv = null, bool ConnectGaps = false, int Partitions = 1,
    bool ReviewGaps = false, WebGapChoice[]? GapRules = null,
    SurveySubdivisionAxis PartitionAxis = SurveySubdivisionAxis.AlongSurveyLine,
    SurveySubdivisionCutLine[]? PartitionCuts = null);
internal sealed record WebGapChoice(string Line, string Fingerprint, string Action);

internal sealed partial class WebWorkspaceSession
{
    private readonly object _gate = new();
    private readonly WorkspaceService _workspaces;
    private readonly ArtifactService _artifacts;
    private readonly RouteProjectService _projects = new();
    private readonly FolderLayoutService _layout = new();
    private readonly KmlSurveySubdivisionService _kml = new();
    private readonly RoutePlanningWorkflow _workflow;
    private readonly List<string> _recent = [];
    private string _context = Guid.NewGuid().ToString("N");
    private string? _root;
    private string? _areaId;
    private string? _activeFile;
    private TieWebSession? _route;
    private bool _legacyFixedRoute;

    public WebWorkspaceSession(string? initialRoute, string? boundary, string? terrain, string? projectHint)
    {
        var store = new JsonStore();
        _workspaces = new(store);
        _artifacts = new(store, _workspaces);
        _workflow = new(new(), new(), new(), _projects, new(), _artifacts, new(),
            new(store, _workspaces, _artifacts), new(store, _workspaces, _artifacts));
        if (projectHint is not null) _recent.Add(Path.GetFullPath(projectHint));
        if (initialRoute is null) return;
        _activeFile = Path.GetFullPath(initialRoute);
        _route = new(_activeFile, boundary, terrain);
        _legacyFixedRoute = true;
        var location = RouteProjectLocation.Resolve(_workspaces, _activeFile, _projects.Load(_activeFile));
        _root = location.Root;
        _areaId = location.Workarea?.WorkareaId;
        if (_root is not null && !_recent.Contains(_root, StringComparer.OrdinalIgnoreCase)) _recent.Insert(0, _root);
    }

    public T WithRoute<T>(string context, Func<TieWebSession, T> operation)
    {
        lock (_gate)
        {
            // Older launchers and direct API consumers start from a fixed route.
            if (context.Length > 0 || !_legacyFixedRoute) CheckContext(context);
            return operation(_route ?? throw new InvalidOperationException("请先从航线设计页生成或打开正式航线。"));
        }
    }

    public string? FindExport(string batch, string file)
    {
        lock (_gate) return _route?.FindExport(batch, file);
    }

    public object Read()
    {
        lock (_gate) return Describe();
    }

    public object OpenProject(OpenWorkspaceRequest request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            ArgumentException.ThrowIfNullOrWhiteSpace(request.Path);
            string root = ResolveProjectRoot(request.Path);
            if (!ProjectPaths.HasProject(root)) throw new InvalidDataException("请选择已初始化的 MagOps 项目根目录或项目文件。");
            _workspaces.GetWorkspaceReadOnly(root);
            _workspaces.GetWorkareas(root);
            _recent.RemoveAll(path => path.Equals(root, StringComparison.OrdinalIgnoreCase));
            _recent.Insert(0, root);
            _root = root;
            _areaId = null;
            return ChangeRoute(null, null);
        }
    }

    public object SelectWorkarea(SelectWorkareaRequest request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            _areaId = _workspaces.GetWorkareas(root).SingleOrDefault(area => area.WorkareaId == request.Id)?.WorkareaId
                ?? throw new InvalidDataException("请选择当前项目内已登记的工区。");
            return ChangeRoute(null, null);
        }
    }

    public object ImportBoundary(string context, string sourceName, Stream content, double? meridian)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var area = RequireArea(root);
            string ext = Path.GetExtension(sourceName).ToLowerInvariant();
            if (ext is not (".ply" or ".kml")) throw new InvalidDataException("请选择 PLY 或 KML 工区边界。");
            string scratch = Directory.CreateTempSubdirectory("MagOps-boundary-").FullName;
            try
            {
                string source = Path.Combine(scratch, "upload" + ext);
                using (var output = File.Create(source)) content.CopyTo(output);
                var spatial = _workspaces.ReadWorkareaSpatialContext(root, area.Path);
                double? cm = meridian ?? spatial.CentralMeridian;
                if (meridian.HasValue && spatial.CentralMeridian is double prior && Math.Abs(prior - meridian.Value) > 1e-9)
                    throw new InvalidDataException("指定的中央子午线与本工区已确认的值不同，请核对坐标文件。");
                string datum = area.Boundary?.Projection?.Datum ?? "WGS84";
                if (ext == ".ply")
                {
                    if (cm is null) throw new InvalidDataException("PLY 使用投影坐标，请确认中央子午线。");
                    var projection = Projection(cm.Value, datum);
                    var points = new PlySurveyLineService().ReadBoundary(source).Select(point =>
                    {
                        var (e, n, _) = RouteCoordinateMath.ResolveProjectedEN(point.X, point.Y);
                        var (lon, lat) = CoordinateProjectionService.Inverse(e, n, projection);
                        return new GeoCoordinate(lon, lat);
                    }).ToArray();
                    source = Path.Combine(scratch, "boundary.kml");
                    new KmlRangeExportService().WriteRange(source, points, new(),
                        new(spatial.DisplayName, area.DisplayName, "投影边界", "工区边界", cm));
                }
                var polygons = _kml.ReadRegionPolygons(source);
                if (cm is null)
                {
                    var suggestions = polygons.SelectMany(polygon => polygon.OuterRing)
                        .Select(point => CoordinateService.SuggestGk3CentralMeridian(point.Longitude)).Distinct().ToArray();
                    if (suggestions.Length != 1) throw new InvalidDataException("边界跨越多个高斯三度带，请确认本工区中央子午线。");
                    cm = suggestions[0];
                }
                var parameters = Projection(cm.Value, datum);
                _kml.ReadProjectedRegion(source, cm, parameters.Datum);
                _workspaces.BindWorkareaBoundary(root, area.Path, source, parameters, sourceName);
                return ChangeRoute(null, null);
            }
            finally { Directory.Delete(scratch, recursive: true); }
        }
    }

    public object Generate(GenerateRouteRequest request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            if (!double.IsFinite(request.Azimuth) || request.Azimuth is < 0 or >= 360 ||
                !double.IsFinite(request.SpacingM) || request.SpacingM <= 0 ||
                !double.IsFinite(request.MaxSortieKm) || request.MaxSortieKm <= 0 ||
                request.InitialLine <= 0 || request.LineStep <= 0 || !Enum.IsDefined(request.StartDirection))
                throw new InvalidDataException("测线方向须为 0–359.999…°，线距、架次上限、起始线号和线号增量须为正数。");

            string root = RequireRoot();
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var area = RequireArea(root);
            string boundary = WorkspaceService.ResolveBoundBoundary(root, area);
            double cm = _workspaces.ReadWorkareaSpatialContext(root, area.Path).CentralMeridian
                ?? throw new InvalidDataException("请先确认当前工区的中央子午线。");
            string datum = area.Boundary?.Projection?.Datum ?? "WGS84";
            var region = _kml.ReadProjectedRegion(boundary, cm, datum);
            var lineOptions = new SurveyLinePlanOptions
            {
                AzimuthDegrees = request.Azimuth, SpacingM = request.SpacingM,
                InitialLineNumber = request.InitialLine, LineNumberIncrement = request.LineStep
            };
            bool subdividing = request.Partitions > 1 || request.PartitionCuts is { Length: > 0 };
            if (request.Partitions is < 1 or > 20 || request.PartitionCuts is { Length: > 19 } ||
                !Enum.IsDefined(request.PartitionAxis))
                throw new InvalidDataException("请填写有效分区轴，子区数须在 1 到 20 之间。");
            if (subdividing && request.EndpointCsv is not null)
                throw new InvalidDataException("分区生成使用工区边界和正式测线参数。");
            DiscardPendingTerrain();
            var lines = request.EndpointCsv is null ? new SurveyLinePlanner().Plan(region, lineOptions) : null;

            string version = DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)
                + "_" + Guid.NewGuid().ToString("N")[..8];
            string data = Path.Combine(_layout.ResolveOperationDirectory(root, "route_endpoint_design", area.Path), "Web_" + version);
            string projectFile = Path.Combine(_layout.ResolveOperationDirectory(root, "route_project", area.Path), $"航线工程_{version}.json");
            string original = Path.Combine(data, "正式测线端点.csv");
            string source = original;
            ConcaveSplitRouteContext? split = null;
            try
            {
                if (subdividing)
                    return PrepareSubdivision(request, root, area, boundary, cm, datum, region, lineOptions, data, projectFile);
                if (lines is not null) new PlySurveyLineService().WriteEndpointCsv(source, lines);
                else
                {
                    string input = ResolveEndpointCsv(root, area, request.EndpointCsv!);
                    Directory.CreateDirectory(data);
                    File.Copy(input, source);
                }
                var disconnected = new ConcaveBoundaryLineService().Inspect(source).DisconnectedLines;
                int gaps = disconnected.Count;
                if (gaps > 0 && request.ReviewGaps && request.GapRules is null)
                {
                    DeleteDesignStage(root, data);
                    return new { pendingGaps = disconnected.Select(line => new
                    {
                        line = line.SourceLine, fingerprint = line.GeometryFingerprint, line.SegmentCount, line.GapDistance, line.GapUnit
                    }).ToArray() };
                }
                if (gaps > 0 && !request.SplitGaps && !request.ConnectGaps && request.GapRules is null)
                    throw new InvalidDataException($"{gaps} 条测线包含分离线段，请选择断段处理方式。");
                if (gaps > 0) (source, split) = ResolveDisconnectedLines(source, data, request.ConnectGaps, request.GapRules);
                var plan = _workflow.Generate(new(source, CreateRouteOptions(request, cm), split));
                RouteBoundarySafetyService.EnsurePlanInsideBoundary(plan, region, "当前工区边界");
                SetDesignBasis(plan, request, lines is not null);
                return StageRoute(request, root, area, region, datum, data, projectFile, plan, [original, source], gaps);
            }
            catch
            {
                if (!File.Exists(projectFile)) DeleteDesignStage(root, data);
                throw;
            }
        }
    }

    public object OpenRoute(OpenRouteRequest request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            string root = RequireRoot();
            var area = RequireArea(root);
            string path = Routes(root, area).SingleOrDefault(file => file.Id == request.Id)?.Path
                ?? throw new InvalidDataException("请选择当前工区正式航线工程。");
            var route = new TieWebSession(path, null, null);
            var preview = route.ReadBoundDesign();
            return new { workspace = ChangeRoute(path, route), route = preview };
        }
    }

    private object ChangeRoute(string? path, TieWebSession? route)
    {
        DiscardPendingTerrain();
        _legacyFixedRoute = false;
        _activeFile = path;
        _route = route;
        _context = Guid.NewGuid().ToString("N");
        return Describe();
    }

    private object Describe()
    {
        var project = _root is null ? null : _workspaces.GetWorkspaceReadOnly(_root);
        List<WorkareaRecord> areas = _root is null ? [] : _workspaces.GetWorkareas(_root);
        var area = areas.SingleOrDefault(item => item.WorkareaId == _areaId);
        double? meridian = area is null ? null : _workspaces.ReadWorkareaSpatialContext(_root!, area.Path).CentralMeridian;
        return new
        {
            context = _context, legacyStart = _legacyFixedRoute, hasRoute = _route is not null, recent = _recent.ToArray(),
            project = project is null ? null : new { project.DisplayName, project.ProjectId, root = _root },
            areas = areas.Select(item => new { id = item.WorkareaId, name = item.DisplayName }).ToArray(),
            area = area is null ? null : new
            {
                id = area.WorkareaId, name = area.DisplayName, meridian,
                boundary = area.Boundary?.SourceName, boundarySha256 = area.Boundary?.Sha256
            },
            routes = area is null ? [] : Routes(_root!, area).Select(file => new { file.Id, file.Name }).ToArray(),
            activeRoute = _activeFile
        };
    }

    private sealed record RouteEntry(string Id, string Name, string Path);

    private RouteEntry[] Routes(string root, WorkareaRecord area)
    {
        string directory = _layout.ResolveOperationDirectory(root, "route_project", area.Path);
        if (!Directory.Exists(directory)) return [];
        var files = Directory.EnumerateFiles(directory, "*.json", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        });
        return files.Where(path =>
        {
            try
            {
                var project = _projects.Load(path);
                return project.Sorties.Count > 0 || project.SubdivisionWorkspace is not null;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or System.Text.Json.JsonException)
            { return false; }
        }).OrderByDescending(File.GetLastWriteTimeUtc).Select(path =>
        {
            string relative = Path.GetRelativePath(directory, path);
            return new RouteEntry(relative, relative, path);
        }).ToArray();
    }

    private static string ResolveProjectRoot(string selected)
    {
        string path = Path.GetFullPath(selected.Trim());
        if (!File.Exists(path)) return path;
        string name = Path.GetFileName(path);
        if (!name.Equals(ProjectPaths.ProjectFileName, StringComparison.OrdinalIgnoreCase) &&
            !name.Equals(ProjectPaths.LegacyProjectFileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择项目根目录或 MagOps 项目文件。");
        var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        if (directory.Name.Equals("magops", StringComparison.OrdinalIgnoreCase) &&
            directory.Parent is { Name: "00_项目管理", Parent: { } legacyRoot })
            return legacyRoot.FullName;
        if (directory.Name.Equals(".magops", StringComparison.OrdinalIgnoreCase) &&
            directory.Parent is { } compactRoot && ProjectPaths.HasProject(compactRoot.FullName))
            return compactRoot.FullName;
        return directory.FullName;
    }

    private string RequireRoot() => _root ?? throw new InvalidOperationException("请先打开项目。");

    private WorkareaRecord RequireArea(string root) =>
        _workspaces.GetWorkareas(root).SingleOrDefault(area => area.WorkareaId == _areaId)
        ?? throw new InvalidOperationException("请先选择工区。");

    private void CheckContext(string context)
    {
        if (!string.Equals(context, _context, StringComparison.Ordinal))
            throw new TieWebConflictException("网页的项目或工区已在其他标签页切换，请重新读取当前工作区。");
    }

    private static ProjectionParameters Projection(double meridian, string datum)
    {
        if (!double.IsFinite(meridian) || meridian is < -180 or > 180)
            throw new InvalidDataException("中央子午线须在 -180 至 180° 之间。");
        return new(datum, meridian);
    }

    private static (string Source, ConcaveSplitRouteContext? Context) ResolveDisconnectedLines(string source, string directory, bool connect, WebGapChoice[]? choices = null)
    {
        var service = new ConcaveBoundaryLineService();
        var inspection = service.Inspect(source);
        int next = inspection.MaxPositiveLineNumber;
        var rules = new List<ConcaveLineRule>();
        if (choices is not null && (choices.Length != inspection.DisconnectedLines.Count ||
            choices.Select(choice => choice.Line).Distinct(StringComparer.OrdinalIgnoreCase).Count() != choices.Length))
            throw new TieWebConflictException("断段清单已更新，请重新检查逐线规则。");
        foreach (var line in inspection.DisconnectedLines)
        {
            var choice = choices?.SingleOrDefault(item => item.Line.Equals(line.SourceLine, StringComparison.OrdinalIgnoreCase));
            if (choices is not null && (choice?.Fingerprint != line.GeometryFingerprint ||
                choice.Action is not (ConcaveLineActions.Connect or ConcaveLineActions.Split)))
                throw new TieWebConflictException("断段几何或规则不一致，请重新检查逐线规则。");
            if (choice?.Action == ConcaveLineActions.Connect || (choice is null && connect))
            {
                rules.Add(new() { SourceLine = line.SourceLine, Action = ConcaveLineActions.Connect, GeometryFingerprint = line.GeometryFingerprint });
                continue;
            }
            rules.Add(new()
            {
                SourceLine = line.SourceLine, Action = ConcaveLineActions.Split,
                SecondOutputLine = "L" + checked(next + 1).ToString(CultureInfo.InvariantCulture),
                GeometryFingerprint = line.GeometryFingerprint
            });
            next = checked(next + line.SegmentCount - 1);
        }
        string output = Path.Combine(directory, "正式测线端点_断段处理.csv");
        var result = service.Process(source, output, rules);
        if (rules.All(rule => rule.Action == ConcaveLineActions.Connect)) return (output, null);
        var contexts = new ConcaveSplitRoutePlanService();
        contexts.WriteContext(output, result);
        if (!contexts.TryLoadContext(output, out var context) || context is null)
            throw new InvalidDataException("正式测线断段处理结果未生成。");
        return (output, context);
    }
}
