using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public enum ProcessingRunMode { Single, Through, All, Export }

public sealed record ProcessingSource(string Csv, string Sha256, string Field, string[] Fields, int PointCount,
    int LineCount, OasisProjectionCheck Projection, string[] Warnings)
{
    public IReadOnlyDictionary<string, string> Channels { get; init; } = new Dictionary<string, string>();
    public string[] Columns { get; init; } = [];
    public bool HasHeadingCorrection { get; init; }
    public string? RecordedQuantity { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RecordedChannel { get; init; }
}

public sealed record ProcessingHistory(string Path, string Name, DateTime Created, string Status);
public sealed record ProcessingArtifact(string StepId, string Tool, string Label, string Channel, string Unit,
    bool IsGrid, string Key, string Directory, string? CsvPath, string? GridPath, string? XyzPath, bool Reused,
    Dictionary<string, string> Statistics, string[] Warnings)
{
    public string? SourceId { get; init; }
    public string SourceHash { get; init; } = "";
    public string? ParentKey { get; init; }
    public string ProjectionKey { get; init; } = "";
    public string InputField { get; init; } = "";
    public string Digest { get; init; } = "";
    public bool ReviewOnly { get; init; }
}
public sealed record ProcessingRun(string Directory, string? MapsDirectory, ProcessingPlan Plan, OasisMapOptions Options,
    Dictionary<string, ProcessingArtifact> Artifacts, ProcessingSource Source, DateTime Created, ProcessingRunMode Mode);
public sealed record ProcessingPreviewData(ProcessingArtifact Artifact, OasisMapGrid Grid);
public sealed record ProcessingComparison(OasisMapGrid[] Grids, OasisMapGrid? Difference, double Min, double Max, int CommonCount);

/// <summary>One verified input in one work area. Calculations are synchronous and intended for a worker thread.</summary>
public sealed partial class ProcessingSession(string outputRoot)
{
    private readonly string root = Path.GetFullPath(outputRoot);
    private string Home => Path.Combine(root, "Processing");
    private ProcessingSource? opened;
    public ProcessingSource Source => opened ?? throw new InvalidOperationException("请先打开处理用 CSV。");
    public string OutputRoot => root;
}
