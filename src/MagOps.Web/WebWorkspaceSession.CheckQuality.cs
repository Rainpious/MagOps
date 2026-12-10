using System.Globalization;
using System.Text.Json;
using MagOps.Core.Coordinates;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;
using MagOps.Reporting;

internal sealed record WebCheckInput(string Context, string? Revision, string? Csv, string? CheckCsv = null);
internal sealed record WebCheckCalculation(string Context, string Source, string Mode, string[] Originals, string[] Checks,
    double MatchToleranceM = 5, bool Export = false);

internal sealed partial class WebWorkspaceSession
{
    private sealed record CheckSeries(string Id, string Name, string Pass, string Task, bool Repeat, CheckLinePoint[][] Runs,
        string Role = "");
    private sealed record CheckSource(FieldScope Scope, string Id, string Channel, string Sha256, string[] Files,
        string[] FileHashes, string? ReviewRevision, CheckSeries[] Series);
    private sealed record CheckPair(string Original, string Check, int Count, double? RepeatLengthM, double? RmsNt,
        double? PrecisionNt, IReadOnlyList<CheckLineObservation> Points);
    private CheckSource? _checkSource;

    public object LoadCheckQuality(WebCheckInput input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            var series = new List<CheckSeries>();
            string channel, fingerprint;
            string[] files, hashes = [];
            string? revision = null;
            if (!string.IsNullOrWhiteSpace(input.Csv))
            {
                files = string.IsNullOrWhiteSpace(input.CheckCsv) ? [RequireCheckCsv(scope, input.Csv)] :
                    [RequireCheckCsv(scope, input.Csv), RequireCheckCsv(scope, input.CheckCsv)];
                if (files.Length == 2 && SameProject(files[0], files[1]))
                    throw new InvalidDataException("文件包含两类实测线时，使用一个 CSV 即可。");
                var workspace = _workspaces.GetWorkspaceReadOnly(scope.Root);
                var context = new GeneratedArtifactContext(workspace.ProjectId, scope.Area.WorkareaId);
                hashes = files.Select(GeneratedArtifactIdentity.Hash).ToArray();
                var surveys = files.Select(file => OasisSurveyInput.ReadCheckLines(file, context)).ToArray();
                if (!files.Select(GeneratedArtifactIdentity.Hash).SequenceEqual(hashes))
                    throw new TieWebConflictException("测线资料已变化，请重新加载。");
                if (surveys.Any(survey => survey.Meridian != surveys[0].Meridian || survey.IsLevelled != surveys[0].IsLevelled))
                    throw new InvalidDataException("原测与检查 CSV 须使用相同的投影及磁通道。");
                channel = surveys[0].IsLevelled ? "dT" : "dTgz";
                fingerprint = hashes.Length == 1 ? hashes[0] : WorkareaSpatialService.Hash(string.Join("|", hashes));
                for (int i = 0; i < surveys.Length; i++)
                {
                    string role = surveys.Length == 1 ? "" : i == 0 ? "ORIGINAL" : "CHECK";
                    foreach (var group in surveys[i].Lines.GroupBy(l => (l.Name, l.Pass, l.TaskId)))
                        series.Add(new($"csv-{series.Count + 1}", group.Key.Name, group.Key.Pass, group.Key.TaskId, false,
                            group.SelectMany(l => SplitCheckRuns(l.Points.Select(p => new CheckLinePoint(p.X, p.Y, p.Field)))).ToArray(), role));
                }
            }
            else
            {
                var review = RequireProcessingReview(scope, input.Revision ?? "");
                if (review.SavedHash.Length == 0) throw new InvalidDataException("请先保存分线核验，再使用已核验的实飞 Pass。");
                var cases = review.Result.Execution.Passes.Where(p => p.ReviewConfirmed && p.QualityStatus == "PASS").ToArray();
                var tasks = review.Result.EffectiveTasks!.ToDictionary(t => t.SurveyTaskStableId);
                var samples = review.Analysis.UavSamples.ToDictionary(p => (p.SourceFile, p.SourceRecord));
                var excluded = review.Result.ProductionAnomalies.Where(a => a.ProductionDecision is "AUTO_EXCLUDE" or "USER_EXCLUDE")
                    .SelectMany(a => a.Samples).Select(p => (p.SourceFile, p.SourceRecord)).ToHashSet();
                excluded.ExceptWith(review.Result.ProductionAnomalies.Where(a => a.ProductionDecision == "USER_RESTORE")
                    .SelectMany(a => a.Samples).Select(p => (p.SourceFile, p.SourceRecord)));
                var meridian = review.Request.ProjectCentralMeridian ?? throw new InvalidDataException("请确认工区中央子午线。");
                var projection = new ProjectionParameters(CentralMeridian: meridian);
                foreach (var pass in cases)
                {
                    var task = tasks[pass.SurveyTaskStableId];
                    var runs = new List<CheckLinePoint[]>();
                    var run = new List<CheckLinePoint>();
                    UavMagCanonicalSample? prior = null;
                    void Finish()
                    {
                        if (run.Count >= 2) runs.AddRange(SplitCheckRuns(run));
                        run.Clear();
                    }
                    foreach (var reference in pass.Samples)
                    {
                        var key = (reference.SourceFile, reference.SourceRecord);
                        if (excluded.Contains(key) || !samples.TryGetValue(key, out var sample) ||
                            sample.Longitude is not { } lon || sample.Latitude is not { } lat ||
                            !WorkareaSpatialService.ValidCoordinate(lon, lat) || sample.MagneticFieldNt is not { } value ||
                            !double.IsFinite(value) || sample.SensorStatus.Equals("F", StringComparison.OrdinalIgnoreCase))
                        {
                            Finish();
                            prior = null;
                            continue;
                        }
                        if (prior is not null && (prior.SourceFile != sample.SourceFile ||
                            sample.SourceRecord != prior.SourceRecord + 1 ||
                            (sample.TimestampUtc - prior.TimestampUtc).TotalSeconds is <= 0 or > 2)) Finish();
                        var (x, y) = CoordinateProjectionService.Forward(lon, lat, projection);
                        run.Add(new(x, y, value));
                        prior = sample;
                    }
                    Finish();
                    series.Add(new(pass.PassId, task.LineName, pass.PassId, task.MotherLineStableId.Length > 0
                        ? task.MotherLineStableId : pass.SurveyTaskStableId, pass.IsQualityRepeat, runs.ToArray()));
                }
                channel = "RawMagNt";
                fingerprint = review.Result.ProductionSnapshotFingerprint;
                revision = review.Revision;
                files = cases.SelectMany(p => p.SourceFiles).Append(Path.Combine(scope.Root, review.Route.RelativePath)).Distinct().ToArray();
            }
            series.RemoveAll(row => row.Runs.Length == 0);
            _checkSource = new(scope, Guid.NewGuid().ToString("N"), channel, fingerprint, files, hashes, revision, series.ToArray());
            return new
            {
                source = _checkSource.Id, channel,
                series = series.Select(row => new { row.Id, row.Name, row.Pass, row.Task, row.Repeat, row.Role, points = row.Runs.Sum(run => run.Length) })
            };
        }
    }

    public object CalculateCheckQuality(WebCheckCalculation input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            if (_checkSource is not { } source || source.Id != input.Source || !SameScope(scope, source.Scope))
                throw new TieWebConflictException("请选择当前工区的检查线数据，再进行验算。");
            if (source.ReviewRevision is { } revision) RequireProcessingReview(scope, revision);
            else if (!source.Files.Select(GeneratedArtifactIdentity.Hash).SequenceEqual(source.FileHashes))
                throw new TieWebConflictException("检查线成果已更新，请重新加载。");
            if (input.Mode is not ("REPEAT" or "TIE") || !double.IsFinite(input.MatchToleranceM) || input.MatchToleranceM is <= 0 or > 1000)
                throw new InvalidDataException("请选择重复线或联络线，匹配容差须大于 0 且不超过 1000 m。");
            var series = source.Series.ToDictionary(row => row.Id);
            var originals = input.Originals.Distinct().Select(Find).ToArray();
            var checks = input.Checks.Distinct().Select(Find).ToArray();
            if (originals.Length == 0 || checks.Length == 0 || (long)originals.Length * checks.Length > 400 ||
                originals.Select(row => row.Id).Intersect(checks.Select(row => row.Id)).Any() ||
                originals.Any(row => row.Role == "CHECK") || checks.Any(row => row.Role == "ORIGINAL"))
                throw new InvalidDataException("请选择相互独立的原测与检查航段，每次最多核对 400 对。");
            if (source.ReviewRevision is not null && (originals.Any(row => row.Repeat) ||
                input.Mode == "REPEAT" && checks.Any(row => !row.Repeat)))
                throw new InvalidDataException("原测与实际复飞须先在分线页分别登记。");
            bool SameRepeatLine(CheckSeries main, CheckSeries check) => source.ReviewRevision is not null
                ? main.Task == check.Task : originals.Length == 1 || main.Name == check.Name;
            if (input.Mode == "REPEAT" && checks.Any(check => originals.Count(main => SameRepeatLine(main, check)) != 1))
                throw new InvalidDataException("重复线须为每个检查 Pass 选定一条同母线的原测 Pass。");
            var pairs = new List<CheckPair>();
            foreach (var main in originals)
            foreach (var check in checks)
            {
                if (input.Mode == "REPEAT" && !SameRepeatLine(main, check))
                    continue;
                var accuracy = input.Mode == "REPEAT"
                    ? CheckLineAccuracyService.Repeat(main.Runs, check.Runs, input.MatchToleranceM)
                    : CheckLineAccuracyService.Tie(main.Runs, check.Runs);
                pairs.Add(new($"{main.Name} · {main.Pass}", $"{check.Name} · {check.Pass}", accuracy.Observations.Count,
                    accuracy.MatchedLengthM, accuracy.RmsDifferenceNt, accuracy.PrecisionNt, accuracy.Observations));
            }
            int matched = pairs.Sum(row => row.Count);
            double? rms = matched == 0 ? null : Math.Sqrt(pairs.SelectMany(row => row.Points).Average(p => p.DifferenceNt * p.DifferenceNt));
            var result = new
            {
                input.Mode, source.Channel, sourceFingerprint = source.Sha256, sourceFiles = source.Files, sourceFileHashes = source.FileHashes,
                input.MatchToleranceM, count = matched, rmsDifferenceNt = rms, precisionNt = rms / Math.Sqrt(2),
                qualityStatus = matched == 0 ? "NO_MATCH" : "REFERENCE",
                method = input.Mode == "REPEAT" ? "沿原测轴线同位置插值，按容差筛选，仅在实测连续段内配对。"
                    : "在两条实测轨迹的交点分别作线性插值，设计交点只用于几何布设。",
                pairs = pairs.Select(row => new { row.Original, row.Check, row.Count, row.RepeatLengthM, row.RmsNt, row.PrecisionNt }).ToArray()
            };
            string[] output = [];
            if (input.Export)
            {
                string parent = Path.Combine(ProcessingDirectory(scope), "检查线精度验算");
                string folder = Path.Combine(parent, $"验算_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}");
                var files = AtomicDirectoryBundle.Execute(folder, stage =>
                {
                    string summary = Path.Combine(stage, "检查线精度结果.json");
                    string details = Path.Combine(stage, "检查线配对点.csv");
                    _managementStore.Write(summary, result);
                    using (var writer = new StreamWriter(details, false, new System.Text.UTF8Encoding(true)))
                    {
                        writer.WriteLine("原测,检查,X(m),Y(m),原测磁值(nT),检查磁值(nT),差值(nT)");
                        foreach (var row in pairs)
                        foreach (var p in row.Points)
                            writer.WriteLine($"{Csv(row.Original)},{Csv(row.Check)},{Number(p.X)},{Number(p.Y)},{Number(p.OriginalNt)},{Number(p.CheckNt)},{Number(p.DifferenceNt)}");
                    }
                    var identity = new GeneratedArtifactContext(_workspaces.GetWorkspaceReadOnly(scope.Root).ProjectId, scope.Area.WorkareaId);
                    foreach (string path in new[] { summary, details })
                        GeneratedArtifactIdentity.Write(path, "quality_report", "check_line_accuracy", source.Sha256, source.Files,
                            qualityStatus: result.qualityStatus, context: identity);
                    return new[] { Path.GetFileName(summary), Path.GetFileName(details) };
                }, (stage, names) =>
                {
                    if (names.Any(name => GeneratedArtifactIdentity.Inspect(Path.Combine(stage, name)).Status != "VERIFIED"))
                        throw new IOException("验算成果校验失败。");
                });
                output = files.Select(name => Path.Combine(folder, name)).Select(path =>
                {
                    _artifacts.RegisterGeneratedFile(scope.Root, path, "check_line_accuracy");
                    return Path.GetRelativePath(scope.Root, path).Replace('\\', '/');
                }).ToArray();
            }
            return new { result, output };

            CheckSeries Find(string id) => series.TryGetValue(id, out var row) ? row :
                throw new TieWebConflictException("所选实测航段不属于本次计算。");
        }
    }

    private static string RequireCheckCsv(FieldScope scope, string input)
    {
        string file = ResolveArchivePath(scope.Root, input.Trim().Trim('"'));
        if (!RouteProjectLocation.ContainsFile(Path.Combine(scope.Root, scope.Area.Path), file) ||
            !OasisSurveyInput.IsSurveyFile(file) || !File.Exists(file))
            throw new InvalidDataException("请选择当前工区内的实测成果 CSV。");
        return file;
    }

    private static IEnumerable<CheckLinePoint[]> SplitCheckRuns(IEnumerable<CheckLinePoint> source)
    {
        var run = new List<CheckLinePoint>();
        foreach (var point in source)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Field))
            {
                if (run.Count >= 2) yield return run.ToArray();
                run.Clear();
                continue;
            }
            if (run.Count > 0 && (Math.Abs(run[^1].X - point.X) > 50 || Math.Abs(run[^1].Y - point.Y) > 50))
            {
                if (run.Count >= 2) yield return run.ToArray();
                run.Clear();
            }
            run.Add(point);
        }
        if (run.Count >= 2) yield return run.ToArray();
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    private static string Number(double value) => value.ToString("G17", CultureInfo.InvariantCulture);
}
