using MagOps.Core.Coordinates;
using MagOps.Core.Domain;
using MagOps.Core.Routes;
using MagOps.Core.SurveyPlanning;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record FormalExportRequest(string Revision, bool IncludeElevation = false, double? AglM = null, string[]? Sorties = null);
internal sealed record FormalEditRequest(string Revision, string Id, string Action, int Point = -1,
    double X = 0, double Y = 0, double X2 = 0, double Y2 = 0, string[]? Lines = null);

internal sealed partial class TieWebSession
{
    private static object DescribeFormal(State state) => new
    {
        canExport = state.Area is not null && state.Context.PendingPartitions == 0,
        canEdit = state.Plans.Any(plan => plan.Mode == "projected"),
        azimuth = state.Snapshot.Project.DesignBasis?.GridAzimuthDegrees,
        spacingM = state.Snapshot.Project.DesignBasis?.SurveySpacingM,
        initialLine = state.Snapshot.Project.DesignBasis?.InitialLineNumber,
        lineStep = state.Snapshot.Project.DesignBasis?.LineNumberIncrement,
        maxSortieKm = state.Snapshot.Project.MaxSortieKm,
        startDirection = state.Snapshot.Project.StartDirection,
        sorties = state.Plans.SelectMany(plan => plan.Sorties.Select(sortie =>
        {
            double meters = RouteCoordinateMath.RouteLength(sortie.Points, plan.Mode, plan.CentralMeridian);
            return new
            {
                id = sortie.Name, meters, partition = plan.PartitionCode, canEdit = plan.Mode == "projected", points = sortie.Points.Select(point =>
                {
                    var projected = ProjectPoint(point, plan.Mode, state.Context);
                    return new { projected.X, projected.Y, point.Line, point.Pid };
                }),
                overLimit = meters > plan.Options.MaxSortieKm * 1000
            };
        }))
    };

    private static SurveyBoundaryPoint ProjectPoint(MagOps.Core.Routes.RouteEndpoint point, string mode, TieLineWorkspace context)
    {
        if (mode == "geographic")
        {
            var (e, n) = CoordinateProjectionService.Forward(point.X, point.Y, new(context.Datum, context.Meridian));
            return new(e, n);
        }
        var en = RouteCoordinateMath.ResolveProjectedEN(point.X, point.Y);
        return new(en.E, en.N);
    }

    public object ReadBoundDesign()
    {
        lock (_gate)
        {
            var state = Open();
            if (state.Area?.Boundary is not null && state.Snapshot.Project.SubdivisionWorkspace is null)
                ValidateFormalBoundary(state.Plans.Single(), state.Context);
            return Describe(state, state.Lines);
        }
    }

    private static void ValidateFormalBoundary(RoutePlanResult plan, TieLineWorkspace context)
    {
        var region = context.Region;
        if (plan.Mode == "geographic")
        {
            var projection = new ProjectionParameters(context.Datum, context.Meridian);
            IReadOnlyList<SurveyBoundaryPoint> Geographic(IReadOnlyList<SurveyBoundaryPoint> ring) =>
                ring.Select(point =>
                {
                    var (lon, lat) = CoordinateProjectionService.Inverse(point.X, point.Y, projection);
                    return new SurveyBoundaryPoint(lon, lat);
                }).ToArray();
            region = new(region.Polygons.Select(polygon => new SurveyRegionPolygon(
                Geographic(polygon.OuterRing), polygon.Holes.Select(Geographic).ToArray())));
        }
        RouteBoundarySafetyService.EnsurePlanInsideBoundary(plan, region, "当前工区边界");
    }

    public object EditFormal(FormalEditRequest input)
    {
        lock (_gate)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(input.Revision);
            var state = Open(input.Revision);
            using var guard = state.Root is null ? null : WorkspaceFileLock.AcquireForRoot(state.Root);
            state = Open(input.Revision);
            var project = state.Snapshot.Project;
            var plan = state.Plans.SingleOrDefault(item => item.Sorties.Any(sortie => sortie.Name == input.Id))
                ?? throw new InvalidDataException("请选择当前正式架次。");
            if (plan.Mode != "projected") throw new InvalidDataException("正式航点编辑使用投影坐标。");
            var subdivision = project.SubdivisionWorkspace;
            var partition = subdivision?.Partitions.Single(item => ReferenceEquals(item.Plan, plan));
            var previous = plan.Sorties.Select(item => new RouteSortie
            {
                Name = item.Name, Points = item.Points.Select(point => point.Clone()).ToList(),
                SourceLines = item.SourceLines.ToList(), TaskReferences = item.TaskReferences.ToList()
            }).ToArray();
            int at = plan.Sorties.FindIndex(sortie => sortie.Name == input.Id);
            if (at < 0) throw new InvalidDataException("请选择当前正式架次。");
            var sortie = plan.Sorties[at];
            switch (input.Action)
            {
                case "reverse":
                    RoutePlanner.ReverseSortie(sortie);
                    break;
                case "move-next":
                case "move-prev":
                    var grouped = plan.Inference.Grouped;
                    if (input.Action == "move-next") RoutePlanner.MoveLastTwoToNext(plan.Sorties, at, grouped, plan.ActiveStartEndpoint);
                    else RoutePlanner.MoveFirstTwoFromNext(plan.Sorties, at, grouped, plan.ActiveStartEndpoint);
                    break;
                case "point":
                    if (input.Point < 0 || input.Point >= sortie.Points.Count || !double.IsFinite(input.X) || !double.IsFinite(input.Y))
                        throw new InvalidDataException("请选择有效航点并填写东、北坐标。");
                    var point = sortie.Points[input.Point];
                    var current = RouteCoordinateMath.ResolveProjectedEN(point.X, point.Y);
                    if (current.Axis == "X=N / Y=E") { point.X = input.Y; point.Y = input.X; }
                    else { point.X = input.X; point.Y = input.Y; }
                    sortie.SourceLines = [];
                    break;
                case "cut":
                    if (input.Lines is not { Length: > 0 }) throw new InvalidDataException("请选择要切分的母线。");
                    plan = _workflow.ApplyCutLine(plan, input.Lines, input.X, input.Y, input.X2, input.Y2).Plan;
                    break;
                default: throw new InvalidDataException("未知正式航线编辑动作。");
            }
            RouteIdentityService.EnsureReferences(plan.Sorties, previous);
            RoutePlanResult top = plan;
            if (partition is null)
                ValidateFormalBoundary(plan, state.Context);
            else
            {
                RouteBoundarySafetyService.EnsurePlanInsideBoundary(plan, partition.Boundary, partition.PartitionCode);
                partition.Plan = plan;
                partition.EditedSorties.RemoveAll(index => index >= plan.Sorties.Count);
                partition.ReversedSorties.RemoveAll(index => index >= plan.Sorties.Count);
                partition.BoundaryAdjustedSorties.RemoveAll(index => index >= plan.Sorties.Count);
                var changed = input.Action == "reverse" ? partition.ReversedSorties : partition.EditedSorties;
                if (at < plan.Sorties.Count && !changed.Contains(at)) changed.Add(at);
                top = subdivision!.Partitions.First(item => item.Plan is not null && item.PartitionCode == project.PartitionCode).Plan!;
            }
            try
            {
                _workflow.SaveProject(_projectPath, top, project.OutputDirectory, project.HeaderlessOrder, project.CoordMode,
                    project.StartDirection, project.PartitionStartSide, subdivision, expectedRevision: state.Snapshot.Revision);
            }
            catch (InvalidOperationException ex) { throw new TieWebConflictException(ex.Message); }
            _drafts.Clear();
            if (state.Root is not null && state.Area is not null)
                _artifacts.RegisterGeneratedFile(state.Root, _projectPath, "route_project");
            var next = Open();
            return Describe(next, next.Lines);
        }
    }

    private static string FormalSourcePath(RouteProjectFile project)
    {
        if (project.SubdivisionWorkspace is not { } subdivision) return project.CsvPath;
        using var document = System.Text.Json.JsonDocument.Parse(subdivision.ManifestJson);
        if (!document.RootElement.TryGetProperty("mother", out var mother) ||
            !mother.TryGetProperty("endpoint_csv", out var source) ||
            source.GetString() is not { Length: > 0 } file)
            return project.CsvPath;
        string directory = Path.GetDirectoryName(subdivision.ManifestPath)!;
        string candidate = Path.GetFullPath(Path.Combine(directory, file));
        return File.Exists(candidate) && RouteProjectLocation.ContainsFile(directory, candidate) ? candidate : project.CsvPath;
    }

    public object ExportFormal(FormalExportRequest input)
    {
        lock (_gate)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(input.Revision);
            var state = Open(input.Revision);
            if (state.Root is null || state.Area is null || state.Context.PendingPartitions != 0)
                throw new InvalidDataException("请先生成当前工区的所有正式架次。");
            using var guard = WorkspaceFileLock.AcquireForRoot(state.Root);
            state = Open(input.Revision);
            var context = state.Context;
            foreach (var source in state.Plans) ValidateFormalBoundary(source, context);
            var project = state.Snapshot.Project;
            var wanted = input.Sorties?.ToHashSet(StringComparer.Ordinal);
            var selection = state.Plans.SelectMany(source => source.Sorties).Where(sortie => wanted is null || wanted.Contains(sortie.Name)).ToList();
            if (selection.Count == 0 || (wanted is not null && wanted.Count != selection.Count))
                throw new InvalidDataException("请选择有效的正式架次。");
            var first = state.Plans[0];
            var plan = new RoutePlanResult
            {
                CentralMeridian = first.CentralMeridian, Mode = first.Mode, SourcePath = FormalSourcePath(project),
                DesignBasis = first.DesignBasis, Options = first.Options, Sorties = selection,
                AccessPlanning = state.Plans.Length == 1 ? first.AccessPlanning : null,
                ExecutionSegments = state.Plans.SelectMany(source => source.ExecutionSegments).ToList()
            };
            if (plan.HasOverLimitSorties)
                throw new InvalidDataException("有正式架次超过航程上限，请调整布设参数，或编辑超长架次后保存。");

            double agl = input.IncludeElevation ? input.AglM ?? ReadKmlFlightSettings(state)?.AglM ?? state.Snapshot.Project.KmzAglM : 0;
            if (!double.IsFinite(agl) || agl < 0) throw new InvalidDataException("目标 AGL 须为非负数。");
            string? terrain = input.IncludeElevation ? ResolveTerrain(state) : null;
            if (input.IncludeElevation)
            {
                if (!File.Exists(terrain)) throw new InvalidDataException("请先为工区绑定有效地形，或启动时指定 DEM。");
                var projection = new ProjectionParameters(context.Datum, context.Meridian);
                var boundary = context.Region.Polygons.SelectMany(polygon => polygon.OuterRing)
                    .Select(point => CoordinateProjectionService.Inverse(point.X, point.Y, projection));
                if (!new RouteTerrainCoverage(boundary, [plan]).Covers(new TerrainSetSampler(terrain), out string reason))
                    throw new InvalidDataException(reason);
            }
            var area = state.Area!;
            string root = state.Root!;
            string id = Guid.NewGuid().ToString("N");
            string folder = Path.Combine(state.OutputPath, $"正式作业航线_{DateTime.Now:yyyyMMdd_HHmmss}_{id}");
            var artifactContext = new GeneratedArtifactContext(_workspace.GetWorkspaceReadOnly(root).ProjectId, area.WorkareaId);
            var export = _workflow.Export(plan, new(root, folder, area.DisplayName, true, false, artifactContext,
                terrain, agl, input.IncludeElevation));
            _workflow.FinalizeManagedExport(plan, export, root,
                Path.Combine(folder, $"{WorkspaceService.Slug(area.DisplayName)}_航线结果清单_route-v25.json"), artifactContext);
            return CompleteKmlExport(state, id, Path.GetDirectoryName(export.Bundle.OutputPaths[0])!, export.Bundle.OutputPaths, input.IncludeElevation, agl, terrain);
        }
    }
}
