using System.Globalization;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed partial class WebWorkspaceSession
{
    private static readonly HashSet<string> FieldFormats = new(
        [".csv", ".txt", ".tsv", ".dat", ".asc", ".xyz", ".log", ".stn"], StringComparer.OrdinalIgnoreCase);

    public object ImportField(WebFieldImport input, string? upload = null)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            var paths = new List<string>();
            foreach (string name in input.Paths)
            {
                string path = Path.GetFullPath(name.Trim().Trim('"'));
                if (Directory.Exists(path))
                {
                    if (SameProject(path, scope.Folder) || RouteProjectLocation.ContainsFile(path, scope.Folder))
                        throw new InvalidDataException("源目录不能包含当前工区的外业入库目录。");
                    paths.AddRange(_fieldIntake.DiscoverSourceFiles(path, input.Recursive).Where(file => FieldFormats.Contains(Path.GetExtension(file))));
                }
                else if (File.Exists(path) && FieldFormats.Contains(Path.GetExtension(path)))
                    paths.Add(path);
                else throw new InvalidDataException("请选择实际存在的外业记录文件或目录。");
            }
            var batch = _fieldIntake.ImportFiles(scope.Root, scope.Area.Path, scope.Folder, paths,
                upload is null ? null : path => "浏览器上传/" + Path.GetFileName(path));
            var scan = GetFieldScan(scope, false);
            return new
            {
                batch.BatchId, batch.ImportedCount, batch.DuplicateCount,
                items = batch.Items.Select(row => new { name = Path.GetFileName(row.SourcePath), row.Sha256, row.Imported, row.Duplicate, row.Message }),
                analysis = SummarizeField(scan)
            };
        }
    }

    public object ScanField(WebFieldAnalysis input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            return SummarizeField(GetFieldScan(scope, input.Full));
        }
    }

    public object SaveFieldProgress(WebFieldAnalysis input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            var date = FieldDate(input.Date);
            if (input.DailySorties is < 1 or > 100 || input.Relocations is < 0 or > 20)
                throw new InvalidDataException("日计划架次须为 1–100，转场次数须为 0–20。");
            var selected = RequireFieldRoute(scope, input.Route ?? "");
            if (selected.Snapshot.IsPartialWorkspace)
                throw new InvalidDataException("请选择完整工区的设计航线后再保存每日进度。");
            string day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string directory = ProcessingDirectory(scope);
            string routeId = input.Route!;
            string? batch = null;
            var location = _managementStore.Read<WebReviewLocation?>(Path.Combine(directory, "MagOps_网页核验位置.json"), null);
            if (location is not null && location.Date == day && location.SavedHash == ReviewFileHash(directory) &&
                Routes(scope.Root, scope.Area).Any(row => row.Id == location.Route))
            {
                var savedRoute = RequireFieldRoute(scope, location.Route);
                if (SameDatedDesign(scope, routeId, savedRoute))
                {
                    selected = savedRoute;
                    routeId = location.Route;
                    batch = location.Batch;
                }
            }
            var scan = GetFieldScan(scope, input.Full);
            var review = BuildProcessingReview(scope, new(input.Context, routeId, day, batch), permitUnmatched: true, observations: scan.Analysis);
            var dayReview = batch is null ? review :
                BuildProcessingReview(scope, new(input.Context, routeId, day), permitUnmatched: true, observations: scan.Analysis);
            var recognized = TaskTrackCoverageService.Summarize(selected.Snapshot.SurveyLines,
                dayReview.Result.Execution.Passes.Where(pass => !pass.IsQualityRepeat).ToArray());
            var approved = review.Result.Execution.Passes.Where(pass => pass.ReviewConfirmed &&
                pass.QualityStatus == "PASS" && !pass.IsQualityRepeat).ToArray();
            var workers = Fieldwork();
            var settings = workers.GetFieldOperationsSettings(scope.Root, scope.Area.Path)
                ?? new FieldOperationsSettingsRecord { WorkareaPath = scope.Area.Path };
            var analysis = scan.Analysis;
            if (settings.SpatialScreening is { } screening)
                analysis = WorkareaSpatialService.Apply(analysis, new WorkareaSpatialService().Screen(analysis,
                    screening with { RouteFingerprint = selected.Snapshot.Fingerprint }));
            var daily = FieldMagDataService.SliceByProjectDate(analysis, date);
            if (daily.UavSamples.Count == 0)
                throw new InvalidDataException("所选作业日没有可用于进度核对的 UAV 数据。");
            var areas = _workspaces.GetWorkareas(scope.Root);
            var history = workers.ListFieldDailyProgress(scope.Root).Where(row =>
                WorkareaIdentityResolver.Resolve(areas, row.Workarea).Workarea?.WorkareaId == scope.Area.WorkareaId);
            var evaluated = _fieldProgress.Analyze(Path.Combine(scope.Root, scope.Area.Path), date, selected.Snapshot, history,
                input.DailySorties, input.Relocations, preparedData: daily, reviewedPasses: approved);
            var record = _fieldProgress.ToRecord(evaluated, scope.Area.DisplayName, input.DailySorties, input.Relocations);
            int lines = recognized.Count(row => row.Ratio > 0);
            double recognizedKm = recognized.Sum(row => row.LengthM * row.Ratio) / 1000d;
            record.RecognitionEvidence = new(lines == 0 ? "PENDING_RECOGNITION" : approved.Length == 0 ? "PENDING_REVIEW" : "REVIEWED",
                lines, recognizedKm, evaluated.TodayCompletedSurveyLineTaskIds.Count, evaluated.TodayCompletedSurveyLineKm, selected.Sha256, batch);
            record.ProgressSummary = lines == 0
                ? $"设计测线 {evaluated.PlannedSurveyLineKm:F2} km；待识别，尚无可用于进度的实飞测线匹配。"
                : $"已识别覆盖 {recognizedKm:F2} km（{lines} 条测线）；" +
                    (approved.Length == 0 ? "待人工核验。" :
                        $"当日已核定完成 {record.RecognitionEvidence.ConfirmedKm:F2} km（{record.RecognitionEvidence.ConfirmedLines} 条），累计 {record.CompletedSurveyLineKm:F2} / {record.PlannedSurveyLineKm:F2} km。");
            record.FieldDataFolder = analysis.SourceDirectory;
            record.FieldDataFingerprint = daily.Fingerprint;
            record.UavCanonicalSampleCount = daily.UavSamples.Count;
            record.BaseCanonicalSampleCount = daily.BaseSamples.Count;
            record.FieldDataQualityIssueCount = daily.QualityIssues.Count;
            record.GemLinkUtcDates = daily.GemLinkJobs.Select(job => job.UtcDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
            var dji = new DjiPilotFlightRecordService(_managementStore).BuildDailySummary(scope.Root, scope.Area.Path, date, daily);
            DjiPilotFlightRecordService.ApplyDailySummary(record, dji);
            settings.ExpectedDailySorties = input.DailySorties;
            settings.AcceptedRelocations = input.Relocations;
            workers.SaveFieldOperationsSettings(scope.Root, settings);
            record = workers.SaveFieldDailyProgress(scope.Root, record);
            return new { record, evaluated.SortieProgress, evaluated.SurveyLineProgress };
        }
    }

    public object ExportField(WebFieldAnalysis input, bool briefing = false)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            string suffix = DateTimeOffset.Now.ToString("yyyyMMdd_HHmmssfff", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N")[..8];
            string operation = briefing ? "field_daily_progress" : "field_data_integration";
            string parent = _layout.ResolveOperationDirectory(scope.Root, operation, scope.Area.Path);
            string output = Path.Combine(parent, (briefing ? "外业简报_" : "磁测整合_") + suffix);
            IEnumerable<string> files;
            string manifest;
            if (briefing)
            {
                string day = FieldDate(input.Date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var record = Fieldwork().ListFieldDailyProgress(scope.Root).FirstOrDefault(row =>
                    row.Workarea == scope.Area.DisplayName && row.Date == day)
                    ?? throw new InvalidDataException("请先保存所选日期的外业任务进度。");
                manifest = FieldworkDocumentExportService.WriteDailyProgress(Path.Combine(output, "外业进度简报.md"), record);
                files = [manifest];
            }
            else
            {
                var scan = GetFieldScan(scope, input.Full);
                var analysis = scan.Analysis;
                if (analysis.UavSamples.Count == 0 && analysis.BaseSamples.Count == 0)
                    throw new InvalidDataException("当前工区没有可导出的规范外业记录。");
                var result = _fieldData.WriteIntegratedCanonicalOutputs(output, analysis,
                    new GeneratedArtifactContext(_workspaces.GetWorkspaceReadOnly(scope.Root).ProjectId, scope.Area.WorkareaId));
                manifest = result.ManifestPath;
                files = result.Files;
            }
            string Relative(string path) => Path.GetRelativePath(scope.Root, path).Replace('\\', '/');
            foreach (string file in files)
                _artifacts.RegisterGeneratedFile(scope.Root, file, operation);
            return new { manifest = Relative(manifest), files = files.Select(Relative).ToArray() };
        }
    }

    private FieldScan GetFieldScan(FieldScope scope, bool full)
    {
        if (!Directory.Exists(scope.Folder))
            throw new DirectoryNotFoundException("当前工区还没有外业数据目录，请先入库文件。");
        string cache = FieldMagDataService.ResolveIncrementalCacheDirectory(scope.Root, scope.Folder);
        var result = _fieldData.AnalyzeFolderIncremental(scope.Folder, cache, full);
        var consistency = _fieldIntake.EnrichFromAnalysis(scope.Root, result.Analysis, fullyParsed: result.Statistics.ReusedFiles == 0);
        if (consistency.RequiresFullReparse && result.Statistics.ReusedFiles > 0)
        {
            result = _fieldData.AnalyzeFolderIncremental(scope.Folder, cache, forceFullScan: true);
            consistency = _fieldIntake.EnrichFromAnalysis(scope.Root, result.Analysis, fullyParsed: true);
        }
        var analysis = WorkareaSpatialService.WithTimeZone(result.Analysis, scope.Zone.Id);
        var coverage = FieldMagCoverageService.Analyze(analysis);
        _fieldScan = new(scope, analysis, consistency, result.Statistics, coverage);
        return _fieldScan;
    }

    private static object SummarizeField(FieldScan scan)
    {
        var data = scan.Analysis;
        var cover = scan.Coverage.ToDictionary(day => day.BeijingDate.Date);
        return new
        {
            data.Fingerprint, uav = data.UavSamples.Count, gsm = data.BaseSamples.Count, issues = data.QualityIssues.Take(120).ToArray(),
            issueCount = data.QualityIssues.Count, scan.Statistics, scan.Consistency.CheckedFiles, consistencyIssues = scan.Consistency.Issues,
            dates = FieldMagDataService.BuildProjectDateSummaries(data).Select(day =>
            {
                cover.TryGetValue(day.BeijingDate.Date, out var dayCoverage);
                return new
                {
                    date = day.BeijingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), day.HasFlightData,
                    day.UavRecordCount, day.BaseRecordCount,
                    coverage = dayCoverage is null ? null : new
                    {
                        dayCoverage.Status, dayCoverage.CoveragePercent, dayCoverage.UavEligibleRecords, dayCoverage.UncoveredUavRecords,
                        dayCoverage.AcceptedBaseRecords, dayCoverage.RejectedBaseRecords, dayCoverage.FirstUncoveredUtc,
                        dayCoverage.LastUncoveredUtc, dayCoverage.LargestUncoveredSpanSeconds, dayCoverage.Reasons
                    }
                };
            }).ToArray()
        };
    }
}
