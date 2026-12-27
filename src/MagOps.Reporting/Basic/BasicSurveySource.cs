using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

public sealed partial class BasicReportStore
{
    public ReportSnapshot ReadSurvey(ReportInputs inputs)
    {
        CheckContext();
        // Figures, supplements and independent quality runs have their own adoption steps.
        // A retired work-summary template must not prevent adopting the current survey.
        var selected = inputs with
        {
            TemplatePath = "",
            FigurePaths = "",
            QualityCheckResultPath = "",
            AssessmentDirectory = "",
            AutoProductionCsv = "",
            AutoAssessmentDirectory = "",
            SharedItems = [],
            Supplements = []
        };
        var snapshot = new ReportSnapshotBuilder().Build(root, area, areaId, selected);
        var identity = InspectSurvey(selected.ProductionCsv);
        if (identity.Status == "VERIFIED" && !snapshot.Sources.Any(s => s.Role == "production-identity" &&
                ReportSnapshotBuilder.Hash(identity.MetadataPath) == s.Sha256))
            throw new IOException("读取期间测线身份发生变化，请重新选择。");
        if (identity.Metadata is not { } md || string.IsNullOrWhiteSpace(md.ProjectId) || string.IsNullOrWhiteSpace(md.WorkareaId))
            snapshot = snapshot with { Warnings = snapshot.Warnings.Append("该 CSV 缺少完整的项目工区身份，请人工核实测线及范围。").ToArray() };
        return snapshot;
    }

    private ArtifactIdentityInspection InspectSurvey(string file)
    {
        var identity = GeneratedArtifactIdentity.Inspect(file);
        if (identity.Status is "INVALID_METADATA" or "HASH_MISMATCH")
            throw new InvalidDataException("正式测线与身份文件不一致，请核对来源。");
        if (identity.Metadata is { } m &&
            (!string.IsNullOrWhiteSpace(m.ProjectId) && m.ProjectId != projectId ||
             !string.IsNullOrWhiteSpace(m.WorkareaId) && m.WorkareaId != areaId))
            throw new InvalidDataException("正式测线来自其他项目或工区，请核对后引用。");
        return identity;
    }

    private IEnumerable<string> SurveyChanges(BasicReportData data)
    {
        foreach (var source in data.Evidence)
        {
            var block = BasicReportAdoption.FormalBlock(source.Role);
            if (block == null || source.Role != BasicReportAdoption.FormalSource("production-csv", block) || !File.Exists(source.Path)) continue;
            ArtifactIdentityInspection? identity = null;
            string? problem = null;
            try
            {
                identity = InspectSurvey(source.Path);
                if (identity.Status == "VERIFIED" && !data.Evidence.Any(e => e.Role == BasicReportAdoption.FormalSource("production-identity", block) &&
                    e.Path.Equals(identity.MetadataPath, StringComparison.OrdinalIgnoreCase) && ReportSnapshotBuilder.Hash(e.Path) == e.Sha256))
                    problem = "配套身份与采用记录不一致，请重新引用正式测线。";
                if (identity.IsProductionStale || identity.IsProjectSpatialReferenceStale ||
                    GeneratedArtifactIdentity.InspectSourceFreshnessStatus(source.Path) == "STALE")
                    problem = "该批次的生产范围、空间基准或上游资料已变化，请核对并重新处理。";
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException)
            { problem = ex.Message; }
            if (problem != null) yield return (block.Length > 0 ? block + "　" : "") + Path.GetFileName(source.Path) + "　" + problem;
        }
    }
}
