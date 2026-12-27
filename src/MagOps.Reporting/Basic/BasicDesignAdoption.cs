using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MagOps.Core.Routes;
using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

public sealed class ReportLineDesign
{
    public const string Tie = "联络线", Repeat = "重复线";
    public const string Inside = "区内设计段", IncludingExtension = "区内及两端外延", Mother = "已确认母线区间";

    [DisplayName("设计类别")] public string Kind { get; set; } = "";
    [DisplayName("线号")] public string Name { get; set; } = "";
    [DisplayName("长度口径")] public string Basis { get; set; } = "";
    [DisplayName("设计段 km")] public double? LengthKm { get; set; }
    [DisplayName("外延 km")] public double? ExtensionKm { get; set; }
    [DisplayName("设计线 ID")] public string Id { get; set; } = "";
    [DisplayName("设计版本或快照")] public string Version { get; set; } = "";
    [DisplayName("仅作参考")] public bool ReferenceOnly { get; set; }

    [Browsable(false), JsonIgnore] public double? AdoptedKm => Basis == IncludingExtension ? LengthKm + ExtensionKm : LengthKm;
}

public sealed class BasicTieDesign
{
    internal BasicTieDesign(string version, string status, bool reference, RouteCheckLine[] lines,
        int excluded, IReadOnlyList<ReportSource> sources)
    {
        Version = version;
        Status = status;
        ReferenceOnly = reference;
        Lines = lines;
        Excluded = excluded;
        Sources = sources;
    }
    public string Version { get; }
    public string Status { get; }
    public bool ReferenceOnly { get; }
    public int Excluded { get; }
    internal RouteCheckLine[] Lines { get; }
    internal IReadOnlyList<ReportSource> Sources { get; }
    public int Count => Lines.Length;
    public double InsideKm => Lines.Sum(l => l.Design!.InsideM) / 1000;
    public double ExtensionKm => Lines.Sum(l => l.Design!.ExtensionM) / 1000;
    public double TotalKm => InsideKm + ExtensionKm;

    public void ApplyTo(BasicReportData data, bool includeExtensions)
    {
        if (Sources.Any(s => !File.Exists(s.Path) || ReportSnapshotBuilder.Hash(s.Path) != s.Sha256))
            throw new IOException("设计文件或其身份记录已变化，请重新读取。");
        data.DesignLines.RemoveAll(l => l.Kind == ReportLineDesign.Tie);
        data.DesignLines.AddRange(Lines.Select(l => new ReportLineDesign
        {
            Kind = ReportLineDesign.Tie,
            Name = l.Name,
            Id = l.Id,
            Version = Version,
            ReferenceOnly = ReferenceOnly,
            Basis = includeExtensions ? ReportLineDesign.IncludingExtension : ReportLineDesign.Inside,
            LengthKm = l.Design!.InsideM / 1000,
            ExtensionKm = l.Design.ExtensionM / 1000
        }));
        data.Evidence.RemoveAll(e => e.Role is "联络线设计文件" or "联络线设计身份");
        data.Evidence.AddRange(Sources.Select(s => new BasicEvidence { Role = s.Role, Path = s.Path, Sha256 = s.Sha256 }));
        data["TiePlan"] = (includeExtensions ? TotalKm : InsideKm).ToString("0.######", CultureInfo.InvariantCulture);
    }
}

public sealed partial class BasicReportStore
{
    public BasicTieDesign ReadTieDesign(string file)
    {
        CheckContext();
        string path = Path.GetFullPath(file);
        var bytes = File.ReadAllBytes(path);
        string hash = Digest(bytes);
        using var doc = JsonDocument.Parse(bytes);
        var rootNode = doc.RootElement;
        if (rootNode.GetProperty("schemaVersion").GetInt32() is < 2 or > 4 ||
            rootNode.GetProperty("mode").GetString() != "projected" ||
            rootNode.GetProperty("productionEligible").GetBoolean())
            throw new InvalidDataException("请选择由切割线设计导出的 check-lines.json。");
        string version = rootNode.GetProperty("Version").GetString() ?? "";
        if (version.Length == 0) throw new InvalidDataException("切割线清单缺设计版本。");
        string status = rootNode.GetProperty("status").GetString() ?? "";
        bool pending = rootNode.TryGetProperty("PendingPartitions", out var value) && value.GetInt32() != 0;
        var catalog = rootNode.GetProperty("lines").Deserialize<RouteCheckLine[]>() ??
            throw new InvalidDataException("切割线清单为空。");
        RouteCheckLines.Validate(catalog);
        var selected = catalog.Where(l => l.Kind == RouteCheckLines.Cross && l.Design?.Version == version).ToArray();
        if (selected.Length == 0) throw new InvalidDataException("没有与当前版本相符的联络线设计。");
        var totals = rootNode.GetProperty("totals");
        if (Math.Abs(selected.Sum(l => l.Design!.InsideM) - totals.GetProperty("insideM").GetDouble()) > .001 ||
            Math.Abs(selected.Sum(l => l.Design!.ExtensionM) - totals.GetProperty("extensionM").GetDouble()) > .001 ||
            Math.Abs(selected.Sum(l => l.Design!.TotalM) - totals.GetProperty("totalM").GetDouble()) > .001)
            throw new InvalidDataException("联络线设计汇总与区内段、外延重算不一致。");
        List<ReportSource> sources = [new("联络线设计文件", path, hash)];
        string identity = path + GeneratedArtifactIdentity.Suffix;
        bool reference = status != "已保存设计" || pending || !File.Exists(identity);
        if (File.Exists(identity))
        {
            string meta = ReportSnapshotBuilder.Hash(identity);
            var check = GeneratedArtifactIdentity.Inspect(path);
            if (check.Status != "VERIFIED" || check.Metadata is not { Role: "design", ProcessingStage: "check_line_design" } info ||
                info.ContentSha256 != hash || ReportSnapshotBuilder.Hash(identity) != meta)
                throw new InvalidDataException("切割线设计文件与身份记录不一致，请核对来源。");
            if (!string.IsNullOrWhiteSpace(info.ProjectId) && info.ProjectId != projectId ||
                !string.IsNullOrWhiteSpace(info.WorkareaId) && info.WorkareaId != areaId)
                throw new InvalidDataException("联络线设计属于其他项目或工区，请重新选择。");
            reference |= check.IsHistoricalVersion || check.IsProductionStale || check.IsProjectSpatialReferenceStale ||
                         info.ContextStatus != "WORKAREA" || info.ProjectId != projectId || info.WorkareaId != areaId;
            sources.Add(new("联络线设计身份", identity, meta));
        }
        return new(version, status, reference, selected, catalog.Length - selected.Length, sources);
    }
}

public static partial class BasicReportAdoption
{
    internal static void DesignFromSnapshot(BasicReportData d, ReportSnapshot snapshot)
    {
        if (snapshot.Survey == null) return;
        foreach (var (role, kind, field) in new[]
            { ("CHECK", ReportLineDesign.Repeat, "RepeatPlan"), ("TIE", ReportLineDesign.Tie, "TiePlan") })
        {
            if (d.DesignLines.Any(p => p.Kind == kind) || d[field].Length > 0) continue;
            var rows = snapshot.Survey.Mothers.Where(m => m.Role == role && m.DesignLengthKm > 0).ToList();
            if (rows.Count == 0) continue;
            var ids = snapshot.Inputs.SurveyTasks.Where(m => m.Confirmed && m.Role == role &&
                !string.IsNullOrWhiteSpace(m.Evidence)).Select(m => m.MotherId).ToHashSet();
            // A repeat pass on a normal task has no separate design unless it was explicitly mapped.
            if (rows.Any(m => !ids.Contains(m.MotherId))) continue;
            string version = snapshot.CreatedUtc.ToString("O", CultureInfo.InvariantCulture);
            foreach (var m in rows)
            {
                d.DesignLines.Add(new()
                {
                    Kind = kind,
                    Name = string.IsNullOrWhiteSpace(m.Name) ? m.MotherId : m.Name,
                    Id = m.MotherId,
                    Basis = ReportLineDesign.Mother,
                    LengthKm = m.DesignLengthKm,
                    Version = version
                });
            }
            d[field] = rows.Sum(m => m.DesignLengthKm).ToString("0.######", CultureInfo.InvariantCulture);
        }
        foreach (var r in d.Repeats.Where(r => r.DesignId.Length == 0))
        {
            var pair = snapshot.Inputs.RepeatPairs.SingleOrDefault(p => p.Name == r.Name && !p.Excluded);
            if (pair == null) continue;
            string? id = snapshot.Inputs.SurveyTasks.SingleOrDefault(t => t.TaskId == pair.CheckTask && t.Confirmed && t.Role == "CHECK")?.MotherId;
            if (id != null && d.DesignLines.Any(l => l.Kind == ReportLineDesign.Repeat && l.Id == id)) r.DesignId = id;
        }
    }
}
