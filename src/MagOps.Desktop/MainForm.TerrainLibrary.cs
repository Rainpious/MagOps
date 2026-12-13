using MagOps.Core.Coordinates;
using MagOps.Core.Routes;
using MagOps.Infrastructure.Services;
namespace MagOps.Desktop;
public sealed partial class MainForm
{
    private TerrainContours? ReadDesignContours(Func<IEnumerable<(double Lon, double Lat)>> points,
        double? meridian, string datum)
    {
        try
        {
            var area = CurrentWorkareaRelativePath;
            string root = IsProjectInitialized() ? Root : "";
            string path = _routeWorkspace.GetTerrainDemPath();
            var coverage = new RouteTerrainCoverage(points(), []);
            return BusyOperationDialog.RunCancellable(this, "预览地形", "正在读取本地 DEM…", (progress, token) =>
            {
                if (string.IsNullOrWhiteSpace(path) && root.Length > 0)
                    path = new WorkareaTerrainService().Resolve(root, area, out _) ?? "";
                var sampler = !string.IsNullOrWhiteSpace(path) ? new TerrainSetSampler(path)
                    : new TerrainSetSampler(coverage.FindLocal(new TerrainLibraryService())
                        ?? throw new InvalidOperationException("请在地形库中补齐当前范围的 DEM。"));
                var layer = TerrainContours.Read(sampler, coverage.Extent, token);
                if (layer.Segments.Count == 0) throw new InvalidOperationException("当前范围没有可绘制的等高线。");
                if (meridian is not double cm) return layer;
                // Project once per load, outside the paint loop, using the map's own meridian and datum.
                var projected = new List<ContourSegment>(layer.Segments.Count);
                foreach (var s in layer.Segments)
                {
                    token.ThrowIfCancellationRequested();
                    var a = CoordinateService.GaussKrugerForward(s.X1, s.Y1, cm, datum);
                    var b = CoordinateService.GaussKrugerForward(s.X2, s.Y2, cm, datum);
                    projected.Add(new(a.Easting, a.Northing, b.Easting, b.Northing, s.Level));
                }
                return layer with { Segments = projected };
            });
        }
        catch (OperationCanceledException) { SetStatus("已取消预览地形。"); }
        catch (Exception ex) { SetStatus("等高线未显示。" + ex.Message); }
        return null;
    }

    private void ShowBoundaryTerrain(bool afterExport)
    {
        var batch = _lastCoordinateBatch;
        string prefix = afterExport ? "范围 KML 已保存。" : "";
        _coordinateWorkspace.SetContours(null);
        if (batch == null || batch.Results.Count < 3) return;
        try
        {
            string area = CurrentWorkareaRelativePath;
            bool managed = IsProjectInitialized() && area.Length != 0;
            string root = managed ? Root : "";
            long revision = _projectWorkareaContext.Current.Revision;
            var coverage = new RouteTerrainCoverage(batch.Results.Select(p => (p.Longitude, p.Latitude)), []);
            var workareas = new WorkareaTerrainService();
            var prefs = afterExport ? Aw3d30DownloadPreferences.Load()
                : new Aw3d30DownloadPreferences { DownloadMissingOnMatch = false };
            string? path = null;
            TerrainSelection? selection = null;
            string? previewError = null;
            var contours = BusyOperationDialog.RunCancellable<TerrainContours?>(this,
                afterExport ? "范围 KML 已保存 · 准备地形" : "预览本地地形",
                "正在检查工区地形和本地资料库…", (progress, token) =>
                {
                    if (managed) path = workareas.Resolve(root, area, out _);
                    var sampler = path == null ? null : new TerrainSetSampler(path);
                    if (sampler == null || !coverage.Covers(sampler, out _, token))
                    {
                        if (afterExport) new GlobalWorkspaceService().EnsureDefaultLibrary();
                        if (string.IsNullOrWhiteSpace(new TerrainLibraryService().Settings().DefaultDirectory))
                            throw new InvalidOperationException("请先设置公共地形资料库。");
                        selection = coverage.MatchBoundaryAsync(prefs, progress, token).GetAwaiter().GetResult();
                        if (selection == null)
                            throw new InvalidOperationException("本地 DEM 未覆盖当前范围，请在地形下载中补齐。");
                        sampler = new TerrainSetSampler(selection);
                    }
                    progress.Report("正在提取工区及周边等高线…");
                    try
                    {
                        var layer = TerrainContours.Read(sampler, coverage.Extent, token);
                        token.ThrowIfCancellationRequested();
                        return layer;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        previewError = ex.Message;
                        return null;
                    }
                });
            if (!ReferenceEquals(batch, _lastCoordinateBatch) || revision != _projectWorkareaContext.Current.Revision ||
                (managed && TerrainContextKey() != Path.GetFullPath(root) + "|" + area))
                return;
            if (afterExport && managed)
            {
                if (selection != null) path = workareas.Bind(root, area, selection);
                _routeWorkspace.SetTerrainDemPath(path!);
                _routeTerrainLoadedProjectRoot = TerrainContextKey();
                prefix += "工区地形已就绪。";
            }
            if (contours is null || contours.Segments.Count == 0)
            {
                SetStatus(prefix + (previewError ?? "预览范围内没有可绘制的等高线。"));
                return;
            }
            _coordinateWorkspace.SetContours(contours);
            SetStatus(prefix + $"基础等高距 {contours.Interval} m，随缩放调整显示。DEM 高程 {contours.Minimum:F0}～{contours.Maximum:F0} m。" +
                (contours.MissingSamples > 0 ? "缺测区域已留空。" : ""));
        }
        catch (OperationCanceledException)
        {
            SetStatus(prefix + "已取消地形准备。");
        }
        catch (Exception ex)
        {
            SetStatus(prefix + "地形未就绪。" + ex.Message);
            TransientNotice.Show(this, ex.Message, prefix + "地形未就绪");
        }
    }

    private void DownloadAw3d30Terrain()
    {
        var points = GetCurrentRouteWorkareaLonLat();
        using var dialog = points.Count > 0
            ? new Aw3d30DownloadDialog(points.Min(p => p.Lon), points.Min(p => p.Lat), points.Max(p => p.Lon), points.Max(p => p.Lat))
            : new Aw3d30DownloadDialog();
        dialog.ShowTerrainDialog(this);
    }
    private void PrepareRouteTerrain(RoutePlanResult candidate, Action finish)
    {
        string root = Root, area = CurrentWorkareaRelativePath;
        long revision = _projectWorkareaContext.Current.Revision;
        var boundary = FindWorkareaBoundary();
        var coverage = new RouteTerrainCoverage(GetRouteWorkareaLonLat(candidate), [candidate], TieTerrainSamples(candidate));
        var library = new TerrainLibraryService();
        string current = _routeWorkspace.GetTerrainDemPath();
        if (File.Exists(current) && BusyOperationDialog.Run(this, "检查工区地形", "沿飞行路径核对高程…",
            () => coverage.CoversFile(current)))
        {
            finish();
            return;
        }

        EnsureDefaultTerrainLibrary();
        void Apply(TerrainSelection selection)
        {
            if (revision != _projectWorkareaContext.Current.Revision || TerrainContextKey() != Path.GetFullPath(root) + "|" + area)
                throw new OperationCanceledException("工区已切换，请在当前工区重新生成。");
            if (!string.Equals(boundary, FindWorkareaBoundary(), StringComparison.OrdinalIgnoreCase))
                throw new OperationCanceledException("工区边界已更新，请按新边界重新生成。");
            EnsureRoutePlanMatchesProjectSpatialReference(candidate.CentralMeridian);
            string manifest = new WorkareaTerrainService().Bind(root, area, selection);
            _routeWorkspace.SetTerrainDemPath(manifest);
            _routeTerrainLoadedProjectRoot = TerrainContextKey();
            finish();
        }
        var local = BusyOperationDialog.Run(this, "匹配本地地形", "检查公共库中的瓦片与沿线采样点…", () => coverage.FindLocal(library));
        if (local is not null) Apply(local);
        else
        {
            SetStatus("请选择地形模型，补齐后将继续生成当前航线。");
            _routeWorkspace.RequestRouteTerrain(coverage, area, Apply);
        }
    }

    private IEnumerable<(double Lon, double Lat)> TieTerrainSamples(RoutePlanResult plan)
    {
        var designs = plan.CheckLines.Where(l => l.Design is not null).ToArray();
        if (designs.Length == 0) yield break;
        var prior = designs[0].Design!;
        string? boundary = FindWorkareaBoundary(preferred: prior.BoundaryPath);
        if (boundary is null) yield break;
        var plans = _routePartitionContexts.Values.Where(c => c.Plan is not null && c.PartitionCode != plan.PartitionCode)
            .Select(c => c.Plan!).Append(plan).ToArray();
        var context = new TieLineWorkspace(boundary, plans, prior.Datum);
        var lines = plans.SelectMany(p => p.CheckLines).DistinctBy(l => l.Id);
        foreach (var flight in TieFlightPlanner.Build(lines, context.Version, context.MaxSortieM, context.Bearing))
        {
            var sortie = context.ToWorkRoute(flight);
            foreach (var point in RouteExportService.BuildDjiRouteKmlPoints(sortie, "geographic", context.Meridian))
                yield return point;
        }
    }

    private void EnsureDefaultTerrainLibrary()
    {
        if(string.IsNullOrWhiteSpace(new TerrainLibraryService().Settings().DefaultDirectory))ConfigureDefaultTerrainLibrary();
    }
    private void ConfigureDefaultTerrainLibrary()
    {
        using var dialog=new FolderBrowserDialog { Description="设置默认公共地形资料库；选择原库可重新连接，原文件不移动",SelectedPath=new TerrainLibraryService().Settings().DefaultDirectory,ShowNewFolderButton=true };
        var files = FileInteractions.For(this, "terrain-library", projectLevel: true, global: true);
        files.Prepare(dialog, current: new TerrainLibraryService().Settings().DefaultDirectory);
        if(NativeWpf.NativeSpatialDialog.ShowSystem(dialog, this)!=DialogResult.OK)throw new OperationCanceledException();
        var library=new TerrainLibraryService();
        if(File.Exists(TerrainLibraryService.IndexPath(dialog.SelectedPath)))library.Reconnect(dialog.SelectedPath);
        else library.SetDefault(dialog.SelectedPath);
        files.DirectorySucceeded(dialog.SelectedPath);
        SetStatus("默认地形资料库："+dialog.SelectedPath+"；既有工区选用来源保持不变。");
    }
    private void MatchRouteTerrainTiles()
    {
        if(!IsProjectInitialized()||string.IsNullOrWhiteSpace(CurrentWorkareaRelativePath))throw new InvalidOperationException("请先选择项目与工区。");
        EnsureDefaultTerrainLibrary();var points=GetCurrentRouteWorkareaLonLat();
        if(points.Count==0)throw new InvalidOperationException("请先生成航线，获得当前范围后匹配；也可直接导入并多选瓦片。");
        var library=new TerrainLibraryService();
        var preferences = Aw3d30DownloadPreferences.Load();
        var assets=library.Query(points.Min(p=>p.Lon),points.Min(p=>p.Lat),points.Max(p=>p.Lon),points.Max(p=>p.Lat));
        if(assets.Count==0)throw new InvalidOperationException("公共库没有覆盖当前范围的候选瓦片，请先导入所需GeoTIFF。");
        using var selectionDialog=new TerrainTileSelectionDialog(assets, preferences.DownloadSource);
        if(NativeWpf.NativeSpatialDialog.Show(selectionDialog, this)!=DialogResult.OK)throw new OperationCanceledException();
        string manifest=new WorkareaTerrainService().Bind(Root,CurrentWorkareaRelativePath,library.Select(selectionDialog.SelectedAssets,true));
        ChooseRouteTerrainDem(manifest);
    }
    private void PackageRouteTerrainTiles()
    {
        string path=RequireRouteKmlTerrain();
        if(!path.EndsWith(".terrain.json",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("请先将旧地形导入公共库并绑定工区。");
        using var dialog=new FolderBrowserDialog{Description="选择空目录打包当前工区所需瓦片与引用（不会移动公共库文件）",ShowNewFolderButton=true};
        var files = FileInteractions.For(this, "terrain-package", "output"); files.Prepare(dialog);
        if(NativeWpf.NativeSpatialDialog.ShowSystem(dialog, this)!=DialogResult.OK)throw new OperationCanceledException();
        string result = new TerrainLibraryService().ExportSelection(path,dialog.SelectedPath);
        files.OutputSucceeded(dialog.SelectedPath, directory: true);
        SetStatus("已打包地形：" + result);
    }
}
