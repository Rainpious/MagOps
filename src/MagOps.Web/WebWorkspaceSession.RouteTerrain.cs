using System.Globalization;
using MagOps.Core.Analysis;
using MagOps.Core.Coordinates;
using MagOps.Core.Domain;
using MagOps.Core.Routes;
using MagOps.Core.SurveyPlanning;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record TerrainContinueRequest(string Context, string Id, int Resolution = 30);

internal sealed partial class WebWorkspaceSession
{
    private sealed record PendingRoute(string Id, string Context, string Root, string AreaId, string BoundaryHash,
        GenerateRouteRequest Request, string Data, string ProjectFile, RoutePlanResult Plan, string[] Contents, int Gaps,
        RouteTerrainCoverage Coverage, RouteSubdivisionWorkspace? Subdivision);
    private PendingRoute? _pendingTerrain;
    private string? _terrainInProgress;
    private string? _terrainProgress;
    private readonly WorkareaTerrainService _workareaTerrain = new();

    private static RoutePlanOptions CreateRouteOptions(GenerateRouteRequest request, double meridian) => new()
    {
        CoordinateMode = RouteCoordinateMode.Projected, CentralMeridian = meridian, MaxSortieKm = request.MaxSortieKm,
        StartDirection = request.StartDirection, KmzAglM = 100
    };

    private static void SetDesignBasis(RoutePlanResult plan, GenerateRouteRequest request, bool fromBoundary)
    {
        if (!fromBoundary && !double.IsFinite(plan.GeometryDiagnostic.AzimuthDegrees)) return;
        plan.DesignBasis = new(fromBoundary ? request.Azimuth : plan.GeometryDiagnostic.AzimuthDegrees,
            fromBoundary ? "网页设计；投影坐标北顺时针" : "正式测线端点 CSV")
        {
            SurveySpacingM = fromBoundary ? request.SpacingM : null,
            InitialLineNumber = fromBoundary ? request.InitialLine : null,
            LineNumberIncrement = fromBoundary ? request.LineStep : null
        };
    }

    private object StageRoute(GenerateRouteRequest request, string root, WorkareaRecord area,
        SurveyRegionGeometry region, string datum, string data, string projectFile, RoutePlanResult plan,
        string[] contents, int gaps, RouteSubdivisionWorkspace? subdivision = null)
    {
        var projection = new ProjectionParameters(datum, plan.CentralMeridian);
        var boundary = region.Polygons.SelectMany(polygon => polygon.OuterRing)
            .Select(point => CoordinateProjectionService.Inverse(point.X, point.Y, projection));
        var coverage = new RouteTerrainCoverage(boundary, [plan]);
        var pending = new PendingRoute(Guid.NewGuid().ToString("N"), _context, root, area.WorkareaId,
            area.Boundary!.Sha256, request, data, projectFile, plan, contents, gaps, coverage, subdivision);
        if (request.CheckTerrain && !TryTerrainCoverage(root, area, coverage, out _))
        {
            int missing30 = CopernicusDem.MissingCount(coverage.DownloadExtent(30), 30);
            int missing90 = CopernicusDem.MissingCount(coverage.DownloadExtent(90), 90);
            _pendingTerrain = pending;
            return new
            {
                pendingTerrain = new
                {
                    pending.Id, area = area.DisplayName, coverage.Extent, coverage.SampleCount,
                    missing30, missing90
                }
            };
        }
        return PublishDesign(pending, area);
    }

    private bool TryTerrainCoverage(string root, WorkareaRecord area, RouteTerrainCoverage coverage, out string? path)
    {
        try
        {
            path = _workareaTerrain.Resolve(root, area.Path, out _);
            if (File.Exists(path) && coverage.CoversFile(path)) return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        var selected = coverage.FindLocal(new TerrainLibraryService());
        path = selected is null ? null : _workareaTerrain.Bind(root, area.Path, selected);
        return path is not null;
    }

    public async Task<object> CompletePendingRouteAsync(TerrainContinueRequest request, CancellationToken token)
    {
        PendingRoute pending;
        lock (_gate)
        {
            CheckContext(request.Context);
            pending = RequirePending(request.Id);
            if (request.Resolution is not (30 or 90)) throw new InvalidDataException("请选择 GLO-30 或 GLO-90。");
            if (_terrainInProgress is not null) throw new InvalidOperationException("地形补齐正在进行。");
            _terrainInProgress = pending.Id;
            Volatile.Write(ref _terrainProgress, "正在检查本机瓦片…");
        }
        try
        {
            EnsureTerrainLibrary();
            var progress = new Progress<string>(message => Volatile.Write(ref _terrainProgress, message));
            var selection = await pending.Coverage.CompleteAsync(request.Resolution, progress, token).ConfigureAwait(false);
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                CheckContext(pending.Context);
                _ = RequirePending(pending.Id);
                using var guard = WorkspaceFileLock.AcquireForRoot(pending.Root);
                var area = RequireArea(pending.Root);
                var spatial = _workspaces.ReadWorkareaSpatialContext(pending.Root, area.Path);
                if (area.WorkareaId != pending.AreaId || area.Boundary?.Sha256 != pending.BoundaryHash ||
                    spatial.CentralMeridian != pending.Plan.CentralMeridian)
                    throw new TieWebConflictException("补齐期间工区边界或投影已更新，请重新生成。");
                WorkspaceService.ResolveBoundBoundary(pending.Root, area);
                _workareaTerrain.Bind(pending.Root, area.Path, selection);
                return PublishDesign(pending, area);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("瓦片下载超时，请重试；已经校验的本地瓦片将继续复用。");
        }
        finally
        {
            lock (_gate) if (_terrainInProgress == pending.Id) _terrainInProgress = null;
        }
    }

    public object ReadTerrainProgress(string context, string id)
    {
        lock (_gate)
        {
            CheckContext(context);
            return new { message = id == _terrainInProgress ? Volatile.Read(ref _terrainProgress) : null };
        }
    }

    public object CancelPendingRoute(TerrainContinueRequest request)
    {
        lock (_gate)
        {
            CheckContext(request.Context);
            if (_pendingTerrain?.Id == request.Id) DiscardPendingTerrain();
            return new { cancelled = true };
        }
    }

    private PendingRoute RequirePending(string id) =>
        _pendingTerrain is { } pending && pending.Id == id
            ? pending : throw new TieWebConflictException("待补齐的航线已经失效，请重新生成。");

    private object PublishDesign(PendingRoute pending, WorkareaRecord area)
    {
        // The top-level WPF snapshot represents a single child. Each child
        // keeps its own mother-line identity in the subdivision workspace.
        var plan = pending.Subdivision?.Partitions[0].Plan ?? pending.Plan;
        _workflow.SaveProject(pending.ProjectFile, plan, _layout.ResolveOperationDirectory(pending.Root, "route_export", area.Path),
            "Point,X,Y", "平面坐标（高斯-克吕格）", new[] { "西南", "西北", "东南", "东北" }[(int)pending.Request.StartDirection],
            "自动", pending.Subdivision);
        _pendingTerrain = null;
        var route = new TieWebSession(pending.ProjectFile, null, null);
        var preview = route.Read();
        foreach (string file in pending.Contents.Distinct(StringComparer.OrdinalIgnoreCase))
            _artifacts.RegisterGeneratedFile(pending.Root, file, "route_endpoint_design");
        _artifacts.RegisterGeneratedFile(pending.Root, pending.ProjectFile, "route_project");
        var workspace = ChangeRoute(pending.ProjectFile, route);
        return new { workspace, route = preview, disconnectedLines = pending.Gaps };
    }

    private void DiscardPendingTerrain()
    {
        var pending = _pendingTerrain;
        _pendingTerrain = null;
        if (pending is not null && !File.Exists(pending.ProjectFile)) DeleteDesignStage(pending.Root, pending.Data);
    }

    private static void DeleteDesignStage(string root, string path)
    {
        if (RouteProjectLocation.ContainsFile(root, path) && Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private static TerrainLibraryService EnsureTerrainLibrary()
    {
        var library = new TerrainLibraryService();
        if (string.IsNullOrWhiteSpace(library.Settings().DefaultDirectory))
            library.SetDefault(Path.Combine(Path.GetDirectoryName(TerrainLibraryService.SettingsPath)!, "公共地形库"));
        return library;
    }

    private string ResolveEndpointCsv(string root, WorkareaRecord area, string relative)
    {
        string input = ResolveArchivePath(root, relative);
        if (!RouteProjectLocation.ContainsFile(Path.Combine(root, area.Path), input) ||
            !Path.GetExtension(input).Equals(".csv", StringComparison.OrdinalIgnoreCase) || !File.Exists(input))
            throw new InvalidDataException("请选择当前工区内保存的端点 CSV。");
        return input;
    }

    public object UploadEndpoints(string context, string name, Stream content)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            var area = RequireArea(root);
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            if (!Path.GetExtension(name).Equals(".csv", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择正式航线端点 CSV。");
            string folder = Path.Combine(_layout.ResolveOperationDirectory(root, "route_endpoint_design", area.Path), "导入端点");
            Directory.CreateDirectory(folder);
            string path = GlobalWorkspaceService.UniqueFile(Path.Combine(folder, Path.GetFileName(name)));
            AtomicFileWriter.Write(path, stream => content.CopyTo(stream));
            _artifacts.RegisterGeneratedFile(root, path, "route_endpoint_design");
            return new { path = Path.GetRelativePath(root, path), name = Path.GetFileName(path) };
        }
    }

    public object ImportFormalResult(OpenWorkspaceRequest input)
    {
        lock (_gate)
        {
            CheckContext(input.Context);
            string root = RequireRoot();
            var area = RequireArea(root);
            string path = ResolveArchivePath(root, input.Path);
            if (!RouteProjectLocation.ContainsFile(Path.Combine(root, area.Path), path))
                throw new InvalidDataException("请选择当前工区内的航线结果清单。");
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            string? id = document.RootElement.TryGetProperty("workarea_id", out var target) ? target.GetString() : null;
            if (!string.Equals(id, area.WorkareaId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("航线清单的工区身份与当前工区不同。");
            var result = new RouteResultService(_managementStore, _workspaces, _artifacts).Import(root, path);
            return new { id = result.ResultId, status = result.Status };
        }
    }

    private object PrepareSubdivision(GenerateRouteRequest request, string root, WorkareaRecord area, string sourceBoundary,
        double cm, string datum, SurveyRegionGeometry region, SurveyLinePlanOptions lineOptions, string data, string projectFile)
    {
        var preparation = _kml.Prepare(sourceBoundary, cm, datum, lineOptions, request.MaxSortieKm);
        var cuts = request.PartitionCuts is { Length: > 0 } manual
            ? manual : _kml.CreateEqualCuts(preparation, request.PartitionAxis, request.Partitions);
        var bundle = _kml.WriteSubdivision(preparation, cuts, request.PartitionAxis, data);
        var subdivision = new RouteSubdivisionWorkspace
        {
            ManifestPath = bundle.ManifestPath, ManifestJson = File.ReadAllText(bundle.ManifestPath),
            MotherKmlPath = sourceBoundary, MotherKmlContent = File.ReadAllText(sourceBoundary), OverviewActive = true
        };
        var artifacts = bundle.OutputPaths.ToList();
        int gaps = 0;
        foreach (var child in bundle.Children)
        {
            var resolved = _kml.TryResolveGeneratedChild(child.KmlPath, out var reference) ? reference : null;
            var childBoundary = _kml.ReadProjectedBoundary(child.KmlPath, cm, datum).ToList();
            string source = child.EndpointCsvPath;
            ConcaveSplitRouteContext? split = null;
            int count = new ConcaveBoundaryLineService().Inspect(source).DisconnectedLines.Count;
            if (count > 0)
            {
                if (!request.SplitGaps && !request.ConnectGaps)
                    throw new InvalidDataException("子区含断段，请选择断段处理方式。");
                string childFolder = Path.Combine(data, child.PartitionCode + "_端点");
                Directory.CreateDirectory(childFolder);
                (source, split) = ResolveDisconnectedLines(source, childFolder, request.ConnectGaps);
                artifacts.Add(source);
                gaps += count;
            }
            var plan = _workflow.Generate(new(source, CreateRouteOptions(request, cm), split, child.PartitionCode, bundle.ManifestPath));
            SetDesignBasis(plan, request, true);
            RouteBoundarySafetyService.EnsurePlanInsideBoundary(plan, childBoundary, child.PartitionCode);
            subdivision.Partitions.Add(new()
            {
                PartitionCode = child.PartitionCode, Index = child.Index, KmlPath = child.KmlPath, EndpointCsvPath = child.EndpointCsvPath,
                RouteSourcePath = source, SourceSha256 = GeneratedArtifactIdentity.Hash(source), CentralMeridian = cm, Datum = datum,
                Cuts = resolved?.Cuts.ToList() ?? [], Boundary = childBoundary, Plan = plan, StartDirection = request.StartDirection,
                MaxSortieKm = request.MaxSortieKm, AglM = 100, Status = "GENERATED"
            });
        }
        var merged = new RoutePlanResult
        {
            SourcePath = bundle.MotherEndpointCsvPath, Mode = "projected", CentralMeridian = cm,
            Options = CreateRouteOptions(request, cm), Sorties = subdivision.Partitions.SelectMany(p => p.Plan!.Sorties).ToList()
        };
        SetDesignBasis(merged, request, true);
        return StageRoute(request, root, area, region, datum, data, projectFile, merged, artifacts.ToArray(), gaps, subdivision);
    }
}
