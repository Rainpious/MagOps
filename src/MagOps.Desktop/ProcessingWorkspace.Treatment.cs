using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    // Evidence comes from the originating run, even after cloning, undo or a partial rerun.
    // Never use the name of a template, a position in the list or an unexecuted edit as evidence.
    private sealed record Treatment(string[] Actions, string[] Context)
    {
        public string Summary => string.Join("  ·  ", Actions);
        public string Description => string.Join("  ·  ", Actions.Concat(Context));
        public static Treatment Unknown => new(["处理来源待核实"], []);
    }

    private static Treatment Trace(Draft draft, ProcessingArtifact result)
    {
        if (!draft.Origins.TryGetValue(result.StepId, out var run) ||
            !run.Artifacts.TryGetValue(result.StepId, out var current) || current.Key != result.Key)
            return Treatment.Unknown;
        var steps = run.Plan.Steps.ToDictionary(s => s.Id);
        var chain = new Stack<(ProcessingStep Step, ProcessingArtifact Result)>();
        while (true)
        {
            if (!steps.TryGetValue(current.StepId, out var step) || step.Tool != current.Tool ||
                chain.Count >= run.Artifacts.Count) return Treatment.Unknown;
            chain.Push((step, current));
            if (current.SourceId is not { } parent)
            {
                if (current.Tool != "import") return Treatment.Unknown;
                break;
            }
            if (!run.Artifacts.TryGetValue(parent, out var prior) || prior.Key != current.ParentKey)
                return Treatment.Unknown;
            current = prior;
        }
        var actions = new List<string>();
        var context = new List<string>();
        foreach (var (step, artifact) in chain)
        {
            string Option(string key) => step.Parameters.GetValueOrDefault(key, "");
            string Stat(string key) => artifact.Statistics.GetValueOrDefault(key, "");
            int Count(string key) => int.TryParse(Stat(key), out int n) ? n : -1;
            int changed = Count("本步改正点");
            string effect = changed switch { > 0 => $"已改正 {changed:N0} 点", 0 => "未改值", _ => "改正点数待核实" };
            switch (step.Tool)
            {
                case "import":
                    context.Add(artifact.InputField + " · " + Stat("通道含义"));
                    if (run.Source.HasHeadingCorrection && artifact.InputField == run.Source.Field ||
                        artifact.InputField.EndsWith("HeadingCorrectedNt", StringComparison.OrdinalIgnoreCase)) actions.Add("输入已有方向改正");
                    break;
                case "heading":
                    actions.Add(Option("confirmed") == "否" && changed <= 0 ? "方向仅估计" : "方向" + effect);
                    context.Add(Option("method") + " · " + Option("reference"));
                    if (Option("strength") is not ("" or "100"))
                        context.Add("方向强度 " + Option("strength") + "%");
                    break;
                case "level" or "stitch" or "crossover":
                    string operation = step.Tool == "level" ? "邻线调平" : step.Tool == "stitch" ? "区块拼接" : "交点调平";
                    string strength = Option("strength") is { Length: > 0 } gain ? " " + gain + "%" : "";
                    actions.Add($"{operation}{strength} · {effect}");
                    if (step.Tool == "level" && Option("mode").Length > 0) context.Add(Option("mode"));
                    break;
                case "microlevel":
                    context.Add("Oasis 微调平");
                    break;
                case "grid":
                    context.Add(Option("sourceGrd").Length > 0 ? "引用母网格" : "最小曲率网格化");
                    break;
                case "hanning":
                    context.Add($"汉宁 {Stat("汉宁遍数")} 次 · {Stat("边界")}");
                    break;
                case "reduce" or "rtp" or "rte":
                    context.Add(Stat("实际变换"));
                    break;
                case "up":
                    context.Add($"上延 {Option("height")} m");
                    break;
                default:
                    if (!ProcessingCatalog.IsCleaning(step.Tool)) break;
                    int masked = Count("本步磁场屏蔽");
                    if (masked > 0) context.Add($"{artifact.Label} · 屏蔽 {masked:N0} 点");
                    else if (step.Tool != "altitude") context.Add($"{artifact.Label} · {effect}");
                    else context.Add($"{artifact.Label} · 改正 {Stat("本步高程改正")} 点");
                    break;
            }
        }
        if (result.ReviewOnly) actions.Add("仅供试算");
        return new(actions.ToArray(), context.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray());
    }

    private sealed record Candidate(Draft Draft, ProcessingArtifact Artifact, int Index, bool PreGrid = false)
    {
        public Treatment Actual { get; } = Trace(Draft, Artifact);
        public string Title => $"{Draft}   /   {Index + 1:00} {Artifact.Label}   ·   {Artifact.Unit}" +
            (Artifact.Tool is "dz1" or "dz2" && Artifact.Statistics.TryGetValue("累计上延 m", out var h) ? $" · 上延 {h} m" : "") +
            (PreGrid ? " · 微调平或成网前" : "");
        public override string ToString() => (PreGrid ? $"{Draft}   /   {Index + 1:00} 成网前测点" : Title)
            + (Actual.Summary.Length == 0 ? "" : "   /   " + Actual.Summary);
    }

    private static (string[] Names, string Shared) Captions(Candidate[] picks, bool points = false)
    {
        bool shared = picks.All(p => p.Actual.Summary == picks[0].Actual.Summary);
        string sharedText = shared ? picks[0].Actual.Summary : "";
        var names = new string[picks.Length];
        for (int i = 0; i < names.Length; i++)
        {
            var choice = picks[i];
            string prefix = picks.Length == 4 ? $"{i + 1}" : i == 0 ? "前" : "后";
            string stage = points ? "测点" : choice.Artifact.Label;
            var lines = new List<string> { $"{prefix}   {choice.Draft.Plan.Name} / {stage}" };
            if (!shared)
            {
                if (choice.Actual.Actions.Length == 0) lines.Add("未加方向改正和邻线调平");
                else lines.AddRange(choice.Actual.Actions);
            }
            // Only show contextual differences on the map. The full chain stays in the selector and statistics.
            if (shared)
            {
                var different = choice.Actual.Context.Where(item => item != stage &&
                    !picks.All(p => p.Actual.Context.Contains(item))).ToArray();
                if (different.Length > 0) lines.Add(string.Join(" · ", different));
            }
            names[i] = string.Join("\n", lines);
        }
        return (names, sharedText.Length == 0 ? "" : "共同处理  ·  " + sharedText + "  ·  ");
    }
}
