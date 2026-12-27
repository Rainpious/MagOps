namespace MagOps.Core.Processing;

public sealed record ToolParameter(string Key, string Label, string Default = "", string[]? Choices = null, string Hint = "");
public sealed record ToolDefinition(string Id, string Label, string Category, string Description, ToolParameter[] Parameters);

/// <summary>A plan is a recipe. No files or results are identified by a row index or by a translated label.</summary>
public sealed class ProcessingPlan
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "我的方案";
    public List<ProcessingStep> Steps { get; set; } = [];
    public ProcessingPlan Clone() => new() { Version = Version, Name = Name, Steps = Steps.Select(s => s.Clone()).ToList() };
}

public sealed class ProcessingStep
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Tool { get; set; } = "import";
    public bool Enabled { get; set; } = true;
    public string? SourceId { get; set; }
    public Dictionary<string, string> Parameters { get; set; } = new(StringComparer.Ordinal);
    public ProcessingStep Clone(bool newId = false) => new()
    {
        Id = newId ? Guid.NewGuid().ToString("N") : Id, Tool = Tool, Enabled = Enabled, SourceId = SourceId,
        Parameters = new(Parameters, StringComparer.Ordinal)
    };
}

public sealed record ProcessingNode(string StepId, string? SourceId, string Label, string Channel, string Unit,
    bool IsGrid, string Error = "", string Warning = "");
