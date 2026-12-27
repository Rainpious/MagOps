using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    private static bool IsSeamPoint(ProcessingArtifact? a) =>
        a is { IsGrid: false, ReviewOnly: false, Unit: "nT", GridPath: null };

    private void ShowSeams()
    {
        if (Busy || _pending || !IsSeamPoint(Result) || !Current.Origins.TryGetValue(Selected.Id, out var now))
            throw new InvalidDataException("请先运行一个测点步骤，在质量统计中核对接缝。");
        var point = Result!;
        // Always bind to the branch that actually produced the selected step.
        // A later single-step execution may have changed Draft.Batch.
        var choices = new List<SeamReference> { new("仅当前测点", null, null) };
        if (point.SourceId is string parent && now.Artifacts.TryGetValue(parent, out var previous)
            && IsSeamPoint(previous) && previous.Key != point.Key && point.Tool != "igrf")
            choices.Add(new($"上一步  ·  {previous.Label}", now, parent));
        if (Current.TrialGroup != null && Current.Template != "A")
        {
            var reference = _drafts.SingleOrDefault(d => d.Template == "A" && d.TrialGroup == Current.TrialGroup);
            if (reference != null)
            {
                var nodes = Session.Validate(reference.Plan);
                var ids = nodes.Where((n,i) => reference.Plan.Steps[i].Enabled &&
                        reference.Plan.Steps[i].Tool is "grid" or "microlevel")
                    .Select(n => n.SourceId).OfType<string>().Distinct();
                foreach (var id in ids)
                {
                    if (!reference.Results.TryGetValue(id, out var before) || !IsSeamPoint(before) ||
                        before.Tool == "microlevel" || before.Key == point.Key ||
                        !reference.Origins.TryGetValue(id, out var batch)) continue;
                    choices.Add(new($"同组 A  ·  {reference.Plan.Steps.FindIndex(s => s.Id == id)+1:00}  {before.Label}", batch, id));
                }
            }
        }
        using var review = new ProcessingSeamDialog(Session, now, point, choices, Session.Preparation.Azimuth);
        review.ShowDialog(this);
    }
}

internal sealed record SeamReference(string Label, ProcessingRun? Run, string? Id)
{
    public SeamPairSource? Pair { get; init; }
    public override string ToString() => Label;
}
