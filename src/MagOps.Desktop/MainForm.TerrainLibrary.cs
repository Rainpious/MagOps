using MagOps.Core.Coordinates;
using MagOps.Core.Routes;
using MagOps.Infrastructure.Services;
namespace MagOps.Desktop;
public sealed partial class MainForm
{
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
        if (preferences.DownloadMissingOnMatch)
        {
            var request = new TerrainCoverageRequest(Math.Max(-180, points.Min(p => p.Lon) - .001), Math.Max(-90, points.Min(p => p.Lat) - .001),
                Math.Min(180, points.Max(p => p.Lon) + .001), Math.Min(90, points.Max(p => p.Lat) + .001));
            var missing = BusyOperationDialog.Run(this, "检查本地地形", "核对所选数据源瓦片，已有完整瓦片直接复用…", () => preferences.DownloadSource == CopernicusDem.Jaxa
                ? new Aw3d30TerrainProvider().Inspect(request).Missing.Count
                : CopernicusDem.MissingCount(request, preferences.DownloadSource == CopernicusDem.Glo90 ? 90 : 30));
            if (missing > 0)
            {
                using var download = new Aw3d30DownloadDialog(request.West, request.South, request.East, request.North) { StartDownloadOnShown = true };
                download.ShowTerrainDialog(this);
                if (!download.DownloadCompleted) throw new OperationCanceledException("补下载未完成，保留原工区地形选用。");
                preferences = Aw3d30DownloadPreferences.Load();
            }
        }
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
