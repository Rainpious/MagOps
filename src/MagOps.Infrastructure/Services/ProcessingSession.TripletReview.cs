using MagOps.Core.Processing;
using System.Globalization;

namespace MagOps.Infrastructure.Services;

/// <summary>Verified replay over the archived parent, on demand. Indices address the Rows
/// of the returned scope in input order. A candidate is not evidence of final fitting use.</summary>
public sealed record ProcessingTripletSeries(IReadOnlyList<CleaningTriplet> Comparisons, double HeightLimitM,
    double Azimuth, bool HasArchivedSummary);

public sealed partial class ProcessingSession
{
    public ProcessingScopeReview OpenTripletReview(ProcessingRun run,string stepId,CancellationToken token=default) =>
        ReadScopeReview(run,stepId,true,token);

    private static ProcessingTripletSeries VerifyTriplets(ProcessingStep step, ProcessingArtifact stage,
        PointFrame parent, PointFrame current, ProcessingScopeRow[] points, CancellationToken token)
    {
        if (step.Tool!=stage.Tool || step.Tool is not ("heading" or "level") ||
            step.Tool=="heading" && Value(step,"method")=="同轨反向复测")
            throw new InvalidDataException("请选择已执行的三线方向步骤或邻线调平。");
        var comparisons = new List<CleaningTriplet>();
        var replay=CleaningEngine.ReplayTriplets(parent.Points,step.Tool,step.Parameters,comparisons.Add,token);
        if (replay.Points.Length!=points.Length || replay.Flags.Length!=points.Length)
            throw new InvalidDataException("复算记录数与封存测点不符。");
        for (int i=0;i<points.Length;i++)
        {
            if ((i & 2047)==0)token.ThrowIfCancellationRequested();
            if (!replay.Points[i].Equals(current.Points[i]) || replay.Flags[i]!=points[i].StepFlags)
                throw new InvalidDataException($"第 {i+1} 个测点的复算值或本步标记与原记录不符，未显示候选。");
        }
        if (replay.Statistics.GetValueOrDefault("三线对照点")!=comparisons.Count.ToString(CultureInfo.InvariantCulture))
            throw new InvalidDataException("三线明细与本次复算的对照点数不符。");
        bool archived=stage.Statistics.ContainsKey("三线高差口径");
        // Old batches do not carry bilateral diagnostics. Compare all recorded numerical
        // triplet counters when present, and always compare the pre-existing support size.
        foreach(var item in replay.Statistics)
        {
            if (item.Key=="有效横断面对照点" || archived && item.Key.StartsWith("三线",StringComparison.Ordinal) &&
                item.Key is not ("三线对照范围" or "三线高差口径"))
            {
                if (stage.Statistics.GetValueOrDefault(item.Key)!=item.Value)
                    throw new InvalidDataException("复核结果与封存统计不符。请核对 "+item.Key);
            }
        }
        if (comparisons.Count==0 && stage.Statistics.ContainsKey("有效横断面对照点"))
            throw new InvalidDataException("未能重现原有三线对照点。");
        return new(comparisons.AsReadOnly(),Number(step,"maxHeightM",0),Number(step,"azimuth",0,360),archived);
    }
}
