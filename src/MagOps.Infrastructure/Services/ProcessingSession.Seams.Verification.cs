using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private sealed record SeamVersionInfo(string Directory, string Summary, string Manifest,
        ProcessingArtifact Artifact, PointHeader Header, string Origin, string? FieldModel, HashSet<string> Ancestors);

    private SeamVersionInfo SeamVersion(ProcessingRun presented, string stepId, CancellationToken token)
    {
        // Only a sealed run in this session's history can resolve point artifacts.
        // No path from the caller's selected artifact is opened.
        string dir = Child(Results, presented.Directory);
        if (!string.Equals(Path.GetDirectoryName(dir), Results, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(dir).StartsWith("R_", StringComparison.Ordinal) || dir.EndsWith(".working", StringComparison.Ordinal) ||
            File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("请选择当前工区已封存的处理批次。");
        string summary = FileHash(Path.Combine(dir, "summary.json"), token);
        var saved = LoadRun(dir, token);
        var entry = Load<HistoryEntry>(Path.Combine(dir, "summary.json"));
        if (entry.Name != saved.Plan.Name || entry.Created != saved.Created)
            throw new InvalidDataException("批次摘要与原始方案或创建时间不符。");
        string manifest = entry.Sha256;
        if (string.IsNullOrWhiteSpace(stepId) || !saved.Artifacts.TryGetValue(stepId, out var selected) ||
            !presented.Artifacts.TryGetValue(stepId, out var shown) || Hash(shown) != Hash(selected) ||
            Hash(presented.Source) != Hash(saved.Source) || Hash(presented.Plan) != Hash(saved.Plan) ||
            saved.Source.PointCount != rows.Length || saved.Source.Projection.Parameters != Source.Projection.Parameters ||
            saved.Source.Projection.Mode != Source.Projection.Mode || !saved.Source.Columns.SequenceEqual(Source.Columns))
            throw new InvalidDataException("选中步骤、原始列或投影与已核验批次不一致。");
        if (selected.IsGrid || selected.ReviewOnly || selected.Unit != "nT" || selected.GridPath != null ||
            selected.CsvPath != Path.Combine(selected.Directory, "points.csv"))
            throw new InvalidDataException("接缝复核需要原始测点步骤，不能使用网格或网格回采结果。");

        var stage = Load<StageOutput>(Path.Combine(selected.Directory, "artifact.json"));
        if (stage.Field != selected.InputField || !stage.Files.ContainsKey("points.bin") ||
            !stage.Files.ContainsKey("frame.json") || !stage.Files.ContainsKey("points.csv"))
            throw new InvalidDataException("测点版本缺少完整的原行或通道记录。");
        var header = Load<PointHeader>(Path.Combine(selected.Directory, "frame.json"));
        if (header.Field != selected.InputField || header.Quantity == "网格回采异常")
            throw new InvalidDataException("测点来源字段或物理量与记录不符。");
        _ = ExchangeColumn(header.Quantity, selected.Channel);

        var id = stepId;
        string? model = null;
        var visited = new HashSet<string>();
        var ancestors = new HashSet<string>();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var step = saved.Plan.Steps.SingleOrDefault(s => s.Id == id);
            if (!visited.Add(id) || step is not { Enabled: true } || !saved.Artifacts.TryGetValue(id, out var item) ||
                item.StepId != id || item.Tool != step.Tool || item.IsGrid || item.ReviewOnly ||
                ProcessingCatalog.IsGrid(step.Tool) || item.InputField != header.Field)
                throw new InvalidDataException("无法核实所选测点处理链。");
            if (id != stepId) ancestors.Add(item.Key);
            if (step.Tool == "igrf") model = item.Key + "/" + item.Digest;
            string? parent = step.SourceId ?? saved.Plan.Steps.TakeWhile(s => s.Id != id).LastOrDefault(s => s.Enabled)?.Id;
            if (parent == null)
            {
                if (step.Tool != "import" || item.SourceId != null || item.ParentKey != null ||
                    Selected(step).Field != header.Field)
                    throw new InvalidDataException("无法核实所选测点的原始磁场列。");
                return new(dir, summary, manifest, selected, header, item.Key + "/" + item.Digest, model, ancestors);
            }
            if (item.SourceId != parent || !saved.Artifacts.TryGetValue(parent, out var earlier) || item.ParentKey != earlier.Key)
                throw new InvalidDataException("所选测点的上一步与批次记录不符。");
            id = parent;
        }
    }

    private void VerifySeamVersion(SeamVersionInfo version, CancellationToken token)
    {
        if (FileHash(Path.Combine(version.Directory, "summary.json"), token) != version.Summary ||
            FileHash(Path.Combine(version.Directory, "run.json"), token) != version.Manifest)
            throw new IOException("接缝复核所用的批次摘要或记录已变化，请重新选择。");
        VerifyArtifact(version.Artifact, token);
    }
}
