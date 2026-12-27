using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Core.Geomagnetics;
using MagOps.Core.Diurnal;
using System.IO.Compression;

internal static class ProductionAnomalyChecks
{
    public static void Run()
    {
        var t = DateTimeOffset.Parse("2026-10-12T00:00:00Z");
        FlightLegSample P(int i, double x, double h) => new("uav.txt", i, t.AddSeconds(i), x, 0, h);
        var frozen = Enumerable.Range(0, 7).Select(i => P(i, 100, 911.2))
            .Append(P(7, 100, 1147.8)).ToArray();
        var leg = new FlightLeg("leg", "mission", t, frozen[^1].TimestampUtc, "SURVEY", "task", frozen.Length, "") { Samples = frozen };
        var found = ProductionAnomalyDetector.Detect([leg]);
        Check(found.Count == 1 && found[0].ProductionDecision == "AUTO_EXCLUDE" && found[0].Samples.Count == 8,
            "frozen coordinates with a height jump produce one confirmed production exclusion");

        var movingHeight = Enumerable.Range(0, 8).Select(i => P(i, 100, 900 + i * 2d)).ToArray();
        var climb = leg with { Samples = movingHeight, EndUtc = movingHeight[^1].TimestampUtc };
        Check(ProductionAnomalyDetector.Detect([climb]).Single().Kind == "STATIONARY_VERTICAL",
            "smooth vertical movement at a stationary coordinate is identified separately");

        var uncertain = Enumerable.Range(0, 7).Select(i => P(i, 100, 900 + (i % 2))).ToArray();
        var review = leg with { Samples = uncertain, EndUtc = uncertain[^1].TimestampUtc };
        Check(ProductionAnomalyDetector.Detect([review]).Single().ProductionDecision == "KEEP_PENDING_REVIEW",
            "stationary evidence without reliable recovery remains pending review");
        var gap = leg with { Samples = frozen.Select((p, i) => p with { TimestampUtc = t.AddSeconds(i * 2) }).ToArray() };
        Check(ProductionAnomalyDetector.Detect([gap]).Count == 0, "time gaps cannot be stitched into stationary duration");
        var splitSources = leg with { Samples = frozen.Select((p, i) => p with { SourceFile = i < 4 ? "a" : "b" }).ToArray() };
        Check(ProductionAnomalyDetector.Detect([splitSources]).Count == 0, "short observations from different sources cannot form a stationary cluster");
        var sameTime = leg with { Samples = frozen.Select(p => p with { TimestampUtc = t }).ToArray() };
        Check(ProductionAnomalyDetector.Detect([sameTime]).Count == 0, "duplicate UTC records do not establish duration");
        var terrain = leg with { Samples = Enumerable.Range(0, 50).Select(i => P(i, i * 8 / 111320d, 900 + i)).ToArray() };
        Check(ProductionAnomalyDetector.Detect([terrain]).Count == 0, "terrain following at survey speed is not stationary vertical motion");
        var crossing = leg with { Samples = Enumerable.Range(0, 50).Select(i => P(i, Math.Sin(i) * 20 / 111320d, 900)).ToArray() };
        Check(ProductionAnomalyDetector.Detect([crossing]).Count == 0, "returning to a coordinate is not a stationary cluster");
        Integration(t);
    }

    private static void Integration(DateTimeOffset t)
    {
        const double metre = 1 / 111320d;
        var rows = Enumerable.Range(0, 70).Select(i => new UavMagCanonicalSample(t.AddSeconds(i),
            (i <= 20 ? i * 8 : i <= 29 ? 160 : 160 + (i - 29) * 8) * metre, 0,
            i < 29 ? 911.2 : 1147.8, null, 50000 + i, null, "A", 12, "T", "production-uav", i, [])).ToArray();
        var analysis = new FieldMagFolderAnalysis { Fingerprint = "p0-production", UavSamples = rows,
            BaseSamples = Enumerable.Range(0, 70).Select(i => new Gsm19TCanonicalSample(t.AddSeconds(i), 49900, null, "base", i, [])).ToArray() };
        var task = new PlannedSurveyLineTask(1, 1, "L1", "L1", "L1", new(0, 0), new(480 * metre, 0), 480)
        {
            SurveyTaskStableId = "p0-task", PartitionCode = "P01", MotherLineTaskId = "legacy-L1",
            MotherLineStableId = "mother-L1", SurveyLineStableId = "line-L1",
            ExecutionSegmentId = "L1.S1", ExecutionSegmentStableId = "segment-L1-1"
        };
        var request = new AuditProductionRequest(analysis.Fingerprint,
            [new("mission", "", t, t.AddSeconds(69), "flight") { SurveyTaskStableIds = [task.SurveyTaskStableId] }], [], [], true)
            { RouteFingerprint = "route", RecognitionVersion = WholeLegMatcherService.AlgorithmVersion };
        var service = new AuditProductionService();
        var first = service.Analyze(analysis, [task], request, "route");
        request = request with { ManualIncludedFlightLegIds = first.Execution.Legs.Select(l => l.FlightLegId).ToArray() };
        var audit = service.Analyze(analysis, [task], request, "route");
        var confirmed = audit.ProductionAnomalies.Single(a => a.Kind == "POSITION_FREEZE_HEIGHT_JUMP");
        var chosen = audit.SelectedSamples.Select(s => s.SourceRecord).ToHashSet();
        Check(!confirmed.Samples.Any(s => chosen.Contains(s.SourceRecord)) && chosen.Contains(19) && chosen.Contains(30),
            "manual whole-leg inclusion subtracts frozen/jump points and retains normal before/after data");
        Check(audit.Execution.Passes.Count == first.Execution.Passes.Count, "anomaly exclusion preserves line identity");
        var restoredRequest = request with { AnomalyDecisions = [new(confirmed.AnomalyId, "RESTORE", "reviewed normal data")] };
        var restored = service.Analyze(analysis, [task], restoredRequest, "route");
        Check(confirmed.Samples.All(s => restored.SelectedSamples.Any(p => p.SourceRecord == s.SourceRecord)),
            "explicit abnormal-point restoration wins over automatic exclusion");
        Check(restored.ProductionSnapshotFingerprint != audit.ProductionSnapshotFingerprint, "restoration changes production snapshot");
        var empty = service.Analyze(analysis, [task], restoredRequest with { ManualIncludedFlightLegIds = [], RequirePassConfirmation = true }, "route");
        Check(empty.SelectedSamples.Count == 0, "restoring an anomaly never includes a left-side leg");
        var blanket = service.Analyze(analysis, [task], request with
        {
            ManualIncludedFlightLegIds = [], RequirePassConfirmation = true, IncludeUnconfirmedSamples = true
        }, "route");
        Check(blanket.ProductionAnomalies.Sum(a => a.ExcludedSelectedPoints) == confirmed.Samples.Count &&
            blanket.SelectedSamples.Count == rows.Length - confirmed.Samples.Count,
            "blanket draft selection reports all actually excluded anomaly rows");
        var changedVersion = service.Analyze(analysis, [task], restoredRequest with
        {
            ManualIncludedFlightLegIds = [], QualityConfirmations = [], Overrides = [], ConfirmedPassIds = [],
            RecognitionVersion = "obsolete-version", IncludeUnconfirmedSamples = true
        }, "route");
        Check(changedVersion.BlockedReasons.Any(r => r.StartsWith("RECOGNITION_VERSION_CHANGED:")) &&
            changedVersion.ProductionAnomalies.All(a => a.ProductionDecision != "USER_RESTORE"),
            "anomaly-only decisions cannot migrate silently across recognition versions");

        string root = Path.Combine(Path.GetTempPath(), "MagOps-p0-" + Guid.NewGuid().ToString("N"));
        try
        {
            string target = Path.Combine(root, "output");
            SegmentationReviewStore.Save(Path.Combine(target, SegmentationReviewStore.SavedInputName), request);
            var reload = SegmentationReviewStore.LoadLatest(target, null)!;
            Check(service.Analyze(analysis, [task], reload, "route").SelectedSamples.Count == audit.SelectedSamples.Count,
                "saved review replays the same anomaly-filtered selection");
            var exporter = new DiurnalCorrectionExportService();
            var models = IgrfDatParser.Load(Path.Combine(AppContext.BaseDirectory, "config", "geomagnetics", "igrf.dat"));
            // Hold line assignment fixed while varying only the clock in the exported records.
            var midnight = new DateTimeOffset(2026,9,26,0,0,0,TimeSpan.Zero);
            var timedRows = rows.Select((s,i) => s with
            {
                TimestampUtc = midnight.AddSeconds(i - 4 + (i >= 7 ? 7 : 0) + (i >= 11 ? 8 : 0))
            }).ToArray();
            var timedAnalysis = new FieldMagFolderAnalysis
            {
                UavSamples = timedRows,
                BaseSamples = timedRows.Select((s,i) => new Gsm19TCanonicalSample(s.TimestampUtc,49900,null,"clock-base",i,[])).ToArray()
            };
            var timedCorrections = exporter.Correct(timedAnalysis,new DiurnalCorrectionOptions()).Samples
                .ToDictionary(x => x.RoverSourceFile+"\u001f"+x.RoverSourceRow);
            var timeTrace = new Dictionary<int,MagneticSegmentAssignment>();
            var fixedLines = MagneticSurveyLineSegmentationService.FromAudit(rows,[task],audit);
            MagneticPreLevelProcessingService.WriteProcessingCsv(Path.Combine(root,"clock.csv"),timedRows,timedCorrections,
                models,segmentation:fixedLines,recordExported:(s,a) => timeTrace.Add(s.SourceRecord,a!.Value));
            Check(timeTrace[4].ValidInterval == timeTrace[3].ValidInterval && timeTrace[4].GapEvent == "",
                "consecutive one-second UTC midnight crossing stays in one interval");
            Check(timeTrace[7].ValidInterval == timeTrace[6].ValidInterval && timeTrace[7].GapEvent == "",
                "eight-second boundary retained by current export policy");
            Check(timeTrace[11].GapEvent == "TIME_GAP" && timeTrace[11].GapSeconds == 9 &&
                timeTrace[11].ValidInterval != timeTrace[10].ValidInterval && timeTrace[11].LinePass == timeTrace[10].LinePass,
                "nine-second clock jump splits numerical interval without creating a new flight pass");
            var result = exporter.WriteNativeCorrection(target, analysis, new DiurnalCorrectionOptions(), models,
                surveyLines: [task], surveyLineFingerprint: "route", auditRequest: request);
            Check(result.PreLevel.HeightExcursions.Count == 0, "no short excursion across an excluded interval");
            var splitClock = new FieldMagFolderAnalysis
            {
                Fingerprint = "midnight-qc",
                UavSamples = timedRows,
                BaseSamples = [
                    new Gsm19TCanonicalSample(midnight.AddSeconds(-4),49900,null,"pre",1,[]) {SessionStableId="one"},
                    new Gsm19TCanonicalSample(midnight.AddSeconds(-1),49900,null,"pre",2,["LOW_SQ"]) {SessionStableId="one"},
                    new Gsm19TCanonicalSample(midnight.AddSeconds(1),49901,null,"post",1,[]) {SessionStableId="two"},
                    new Gsm19TCanonicalSample(timedRows[^1].TimestampUtc,49901,null,"post",2,[]) {SessionStableId="two"}
                ]
            };
            var clockDraft = exporter.WriteNativeCorrection(Path.Combine(root,"midnight-qc"),splitClock,
                new DiurnalCorrectionOptions(),models,auditRequest:new AuditProductionRequest(splitClock.Fingerprint,[],[],[],true));
            string reviewText=File.ReadAllText(clockDraft.Files.Single(f=>f.EndsWith(".md")));
            Check(clockDraft.Correction.UncorrectedCount==4 && reviewText.Contains("3 条未改正，`NO_BASE_AFTER`") &&
                reviewText.Contains("1 条未改正，`NO_BASE_BEFORE`") && reviewText.Contains("不同会话") &&
                reviewText.Contains("pre #1") && !reviewText.Contains("pre #2") &&
                !File.ReadAllText(result.Files.Single(f=>f.EndsWith(".md"))).Contains("UTC 午夜两侧未改正记录"),
                "UTC day endpoints are reported without cross-day interpolation or rejected base points");
            var zeroRows = rows.Select((s,i) => i == 10 ? s with { Signal = 0 } : i == 11 ? s with { Signal=0, MagneticFieldNt=0, SensorStatus="" } : s).ToArray();
            // Reproduce a saved selection made before the field quarantine was applied.
            Check(audit.SelectedSamples.Any(s => s.SourceRecord == 10), "historical selection includes signal control");
            var zeroResult = exporter.WriteNativeCorrection(Path.Combine(root,"zeroSignal"),
                new FieldMagFolderAnalysis { UavSamples = zeroRows, BaseSamples = analysis.BaseSamples, Fingerprint = "zero-signal" },
                new DiurnalCorrectionOptions(),models,null,[task],null,"synthetic replay","route",null,audit,null);
            using (var source = File.OpenRead(zeroResult.Files.Single(f => f.Contains("production_trace") && f.EndsWith(".csv.gz"))))
            using (var stream = new GZipStream(source,CompressionMode.Decompress))
            using (var zeroTrace = new StreamReader(stream))
            {
                var traceLines = zeroTrace.ReadToEnd().Split('\n',StringSplitOptions.RemoveEmptyEntries);
                Check(traceLines.Skip(1).Count(r => r.Trim().EndsWith("\"ZERO_SIGNAL\"")) == 2 &&
                    traceLines[0].Trim().EndsWith(",SelectedGateObservation") &&
                    traceLines.Skip(1).Any(r => r.Trim().EndsWith("\"ZERO_SIGNAL\"") && r.Split(',')[1]=="10") &&
                    !zeroResult.FinalExportedRows.Any(r => r.Sample.SourceRecord is 10 or 11),
                    "selected T-state zero signal is quarantined and explicitly traceable");
            }
            using (var file = File.OpenRead(zeroResult.CorrectedCsvPath))
            using (var stream = new System.IO.Compression.GZipStream(file,System.IO.Compression.CompressionMode.Decompress))
            using (var reader = new StreamReader(stream))
            {
                var row = reader.ReadToEnd().Split('\n').Single(x=>x.Contains("ZERO_RAW_MAG"));
                Check(row.Contains("MISSING_SENSOR_STATUS") && row.Contains("ZERO_SIGNAL") && row.Contains("EXACT"),
                    "audit distinguishes exact pairing from raw zero signal quarantine");
            }
            var spikes = rows.Select((s,i) => s with
            {
                Satellites = i switch { 9 => 2, 43 => 0, 44 => null, _ => s.Satellites },
                AltitudeM = i switch { 9 => 0, 43 => 1400, >= 54 and <= 62 => 0, _ => s.AltitudeM }
            }).ToArray();
            var diagnostic = exporter.WriteNativeCorrection(Path.Combine(root, "height"),
                new FieldMagFolderAnalysis { UavSamples = spikes, BaseSamples = analysis.BaseSamples, Fingerprint = "height-test" }, new DiurnalCorrectionOptions(), models,
                surveyLines: [task], surveyLineFingerprint: "route", auditRequest: request with { SourceFingerprint = "height-test" });
            Check(diagnostic.PreLevel.HeightExcursions.Select(x => x.FirstRecord).SequenceEqual([9,43]),
                "flag brief drops and rises only, not a sustained change");
            Check(diagnostic.PreLevel.PositionReviews.Where(e=>e.Reason == PositionReview.LowSatellites)
                .Select(e=>e.FirstRecord).SequenceEqual([9,43]), "report low satellite observations, not missing counts");
            var seed = diagnostic.FinalExportedRows.First();
            var parked = Enumerable.Range(0,7).Select(i=>(Sample:seed.Sample with { SourceRecord=i+1,
                TimestampUtc=t.AddSeconds(i), Satellites=12 },seed.Assignment)).ToArray();
            Check(PositionReview.Inspect(parked).Single() is {Reason: PositionReview.SameLocation, FirstCsvRow:2, LastCsvRow:8}
                && PositionReview.Inspect(parked[..6]).Count==0, "same location requires more than five seconds");
            var saving = parked[3];
            parked[3] = (saving.Sample with { SourceRecord=99 },saving.Assignment);
            Check(PositionReview.Inspect(parked).Count==0,"no same-location join across source break");
            parked[3] = (saving.Sample with { TimestampUtc=t.AddSeconds(9) },saving.Assignment);
            Check(PositionReview.Inspect(parked).Count==0,"no same-location join across time break");
            var dataLines = File.ReadAllLines(diagnostic.ProcessingCsvPath);
            Check(diagnostic.PreLevel.HeightExcursions.All(e => e.FirstRecord == e.LastRecord &&
                double.Parse(dataLines[e.FirstCsvRow-1].Split(',')[10],System.Globalization.CultureInfo.InvariantCulture)
                    == spikes[e.FirstRecord].AltitudeM), "flagged heights remain unchanged on indicated CSV rows");
            var csv = File.ReadAllLines(result.ProcessingCsvPath);
            Check(csv.Length - 1 == audit.SelectedSamples.Count, "processing CSV exactly materializes the filtered selection");
            var passes = csv.Skip(1).Select(l => l.Split(',')[2]).Distinct().ToArray();
            Check(passes.Length == 1, "exclusion preserves one recognized traversal");
            var intervals = csv.Skip(1).Select(l => l.Split(',')[20]).ToArray();
            Check(intervals.Distinct().Count() >= 2 && intervals.SequenceEqual(csv.Skip(1).Select(l => l.Split(',')[21])),
                "numerical and spatial intervals both isolate the anomaly");
            Check(result.FinalExportedRows.Count == csv.Length - 1 &&
                result.FinalExportedRows.Select(r => r.Assignment!.Value.LinePass!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    .SequenceEqual(csv.Skip(1).Select(l => l.Split(',')[2])),
                "export result exposes exact final CSV rows and recognized LinePass in emitted order");
            using (var parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(result.ProcessingCsvPath))
            {
                parser.SetDelimiters(","); parser.HasFieldsEnclosedInQuotes = true;
                Check(parser.ReadFields()!.SequenceEqual(MagneticPreLevelProcessingService.ProcessingColumns.Concat(["MagOpsSegment","MagOpsOasisPass"])), "canonical production column contract");
                Check(result.FinalProcessingRows.Count == result.FinalExportedRows.Count, "all final computed columns captured");
                for (int i = 0; i < result.FinalProcessingRows.Count; i++)
                {
                    var values = result.FinalProcessingRows[i]; var sample = result.FinalExportedRows[i].Sample;
                    Check(values.SourceFile == sample.SourceFile && values.SourceRecord == sample.SourceRecord &&
                        parser.ReadFields()!.Take(20).SequenceEqual(values.Values) && result.FinalExportedRows[i].Assignment!.Value.ValidInterval.ToString() == intervals[i], "all emitted processing columns bind to original source record");
                }
                Check(parser.EndOfData, "processing payload does not omit emitted rows");
            }
            Check(result.FinalExportedRows.Select(r => (r.Sample.SourceFile, r.Sample.SourceRecord)).ToHashSet()
                .SetEquals(audit.SelectedSamples.Select(s => (s.SourceFile, s.SourceRecord))),
                "export callback snapshot excludes rejected anomaly points and preserves selected source identity");
            string trace = result.Files.Single(f => f.Contains("production_trace") && f.EndsWith(".csv.gz"));
            using (var stream = File.OpenRead(trace))
            using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
            using (var reader = new StreamReader(gzip))
            {
                var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
                var records = lines.Skip(1).ToArray();
                Check(records.Count(r => r.Contains(",EXPORTED,")) == csv.Length - 1 &&
                    records.Count(r => r.Contains(",ANOMALY_EXCLUDED,")) == confirmed.Samples.Count,
                    "trace accounts for every exported and abnormal excluded source row");
                var header = lines[0].Trim().Split(',');
                string Value(string row, string field) => row.Trim().Split(',')[Array.IndexOf(header, field)].Trim('"');
                Check(records.Count(r => Value(r,"GapEvent") == "RECORD_GAP") >= 1 &&
                    records.Where(r => r.Contains(",EXPORTED,")).All(r => Value(r,"ValidInterval").Length > 0),
                    "trace distinguishes traversal from sample gaps");
                Check(records.Any(r => Value(r,"GapEvent") == "RECORD_GAP" &&
                    Value(r,"GapEvidence").Contains("SOURCE_UNVERIFIED") &&
                    Value(r,"GapEvidence").Contains("POSITION_FREEZE_HEIGHT_JUMP") &&
                    Value(r,"FirstSkippedSourceLine") == "" && int.Parse(Value(r,"SkippedSourceRecords")) > 0),
                    "synthetic input keeps exclusion evidence but cannot claim physical source lines");
                Check(records.Where(r => r.Contains(",ANOMALY_EXCLUDED,") || r.Contains(",EXPORTED,")).All(r =>
                    Value(r,"PartitionCode")=="P01" && Value(r,"MotherLineStableId")=="mother-L1" &&
                    Value(r,"SurveyTaskStableId")=="p0-task" && Value(r,"ExecutionSegmentStableId")=="segment-L1-1"),
                    "exported and anomalous excluded rows retain their recognized child-to-mother lineage");
            }
            using (var stream=File.OpenRead(result.LineSegmentationAuditPath))
            using (var gzip=new GZipStream(stream,CompressionMode.Decompress))
            using (var reader=new StreamReader(gzip))
            {
                var header=reader.ReadLine()!.Split(',');
                var entries=reader.ReadToEnd().Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(r=>r.Trim().Split(',')).ToArray();
                Check(entries.Length==rows.Length && entries.All(r=>r.Length==header.Length &&
                    r[Array.IndexOf(header,"MotherLineStableId")]=="mother-L1" &&
                    r[Array.IndexOf(header,"ExecutionSegmentStableId")]=="segment-L1-1"),
                    "compressed segmentation audit exports complete lineage without losing source records");
            }
            Check(!GeneratedArtifactIdentity.Inspect(result.ProcessingCsvPath).IsProductionStale, "fresh export matches saved review snapshot");
            SegmentationReviewStore.Save(Path.Combine(target, SegmentationReviewStore.SavedInputName), restoredRequest);
            Check(GeneratedArtifactIdentity.Inspect(result.ProcessingCsvPath).IsProductionStale, "changed manual anomaly decision makes old CSV stale");
            SegmentationReviewStore.Save(Path.Combine(target, SegmentationReviewStore.SavedInputName), request);
            Check(!GeneratedArtifactIdentity.Inspect(result.ProcessingCsvPath).IsProductionStale, "returning to the saved input matches the existing CSV");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}
