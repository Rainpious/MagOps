using System.Security.Cryptography;
using System.Text.Json;
using static MagOps.Reporting.ReportPlate;

namespace MagOps.Reporting;

public static partial class BasicReportAdoption
{
    // File identity alone cannot detect that the map describes a previous boundary,
    // survey or selection. Bind derived plates to the particular inputs used to draw them.
    private static string Dependencies(BasicReportData data, ReportPlate plate)
    {
        bool material = plate.Role == Material;
        bool trial = plate.Role is Air or Ground;
        var selected = trial ? data.Trials.FirstOrDefault(t => t.Role == plate.Role && t.Name == plate.Block) : null;
        bool Source(BasicEvidence e)
        {
            if (plate.Role == Repeat && data.RepeatSelection != null) return e.Role == BasicRepeatBatch.SourceRole;
            if (selected != null) return e.Role == selected.EvidenceRole;
            if (trial) return e.Role.EndsWith(" · static-trial:" + plate.Block, StringComparison.Ordinal) ||
                e.Role is "独立静态试验" or "正式测线与试验" && Path.GetFileName(Path.GetDirectoryName(e.Path)) == plate.Batch;
            if (material && e.Role is "联络线设计文件" or "联络线设计身份" or "设计范围") return true;
            var block = FormalBlock(e.Role);
            return block != null && (block.Length == 0 || material && (plate.Block.Length == 0 || block == plate.Block.Trim()));
        }
        var info = new
        {
            plate.Role,
            plate.Block,
            Trial = selected?.InitialHash,
            Corners = material ? data.Corners : null,
            Designs = material ? data.DesignLines.Where(l => l.Kind == ReportLineDesign.Tie).OrderBy(l => l.Id, StringComparer.Ordinal) : null,
            Pairs = plate.Role == Repeat ? data.Repeats.Where(l => l.Name == plate.Block).Select(l => new { l.Name, l.DesignId, l.Total, l.Removed, l.Used, l.Error }) : null,
            Sources = data.Evidence.Where(Source).Select(e => new { e.Role, e.Sha256 })
                .OrderBy(e => e.Role, StringComparer.Ordinal).ThenBy(e => e.Sha256, StringComparer.Ordinal)
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(info)));
    }

    public static void BindComputedPlate(BasicReportData data, ReportPlate plate)
    {
        if (plate.Role is not (Material or Repeat or Air or Ground))
            throw new InvalidDataException("只有按本次实测点、试验或配对绘制的图件才可绑定。");
        plate.DerivedFrom = Dependencies(data, plate);
        plate.ReferenceOnly = true;
    }

    internal static bool StalePlate(BasicReportData data, ReportPlate plate) =>
        plate.DerivedFrom.Length > 0 && plate.DerivedFrom != Dependencies(data, plate);
}
