using MagOps.Core.Coordinates;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record WebCoordinates(string Context, string Input, CoordinateInputMode Mode, CoordinateProjectionKind Projection,
    double? Meridian = null, bool Auto = true, string Datum = "WGS84", int UtmZone = 48, bool Southern = false,
    bool NorthingFirst = false, double FalseEasting = 500000, double FalseNorthing = 0, string? Separators = null,
    string? Action = null);
internal sealed record WebMeridian(string Context, double Value, string? Source);
internal sealed record WebTerrainRequest(string Context, string? Path, int Resolution = 30);

internal sealed partial class WebWorkspaceSession
{
    public object ReadSpatial(string context)
    {
        lock (_gate)
        {
            CheckContext(context);
            string root = RequireRoot();
            var area = RequireArea(root);
            var use = _workspaces.ReadWorkareaSpatialContext(root, area.Path);
            object? boundary = null, terrain = null;
            string? boundaryError = null, terrainError = null;
            if (area.Boundary is { } current)
            {
                try
                {
                    var path = WorkspaceService.ResolveBoundBoundary(root, area);
                    var polygons = _kml.ReadRegionPolygons(path);
                    var points = polygons.SelectMany(polygon => polygon.OuterRing).ToArray();
                    boundary = new { current.SourceName, current.Sha256, current.Projection,
                        extent = new TerrainCoverageRequest(points.Min(p => p.Longitude), points.Min(p => p.Latitude),
                            points.Max(p => p.Longitude), points.Max(p => p.Latitude)), polygons };
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException) { boundaryError = ex.Message; }
            }
            try
            {
                var path = _workareaTerrain.Resolve(root, area.Path, out _);
                if (path is not null)
                {
                    if (path.EndsWith(".terrain.json", StringComparison.OrdinalIgnoreCase))
                        terrain = new { name = Path.GetFileName(path), tiles = TerrainLibraryService.ReadSelection(path).Tiles };
                    else terrain = new { name = Path.GetFileName(path), sha256 = GeneratedArtifactIdentity.Hash(path) };
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { terrainError = ex.Message; }
            return new
            {
                area = area.DisplayName, meridian = use.CentralMeridian, source = use.CentralMeridianSource,
                boundary, terrain, boundaryError, terrainError,
                library = new TerrainLibraryService().Settings().DefaultDirectory
            };
        }
    }

    public object ConfirmMeridian(WebMeridian input)
    {
        lock (_gate)
        {
            CheckContext(input.Context);
            string root = RequireRoot();
            var area = RequireArea(root);
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            string? boundary = area.Boundary is null ? null : WorkspaceService.ResolveBoundBoundary(root, area);
            ProjectionParameters? projection = area.Boundary?.Projection;
            // The archived boundary is geographic KML, so the same vertices can be reprojected.
            if (boundary is not null && projection?.Kind == CoordinateProjectionKind.GaussKruger)
            {
                projection = projection with { CentralMeridian = input.Value };
                _kml.ReadProjectedRegion(boundary, input.Value, projection.Datum);
            }
            _workspaces.ConfirmWorkareaMeridian(root, area.Path, input.Value, input.Source?.Trim() is { Length: > 0 } note ? note : "网页坐标与空间确认");
            if (boundary is not null && projection?.Kind == CoordinateProjectionKind.GaussKruger)
                _workspaces.BindWorkareaBoundary(root, area.Path, boundary, projection, area.Boundary?.SourceName);
            return ChangeRoute(null, null);
        }
    }

    public object ConvertCoordinates(WebCoordinates input)
    {
        lock (_gate)
        {
            CheckContext(input.Context);
            string root = RequireRoot();
            var area = RequireArea(root);
            if (!Enum.IsDefined(input.Mode) || !Enum.IsDefined(input.Projection))
                throw new InvalidDataException("请选择有效的坐标格式和投影。");
            if (input.Input is null || input.Input.Length > 250000) throw new InvalidDataException("坐标输入过长。");
            var known = _workspaces.ReadWorkareaSpatialContext(root, area.Path);
            var parameters = new ProjectionParameters(input.Datum, input.Meridian ?? known.CentralMeridian,
                input.FalseEasting, input.FalseNorthing, input.NorthingFirst ? XyAxisOrder.NorthingEasting : XyAxisOrder.EastingNorthing,
                input.Projection, input.UtmZone, input.Southern);
            var batch = CoordinateService.ConvertBatch(input.Input, input.Mode, parameters, input.Auto, input.Separators);
            if (input.Action is null) return new { batch };
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var records = new CoordinateRegistryService(_managementStore, _workspaces);
            string kind = input.Action;
            string operation = kind switch
            {
                "ply" => "coordinate_oasis_ply",
                "kml" or "boundary" => "coordinate_kml_range",
                "csv" or "register" => "coordinate_export",
                _ => throw new InvalidDataException("未知坐标输出类型。")
            };
            string ext = kind == "ply" ? ".ply" : kind is "kml" or "boundary" ? ".kml" : ".csv";
            string dir = _layout.EnsureOperationDirectory(root, operation, area.Path);
            string path = GlobalWorkspaceService.UniqueFile(Path.Combine(dir, WorkspaceService.Slug(area.DisplayName) + "_WEB坐标" + ext));
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var rows = batch.Results.Select((row, index) => new CoordinateRecord
            {
                CoordinateId = Guid.NewGuid().ToString("N"), LongitudeDeg = row.Longitude, LatitudeDeg = row.Latitude,
                XM = row.X, YM = row.Y, Crs = row.Datum + " / " + row.ProjectionKind + " " + row.CentralMeridian,
                AxisOrder = row.AxisOrderLabel, SourceRow = index + 1, Notes = row.PointId ?? ""
            }).ToArray();
            object? workspace = null;
            if (ext == ".kml")
            {
                var selected = parameters with { CentralMeridian = batch.CentralMeridian };
                if (kind == "boundary")
                {
                    if (selected.Kind != CoordinateProjectionKind.GaussKruger || selected.FalseEasting != 500000 ||
                        selected.FalseNorthing != 0)
                        throw new InvalidDataException("正式航线使用标准高斯三度带，先以该投影转换再绑定工区边界。");
                    if (known.CentralMeridian is double confirmed && Math.Abs(confirmed - batch.CentralMeridian) > 1e-9)
                        throw new InvalidDataException("转换中央子午线与工区设置不同，请确认后再绑定。");
                }
                new KmlRangeExportService().WriteRange(path, batch.Results.Select(point => new GeoCoordinate(point.Longitude, point.Latitude)),
                    new(), new(known.DisplayName, area.DisplayName, "网页坐标转换", "已转换", batch.CentralMeridian));
                if (kind == "boundary")
                {
                    _kml.ReadProjectedRegion(path, batch.CentralMeridian, selected.Datum);
                    _workspaces.BindWorkareaBoundary(root, area.Path, path, selected);
                    workspace = ChangeRoute(null, null);
                }
            }
            else if (kind == "ply") records.ExportCleanXyPly(path, batch);
            else records.WriteCoordinateCsv(path, rows);
            _artifacts.RegisterGeneratedFile(root, path, operation);
            if (kind == "register") records.Register(root, rows, relative);
            return new { batch, path = relative, workspace };
        }
    }

    private RouteTerrainCoverage BoundaryTerrain(string root, WorkareaRecord area)
    {
        var points = _kml.ReadRegionPolygons(WorkspaceService.ResolveBoundBoundary(root, area))
            .SelectMany(polygon => polygon.OuterRing).Select(point => (point.Longitude, point.Latitude));
        return new RouteTerrainCoverage(points, []);
    }

    public object ConfigureTerrainLibrary(WebTerrainRequest input)
    {
        lock (_gate)
        {
            CheckContext(input.Context);
            _ = RequireArea(RequireRoot());
            ArgumentException.ThrowIfNullOrWhiteSpace(input.Path);
            string directory = Path.GetFullPath(input.Path.Trim());
            var library = new TerrainLibraryService();
            if (File.Exists(TerrainLibraryService.IndexPath(directory))) library.Reconnect(directory);
            else library.SetDefault(directory);
            return ReadSpatial(input.Context);
        }
    }

    public object BindLocalTerrain(WebTerrainRequest input)
    {
        lock (_gate)
        {
            CheckContext(input.Context);
            string root = RequireRoot();
            var area = RequireArea(root);
            string path = Path.GetFullPath(input.Path?.Trim() ?? throw new InvalidDataException("请选择本机地形文件。"));
            if (!File.Exists(path) || (!path.EndsWith(".tif", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(".tiff", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".terrain.json", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("请选择已有的 DEM GeoTIFF 或地形清单。");
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var sampler = new TerrainSetSampler(path);
            if (!BoundaryTerrain(root, area).Covers(sampler, out string reason)) throw new InvalidDataException(reason);
            EnsureTerrainLibrary();
            _workareaTerrain.Archive(root, area.Path, path, _layout);
            return ReadSpatial(input.Context);
        }
    }

    public async Task<object> DownloadSpatialTerrain(WebTerrainRequest input, CancellationToken token)
    {
        if (input.Resolution is not (30 or 90)) throw new InvalidDataException("请选择 GLO-30 或 GLO-90。");
        string root, areaId, hash;
        RouteTerrainCoverage coverage;
        lock (_gate)
        {
            CheckContext(input.Context);
            root = RequireRoot();
            var area = RequireArea(root);
            areaId = area.WorkareaId;
            hash = area.Boundary?.Sha256 ?? throw new InvalidDataException("请先绑定工区边界。");
            coverage = BoundaryTerrain(root, area);
        }
        EnsureTerrainLibrary();
        TerrainSelection selection;
        try { selection = await coverage.CompleteAsync(input.Resolution, new Progress<string>(), token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException("地形下载超时，请重试。"); }
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            CheckContext(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(root);
            var area = RequireArea(root);
            if (area.WorkareaId != areaId || area.Boundary?.Sha256 != hash) throw new TieWebConflictException("工区边界已更新，请重新核对下载范围。");
            _workareaTerrain.Bind(root, area.Path, selection);
            return ReadSpatial(input.Context);
        }
    }
}
