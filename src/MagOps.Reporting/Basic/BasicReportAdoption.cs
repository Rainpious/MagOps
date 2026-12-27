using System.Globalization;
using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

public static partial class BasicReportAdoption
{
    public static BasicReportData Seed(ReportInputs inputs)
    {
        var d = new BasicReportData();
        FillEmpty(d, inputs);
        return d;
    }

    public static void FillEmpty(BasicReportData d, ReportInputs input)
    {
        void Use(string key, string value) { if (d[key].Length == 0) d[key] = value; }
        Use("Title", input.ProjectName);
        Use("Area", input.WorkareaName);
        Use("Date", input.ReportDate);
        Use("Organization", input.Organization);
        Use("Author", input.Author);
        Use("Objectives", input.Objectives);
        Use("Methods", input.Methods);
        Use("Processing", input.ProcessingDescription);
        Use("Interpretation", input.Interpretation);
        Use("Conclusions", input.Conclusions);
        foreach (var item in input.Supplements.Where(s => s.Confirmed && s.Evidence.Length > 0 && s.Value.Length > 0))
        {
            var f = BasicFields.All.SingleOrDefault(f => f.Label == item.Name || f.Key == item.Name);
            if (f != null && !BasicAmounts.Keys.Contains(f.Key) && d[f.Key].Length == 0)
            {
                d[f.Key] = item.Value;
                if (!string.IsNullOrWhiteSpace(item.SourcePath)) TrackSupplement(d, f.Label, item.SourcePath);
            }
        }
        if (d.Shared.Count == 0 && !d.SharedReviewed && input.SharedItems.Length > 0)
        {
            d.Shared = [.. input.SharedItems];
            d.SharedReviewed = input.SharedSelectionReviewed;
            FillShared(d, d.Shared);
        }
    }

    private static void TrackSupplement(BasicReportData data, string label, string path)
    {
        var source = new BasicEvidence { Role = label };
        try
        {
            if (Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)
                && !path.StartsWith("//", StringComparison.Ordinal))
            {
                source.Path = Path.GetFullPath(path);
                source.Sha256 = ReportSnapshotBuilder.Hash(source.Path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 保留待核项。恢复同名文件后也须由用户核实再登记指纹。
        }
        if (!data.Evidence.Any(e => e.Role == label && string.Equals(e.Path, source.Path, StringComparison.OrdinalIgnoreCase)))
            data.Evidence.Add(source);
    }

    public static void Track(BasicReportData data, string role, string path)
    {
        string full = Path.GetFullPath(path);
        data.Evidence.RemoveAll(s => s.Role == role && string.Equals(s.Path, full, StringComparison.OrdinalIgnoreCase));
        data.Evidence.Add(new() { Role = role, Path = full, Sha256 = ReportSnapshotBuilder.Hash(full) });
    }

    public static void FromBoundary(BasicReportData d, ReportInputs input)
    {
        if (!File.Exists(input.DesignBoundaryKml) || string.IsNullOrWhiteSpace(input.BoundaryEvidence)
            || !double.TryParse(input.BoundaryCentralMeridian, NumberStyles.Float, CultureInfo.InvariantCulture, out var meridian))
            throw new InvalidDataException("请在报告编写的统计与边界中提供设计 KML、中央经线和边界依据。");
        string path = Path.GetFullPath(input.DesignBoundaryKml), hash = ReportSnapshotBuilder.Hash(path);
        var result = SpatialBoundaryMeasurementService.MeasureKml(path, new(input.BoundaryDatum, meridian));
        if (ReportSnapshotBuilder.Hash(path) != hash) throw new IOException("读取期间边界发生变化，请重试。");
        if (!input.BoundaryDatum.Equals("WGS84", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("当前拐点表按 WGS 84 记录，其他基准请转换并核对后采用。");
        AdoptCorners(d, result.Vertices);
        d["Planned"] = (result.AreaSquareMetres / 1_000_000).ToString("0.######", CultureInfo.InvariantCulture);
        d.Evidence.RemoveAll(s => s.Role == "设计范围");
        d.Evidence.Add(new() { Role = "设计范围", Path = path, Sha256 = hash });
    }

    private static void AdoptCorners(BasicReportData d, IReadOnlyList<BoundaryVertex> vertices)
    {
        bool multiple = vertices.Select(p => p.Polygon).Distinct().Count() > 1;
        d.Corners = vertices.Select(p => new ReportCorner
        {
            Block = multiple ? "区块 " + p.Polygon : d["Area"],
            Ring = p.Ring + 1,
            Name = p.Index.ToString(CultureInfo.InvariantCulture),
            Longitude = p.Longitude,
            Latitude = p.Latitude
        }).ToList();
    }

    public static void FromSnapshot(BasicReportData data, ReportSnapshot snapshot)
    {
        if (snapshot.Survey?.Mothers.Any(m => m.Role == "SURVEY") == true && ExistingSurveyBlocks(data).Any(b => b.Length > 0))
            throw new InvalidDataException("当前字典含具名区块，请选择正式测线要更新的区块。");
        FromSnapshot(data, snapshot, "", null);
    }

    public static void FromSnapshot(BasicReportData data, ReportSnapshot snapshot, string block,
        IReadOnlyCollection<string>? replaceIndicators)
    {
        foreach (var f in snapshot.Sources)
            if (!File.Exists(f.Path) || ReportSnapshotBuilder.Hash(f.Path) != f.Sha256)
                throw new IOException("选择的统计快照已有来源变化：" + f.Role);
        var d = BasicReportData.Parse(data.ToJson());
        block = block.Trim();
        bool survey = snapshot.Survey?.Mothers.Any(m => m.Role == "SURVEY") == true;
        bool whole = block.Length == 0 && !ExistingSurveyBlocks(d).Any(b => b.Length > 0);
        FillEmpty(d, snapshot.Inputs);
        if (survey)
        {
            var scope = InspectSurveyScope(d, snapshot, block);
            var selected = replaceIndicators ?? scope.Indicators.Where(i => i.Available > 0).Select(i => i.Metric).ToArray();
            SurveyMetrics(d, snapshot, scope, selected);
        }
        // Design lengths and repeat pairs are report-wide. Never derive them from a
        // single block in a multi-block report.
        if (whole && snapshot.BoundaryVertices.Count > 0 && d.Corners.Count == 0 && snapshot.Inputs.BoundaryDatum.Equals("WGS84", StringComparison.OrdinalIgnoreCase))
        {
            AdoptCorners(d, snapshot.BoundaryVertices);
            if (d["Planned"].Length == 0) d["Planned"] = snapshot.Facts.FirstOrDefault(f => f.Id == "设计面积" && f.Status == "AVAILABLE")?.Value ?? "";
        }
        if (whole && snapshot.Survey is { } result && d.Repeats.Count == 0)
        {
            foreach (var pair in result.Repeats.Where(r => !r.Excluded))
                d.Repeats.Add(new() { Name = pair.Name, Used = pair.Pairs, Error = pair.PrecisionNt, ReferenceOnly = true });
        }
        if (whole) DesignFromSnapshot(d, snapshot);
        AdoptTrials(d, snapshot);
        const string staticPrefix = "静态试验来源 · ";
        d.Evidence.RemoveAll(e => survey ? FormalBlock(e.Role) == block : e.Role.StartsWith(staticPrefix, StringComparison.Ordinal));
        foreach (var f in snapshot.Sources.Where(f => !f.Role.StartsWith("static-trial:", StringComparison.Ordinal)))
        {
            string role = survey ? FormalSource(f.Role, block) : staticPrefix + f.Role;
            if (!d.Evidence.Any(s => s.Role == role && s.Path == f.Path && s.Sha256 == f.Sha256))
                d.Evidence.Add(new() { Role = role, Path = f.Path, Sha256 = f.Sha256 });
        }

        data.Values = d.Values;
        data.Shared = d.Shared;
        data.SharedReviewed = d.SharedReviewed;
        data.Lines = d.Lines;
        data.Metrics = d.Metrics;
        data.Evidence = d.Evidence;
        data.Plates = d.Plates;
        data.Corners = d.Corners;
        data.Repeats = d.Repeats;
        data.DesignLines = d.DesignLines;
        data.Trials = d.Trials;
    }

    private static void AdoptTrials(BasicReportData d, ReportSnapshot snapshot)
    {
        var additions = snapshot.StaticTrials.Select(t => ReportTrialRecord.From(
            snapshot.Inputs.StaticTrials.Single(i => i.Name == t.Name && i.Kind == t.Kind), t,
            snapshot.Sources.Single(s => s.Role == "static-trial:" + t.Name))).ToList();
        // An explicit adoption replaces selected kinds. Loading GPS or measured lines
        // on their own must not withdraw a previously selected magnetic experiment.
        var kinds = additions.Select(t => t.Kind).ToHashSet();
        foreach (var prior in d.Trials.Where(t => kinds.Contains(t.Kind)).ToArray())
        {
            var same = additions.FirstOrDefault(t => t.Name == prior.Name && t.InitialHash == prior.InitialHash);
            if (same != null && prior.Confirmed) { same.Basis = prior.Basis; same.ReviewedHash = prior.ReviewedHash; }
            prior.Remove(d);
        }
        foreach (var t in additions)
        {
            d.Trials.Add(t);
            d.Evidence.Add(new() { Role = t.EvidenceRole, Path = t.Path, Sha256 = t.Sha256 });
        }
    }
}
