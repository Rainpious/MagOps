using System.Globalization;
using MagOps.Application;
using MagOps.Core.Diurnal;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record WebReviewStart(string Context, string Route, string? Date, string? Batch = null, bool PinFlightContext = false);
internal sealed record WebPassDecision(string Id, string Status, bool Repeat);
internal sealed record WebReviewSave(string Context, string Revision, string Reviewer, WebPassDecision[] Passes,
    ManualFlightLegAssignment[] Assignments, ProductionAnomalyDecision[] Anomalies);
internal sealed record WebProcessingExport(string Context, string Revision, string T0 = "GLOBAL", double? FixedT0 = null);

internal sealed partial class WebWorkspaceSession
{
    private sealed record WebReviewLocation(string Route, string? Date, string SavedHash, string? Batch = null);
    private sealed record WebProcessingProduct(string Csv, string Sha256, string? Date, string? Route, string? Batch,
        string? RouteSha256 = null, bool RouteCurrent = true);
    private sealed record ProcessingReview(FieldScope Scope, SelectedFieldRoute Route, FieldMagFolderAnalysis Analysis,
        string RouteId, string? Date, string? Batch, bool Pinned, string Revision, string SavedHash, AuditProductionRequest Request,
        AuditProductionResult Result, AuditProductionService Service);
    private ProcessingReview? _processingReview;

    private string ProcessingDirectory(FieldScope scope) => _layout.ResolveOperationDirectory(scope.Root, "processing_diurnal", scope.Area.Path);

    public object ReadProcessing(string context, string? day = null, string? batch = null)
    {
        lock (_gate)
        {
            var scope = FieldRegion(context);
            string directory = ProcessingDirectory(scope);
            string hash = ReviewFileHash(directory);
            var location = _managementStore.Read<WebReviewLocation?>(Path.Combine(directory, "MagOps_网页核验位置.json"), null);
            var routes = Routes(scope.Root, scope.Area);
            var handoff = day is null ? null : FieldProcessingHandoff(scope, day, batch);
            bool restore = location is not null && location.SavedHash == hash && routes.Any(row => row.Id == location.Route) &&
                (handoff is null || handoff.Date == location.Date && handoff.Batch == location.Batch && handoff.Route is { } pinned &&
                    SameDatedDesign(scope, pinned, RequireFieldRoute(scope, location.Route)));
            var review = _processingReview;
            bool remembered = review is not null && SameScope(scope, review.Scope) && review.SavedHash == hash &&
                (handoff is null || review.Pinned && handoff.Date == review.Date && handoff.Batch == review.Batch && handoff.Route is { } expected &&
                    SameDatedDesign(scope, expected, review.Route));
            string? route = remembered ? review!.RouteId : restore ? location!.Route : handoff?.Route;
            var product = FindProcessingProduct(scope, location);
            return new
            {
                routes = routes.Select(row => new { row.Id, row.Name }), route,
                date = remembered ? review!.Date : restore ? location!.Date : handoff?.Date,
                batch = remembered ? review!.Batch : restore ? location!.Batch : handoff?.Batch, handoff,
                restore, hasSaved = hash.Length > 0,
                hasData = Directory.Exists(scope.Folder),
                current = remembered ? PresentReview(review!) : null,
                csv = product?.Csv, product
            };
        }
    }

    public object AnalyzeProcessing(WebReviewStart input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            _processingReview = BuildProcessingReview(scope, input);
            return PresentReview(_processingReview);
        }
    }

    private ProcessingReview BuildProcessingReview(FieldScope scope, WebReviewStart input, bool permitUnmatched = false,
        FieldMagFolderAnalysis? observations = null)
    {
        string? batch = input.Batch == "*" ? null : input.Batch;
        var route = RequireFieldRoute(scope, input.Route);
        var analysis = observations ?? GetFieldScan(scope, false).Analysis;
        DateTime? selectedDate = string.IsNullOrWhiteSpace(input.Date) ? null : FieldDate(input.Date);
        FlightBatchRecord? flight = null;
        if (input.PinFlightContext || !string.IsNullOrEmpty(input.Batch))
        {
            if (selectedDate is null) throw new InvalidDataException("从实飞接续时请选择作业日。");
            var handoff = FieldProcessingHandoff(scope, input.Date!, input.Batch);
            if (handoff.NeedsBatch || handoff.Flights.Count > 0 && handoff.Route is null)
                throw new InvalidDataException(handoff.Message);
            if (handoff.Route is { } expected && !SameDatedDesign(scope, expected, route))
                throw new InvalidDataException("所选设计与该作业日或实飞批次登记的版本不一致。");
            if (!string.IsNullOrEmpty(batch))
                flight = RequireObservationFlight(scope, batch, input.Date!);
        }
        IReadOnlyList<UavMagCanonicalSample> dataForWindows = selectedDate is { } selected
            ? FieldMagDataService.SliceByProjectDate(analysis, selected).UavSamples : analysis.UavSamples;
        string[]? observationFiles = null;
        if (flight is not null)
        {
            observationFiles = ObservationFiles(scope, flight, dataForWindows);
            if (observationFiles.Length == 0)
                throw new InvalidDataException("所选实飞批次须先关联该作业日的机载原始资料。");
            var linked = observationFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
            dataForWindows = dataForWindows.Where(row => linked.Contains(row.SourceFile)).ToArray();
        }
        var windows = new FlightWindowInferenceService().Infer(dataForWindows).Candidates.Select(row => row.Window).ToArray();
        if (windows.Length == 0 && !permitUnmatched)
            throw new InvalidDataException("所选范围没有可识别的机载航段。");
        string directory = ProcessingDirectory(scope);
        string hash = ReviewFileHash(directory);
        var location = _managementStore.Read<WebReviewLocation?>(Path.Combine(directory, "MagOps_网页核验位置.json"), null);
        var spatialService = new WorkareaSpatialService();
        var range = spatialService.LoadRange(scope.Root, scope.Area.Path, _managementStore)
            ?? WorkareaSpatialService.FromTasks(scope.Area.Path, route.Snapshot.SurveyLines);
        var settings = Fieldwork().GetFieldOperationsSettings(scope.Root, scope.Area.Path);
        var screening = (settings?.SpatialScreening ?? new(range, new())) with
        {
            Range = range, RouteFingerprint = route.Snapshot.Fingerprint, SourceFingerprint = analysis.Fingerprint
        };
        string spatialHash = WorkareaSpatialService.ContextFingerprint(screening);
        if (settings?.SpatialScreening is not { } savedSpatial || savedSpatial.SourceFingerprint != analysis.Fingerprint ||
            savedSpatial.ContextFingerprint != spatialHash)
            screening = screening with { Decisions = [], ExcludedSamples = [] };
        screening = screening with { ContextFingerprint = spatialHash };
        var projection = _workspaces.ReadWorkareaSpatialContext(scope.Root, scope.Area.Path);
        var track = SegmentationParameterStore.LoadDefaults(SegmentationParameterStore.DefaultsPath(scope.Root, scope.Area.Path));
        var request = new AuditProductionRequest(analysis.Fingerprint, windows, [], [], true)
        {
            RouteFingerprint = route.Snapshot.Fingerprint, SpatialScreening = screening,
            ScreeningFingerprint = spatialService.Screen(analysis, screening).Fingerprint,
            TrackSegmentation = track, TrackSegmentationFingerprint = TrackSegmentationReferenceService.Fingerprint(track),
            ProjectCentralMeridian = projection.CentralMeridian, RequirePassConfirmation = true,
            ObservationDay = selectedDate is null ? null : input.Date, ObservationFiles = observationFiles
        };
        var previous = location?.SavedHash == hash && (location.Route != input.Route || location.Date != input.Date || location.Batch != batch) ||
            location?.SavedHash != hash && selectedDate is not null ? null
            : SegmentationReviewStore.LoadLatest(directory, screening, analysis);
        if (previous is not null && previous.SourceFingerprint == request.SourceFingerprint &&
            previous.RouteFingerprint == request.RouteFingerprint && previous.ScreeningFingerprint == request.ScreeningFingerprint &&
            previous.RecognitionVersion == AuditProductionService.RecognitionVersion(previous) &&
            previous.ProjectCentralMeridian == request.ProjectCentralMeridian)
        {
            // Browser-inferred windows store absolute source paths. The same project can be reopened from a relocated copy.
            var currentWindows = windows.ToDictionary(window => (window.MissionExecutionId, window.StartUtc, window.EndUtc));
            var restoredWindows = previous.MissionWindows.Select(window => window.TaskScopeSource == "AUTO" &&
                currentWindows.TryGetValue((window.MissionExecutionId, window.StartUtc, window.EndUtc), out var current)
                ? window with { SourceFiles = current.SourceFiles } : window).ToArray();
            request = previous with { MissionWindows = restoredWindows, ObservationDay = request.ObservationDay,
                ObservationFiles = request.ObservationFiles };
        }
        var service = new AuditProductionService();
        var result = service.Analyze(analysis, route.Snapshot.SurveyLines, request, route.Snapshot.Fingerprint);
        return new(scope, route, analysis, input.Route, input.Date, batch, input.PinFlightContext,
            Guid.NewGuid().ToString("N"), hash, request, result, service);
    }

    public object IdentifyLegacyDesign(WebReviewStart input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            var selected = RequireFieldRoute(scope, input.Route);
            if (selected.Snapshot.SurveyLines.Count == 0) throw new InvalidDataException("原设计没有可识别的测线。");
            if (selected.Snapshot.SurveyLines.All(t => t.SurveyTaskStableId.Length > 0)) return new { route = input.Route };
            string prefix = Path.GetFileNameWithoutExtension(selected.Name) + "_测线身份";
            var identified = Routes(scope.Root, scope.Area).FirstOrDefault(row =>
                Path.GetFileNameWithoutExtension(row.Name).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                SameDatedDesign(scope, input.Route, RequireFieldRoute(scope, row.Id)));
            if (identified is not null) return new { route = identified.Id };
            string original = Path.Combine(scope.Root, selected.RelativePath);
            string copy = GlobalWorkspaceService.UniqueFile(Path.Combine(Path.GetDirectoryName(original)!,
                Path.GetFileNameWithoutExtension(original) + "_测线身份.json"));
            _projects.SaveIdentifiedLegacyCopy(original, copy);
            _artifacts.RegisterGeneratedFile(scope.Root, copy, "route_project");
            return new { route = Routes(scope.Root, scope.Area).Single(row => SameProject(row.Path, copy)).Id };
        }
    }

    public object SaveProcessingReview(WebReviewSave input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            var review = RequireProcessingReview(scope, input.Revision);
            var reviewer = input.Reviewer.Trim();
            if (input.Passes.Any(p => p.Status is "PASS" or "FAIL") && reviewer.Length == 0)
                throw new InvalidDataException("请填写核验人，再保存航段决定。");
            if (input.Reviewer.Length > 120 || input.Passes.GroupBy(p => p.Id).Any(group => group.Count() != 1) ||
                input.Passes.Any(p => p.Status is not ("PASS" or "FAIL" or "PENDING")) ||
                input.Assignments.Any(a => string.IsNullOrWhiteSpace(a.Reason)) ||
                input.Assignments.GroupBy(a => a.FlightLegId).Any(group => group.Count() != 1))
                throw new InvalidDataException("航段核验须使用唯一的实飞记录与有效状态，人工归属须填写依据。");

            var existingLegs = review.Result.Execution.Legs.Select(row => row.FlightLegId).ToHashSet();
            var knownTasks = review.Result.EffectiveTasks!.Select(row => row.SurveyTaskStableId).ToHashSet();
            if (input.Assignments.Any(a => !existingLegs.Contains(a.FlightLegId) || !knownTasks.Contains(a.SurveyTaskStableId)))
                throw new TieWebConflictException("人工归属不属于当前识别的航段与设计任务。");
            var req = review.Request with
            {
                RequirePassConfirmation = true, DefaultMatchedSelectionsApplied = true,
                ManualLegAssignments = input.Assignments,
                RecognitionVersion = AuditProductionService.RecognitionVersion(review.Request),
                IncludeUnconfirmedSamples = false, ManualIncludedFlightLegIds = []
            };
            var audit = review.Service.Analyze(review.Analysis, review.Route.Snapshot.SurveyLines, req,
                review.Route.Snapshot.Fingerprint, reuseRecognition: true);
            var knownPasses = audit.Execution.Passes.ToDictionary(row => row.PassId);
            if (input.Passes.Any(row => !knownPasses.ContainsKey(row.Id)) ||
                input.Anomalies.Any(row => !audit.ProductionAnomalies.Any(anomaly => anomaly.AnomalyId == row.AnomalyId)))
                throw new TieWebConflictException("航段归属或异常区间发生变化，请先保存归属，再复核新航段。");
            var decisions = input.Passes.Where(row => row.Status != "PENDING").ToArray();
            var oldConfirmations = req.QualityConfirmations.ToDictionary(row => row.PassId);
            req = req with
            {
                ConfirmedPassIds = decisions.Select(row => row.Id).ToArray(),
                QualityConfirmations = decisions.Select(row => oldConfirmations.TryGetValue(row.Id, out var old) &&
                    row.Status == old.QualityStatus ? old : new PassQualityConfirmation(row.Id, row.Status, reviewer)).ToArray(),
                ActualRepeatLegIds = input.Passes.Where(row => row.Repeat).Select(row => knownPasses[row.Id].FlightLegId).Distinct().ToArray(),
                AnomalyDecisions = input.Anomalies,
                ExportConfirmedSubset = decisions.Any(row => row.Status == "PASS")
            };
            audit = review.Service.Analyze(review.Analysis, review.Route.Snapshot.SurveyLines, req,
                review.Route.Snapshot.Fingerprint, reuseRecognition: true);
            string directory = ProcessingDirectory(scope);
            SegmentationReviewStore.Save(Path.Combine(directory, SegmentationReviewStore.AutomaticStateName), req);
            string hash = ReviewFileHash(directory);
            _managementStore.Write(Path.Combine(directory, "MagOps_网页核验位置.json"), new WebReviewLocation(review.RouteId, review.Date, hash, review.Batch));
            _processingReview = review with { Request = req, Result = audit, SavedHash = hash, Revision = Guid.NewGuid().ToString("N") };
            return PresentReview(_processingReview);
        }
    }

    public object ExportProcessing(WebProcessingExport input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            var review = RequireProcessingReview(scope, input.Revision);
            if (review.SavedHash.Length == 0 || !review.Result.Execution.Passes.Any(p => p.ReviewConfirmed &&
                p.QualityStatus == "PASS" && !p.IsQualityRepeat) ||
                review.Result.IsReviewDraft)
                throw new InvalidDataException("请保存通过的正式测线核验，并处理当前所选航段中待复核的异常，再生成处理用 CSV。");
            string? savedFile = SegmentationReviewStore.LatestPath(ProcessingDirectory(scope));
            if (savedFile is null || ProductionSnapshotService.RequestFingerprint(review.Request) !=
                ProductionSnapshotService.RequestFingerprint(SegmentationReviewStore.LoadFile(savedFile)))
                throw new InvalidDataException("当前核验的作业日或原始资料范围有更新，请先保存核验再导出。");
            var workspace = _workspaces.ReadWorkareaSpatialContext(scope.Root, scope.Area.Path);
            if (workspace.CentralMeridian is not { } meridian)
                throw new InvalidDataException("请先在坐标与空间确认当前工区的中央子午线。");
            var mode = input.T0 switch
            {
                "GLOBAL" => MagneticT0Mode.AutoGlobal,
                "UTC_DAY" => MagneticT0Mode.AutoByUtcDate,
                "FIXED" when input.FixedT0 is { } fixedT0 && double.IsFinite(fixedT0) => MagneticT0Mode.ManualFixed,
                _ => throw new InvalidDataException("请选择 T0 计算方式，固定值须为有效数字。")
            };
            var workflow = new FieldProductionWorkflow(review.Service, new DiurnalCorrectionExportService(), _artifacts,
                new ProcessingRunService(_managementStore, _workspaces, _artifacts));
            var result = workflow.Execute(new FieldProductionRequest(scope.Root, ProcessingDirectory(scope), review.Analysis,
                new DiurnalCorrectionOptions(DatumNt: 0, GemLinkTenthsCompatibility: true, MaxInterpolationGapSeconds: 999d,
                    RejectInterpolationAcrossLargeGap: true), new IgrfConfigurationService().LoadCurrent(),
                new MagneticPreLevelProcessingOptions(mode, input.FixedT0 ?? 0, meridian,
                    ProjectionCentralMeridianSource: workspace.CentralMeridianSource),
                review.Route.Snapshot.SurveyLines, new MagneticSurveyLineSegmentationOptions(Enabled: true),
                review.Route.RelativePath, review.Route.Snapshot.Fingerprint, review.Request,
                new GeneratedArtifactContext(workspace.ProjectId, scope.Area.WorkareaId)) { ReviewSession = review.Service });
            var exported = result.Export;
            var path = exported.ProcessingRecordCount > 0 ? exported.ProcessingCsvPath : "";
            string Relative(string file) => Path.GetRelativePath(scope.Root, file).Replace('\\', '/');
            WebProcessingProduct? product = path.Length == 0 ? null :
                new(Relative(path), GeneratedArtifactIdentity.Hash(path), review.Date, review.RouteId, review.Batch, review.Route.Sha256);
            if (product is not null)
                _managementStore.Write(Path.Combine(ProcessingDirectory(scope), "MagOps_网页处理成果.json"), product);
            return new { csv = path.Length == 0 ? null : Relative(path), exported.ProcessingRecordCount, exported.ProcessingOutputWarning,
                manifest = Relative(exported.ManifestPath), product };
        }
    }

    private ProcessingReview RequireProcessingReview(FieldScope scope, string revision)
    {
        if (_processingReview is not { } review || !SameScope(scope, review.Scope) || review.Revision != revision ||
            ReviewFileHash(ProcessingDirectory(scope)) != review.SavedHash)
            throw new TieWebConflictException("核验记录已变化，请重新识别后继续。");
        if (RequireFieldRoute(scope, review.RouteId).Sha256 != review.Route.Sha256 ||
            GetFieldScan(scope, false).Analysis.Fingerprint != review.Analysis.Fingerprint ||
            _workspaces.ReadWorkareaSpatialContext(scope.Root, scope.Area.Path).CentralMeridian != review.Request.ProjectCentralMeridian)
            throw new TieWebConflictException("设计、实飞资料或工区投影已变化，请重新识别后继续。");
        if (review.Date is { } date && (review.Pinned || review.Batch is not null))
        {
            var handoff = FieldProcessingHandoff(scope, date, review.Batch ?? "*");
            if (handoff.NeedsBatch || handoff.Flights.Count > 0 && handoff.Route is null ||
                handoff.Route is { } route && !SameDatedDesign(scope, route, review.Route))
                throw new TieWebConflictException("实飞所用设计已变化，请重新选择作业日及批次。");
            if (review.Batch is { } batch && !ObservationFiles(scope, RequireObservationFlight(scope, batch, date),
                    FieldMagDataService.SliceByProjectDate(review.Analysis, FieldDate(date)).UavSamples)
                .SequenceEqual(review.Request.ObservationFiles ?? [], StringComparer.OrdinalIgnoreCase))
                throw new TieWebConflictException("实飞批次关联的原始文件已变化，请重新识别。");
        }
        return review;
    }

    private static string[] ObservationFiles(FieldScope scope, FlightBatchRecord flight, IReadOnlyList<UavMagCanonicalSample> samples)
    {
        string? Resolve(string path)
        {
            try
            {
                return path.StartsWith("project:", StringComparison.OrdinalIgnoreCase) || path.StartsWith("absolute:", StringComparison.OrdinalIgnoreCase)
                    ? FieldDataImportService.ResolveCatalogPath(scope.Root, path) : Path.GetFullPath(Path.Combine(scope.Root, path));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
        }

        var linked = flight.RawArtifacts.Select(Resolve).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return samples.Select(row => row.SourceFile).Distinct(StringComparer.OrdinalIgnoreCase).Where(linked.Contains).ToArray();
    }

    private static string ReviewFileHash(string directory) => SegmentationReviewStore.LatestPath(directory) is { } file
        ? GeneratedArtifactIdentity.Hash(file) : "";

    private WebProcessingProduct? FindProcessingProduct(FieldScope scope, WebReviewLocation? location)
    {
        string directory = ProcessingDirectory(scope);
        var identity = new GeneratedArtifactContext(_workspaces.GetWorkspaceReadOnly(scope.Root).ProjectId, scope.Area.WorkareaId);
        string path = OasisSurveyInput.FindProcessingFile(directory, identity, "", CancellationToken.None);
        if (path.Length == 0) return null;
        string relative = Path.GetRelativePath(scope.Root, path).Replace('\\', '/');
        string sha = GeneratedArtifactIdentity.Hash(path);
        var registered = _managementStore.Read<WebProcessingProduct?>(Path.Combine(directory, "MagOps_网页处理成果.json"), null);
        if (registered is not null && registered.Csv == relative && registered.Sha256 == sha)
        {
            var route = Routes(scope.Root, scope.Area).SingleOrDefault(row => row.Id == registered.Route);
            return registered with { RouteCurrent = route is not null && GeneratedArtifactIdentity.Hash(route.Path) == registered.RouteSha256 };
        }
        if (location is not null && location.SavedHash == ReviewFileHash(directory))
            return new(relative, sha, location.Date, location.Route, location.Batch);
        return new(relative, sha, null, null, null);
    }

    private static object PresentReview(ProcessingReview review)
    {
        var tasks = review.Result.EffectiveTasks!;
        var confirmations = review.Request.QualityConfirmations.ToDictionary(row => row.PassId);
        var legs = review.Result.Execution.Legs;
        var selected = review.Result.SelectedSamples.Select(sample => (sample.SourceFile, sample.SourceRecord)).ToHashSet();
        static double[][] Points<T>(IReadOnlyList<T> source, Func<T, double[]> toPoint)
        {
            int stride = Math.Max(1, source.Count / 90);
            return source.Where((_, i) => i % stride == 0 || i == source.Count - 1).Select(toPoint).ToArray();
        }
        return new
        {
            review.RouteId, review.Date, review.Batch, review.Pinned, review.Revision, review.SavedHash, review.Result.Status,
            routeSha256 = review.Route.Sha256,
            review.Result.IsReviewDraft, selectedPoints = review.Result.SelectedSamples.Count,
            review.Result.BlockedReasons,
            tasks = tasks.Select(t => new
            {
                id = t.SurveyTaskStableId, label = t.LineName, t.MotherLineStableId,
                coords = new[] { new[] { t.Start.Longitude, t.Start.Latitude }, new[] { t.End.Longitude, t.End.Latitude } }
            }),
            windows = review.Request.MissionWindows.Select(m => new { id = m.MissionExecutionId, m.StartUtc, m.EndUtc }),
            passes = review.Result.Execution.Passes.Select(p => new
            {
                id = p.PassId, leg = p.FlightLegId, task = p.SurveyTaskStableId, p.PlannedCoverage, p.MedianCrossTrackM, p.P95CrossTrackM,
                p.ExecutionDirection, p.QualityStatus, p.IsQualityRepeat, p.ReviewConfirmed, samples = p.Samples.Count, p.EndUtc,
                confirmedBy = confirmations.GetValueOrDefault(p.PassId)?.ConfirmedBy
            }),
            legs = legs.Where(leg => leg.PointCount > 0).Select(l => new
            {
                id = l.FlightLegId, l.Classification, l.ReviewReason, l.PointCount,
                l.SurveyTaskStableId, l.StartUtc, l.EndUtc, l.CandidateTaskStableIds,
                coords = Points(l.Samples, s => [s.Longitude, s.Latitude])
            }),
            anomalies = review.Result.ProductionAnomalies.Select(a => new
            {
                a.AnomalyId, a.FlightLegId, a.ProductionDecision, a.Reason, count = a.Samples.Count,
                affectsSelection = a.Samples.Any(point => selected.Contains((point.SourceFile, point.SourceRecord)))
            }).OrderByDescending(row => row.affectsSelection),
            review.Request.ManualLegAssignments, review.Request.AnomalyDecisions
        };
    }
}
