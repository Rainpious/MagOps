using System.Text;
using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private static void CheckHeldLines(string dir,ProcessingStep step,PointFrame frame,OasisSurveyInput survey,
        OasisMapOptions options,OasisMapJob.GridTrial trial,StageOutput output,IProgress<string>? progress,CancellationToken token)
    {
        var names = Value(step,"holdoutLines").Split([',','，',';','；','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count==0) return;
        var present = survey.Lines.Select(l=>l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!present.IsSupersetOf(names))
            throw new InvalidDataException("未找到有效留出线号 " + string.Join("、",names.Except(present,StringComparer.OrdinalIgnoreCase)));
        var training = survey with { Lines = survey.Lines.Where(l=>!names.Contains(l.Name)).ToList() };
        if (training.Lines.Select(l=>l.Name).Distinct().Count()<2)
            throw new InvalidDataException("留出检查还需要至少两条其他测线。");
        progress?.Report($"留出 {names.Count} 个线号，使用选定格距单独重建核验网格…");
        var grid = OasisMapJob.HoldoutGrid(Path.Combine(dir,"holdout"),training,options,trial,token);
        if (grid.Cell != trial.cellM) throw new InvalidDataException("留出核验格距与正式格网不符。");
        using var writer = new StreamWriter(Path.Combine(dir,"holdout.csv"),false,new UTF8Encoding(true));
        writer.WriteLine("RecordId,Segment,Line,X,Y,GridInputNt,PredictedNt,PredictedMinusInputNt");
        int total = 0, valid = 0;
        double sum = 0, sum2 = 0, peak = 0;
        for (int i=0;i<frame.Points.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var p = frame.Points[i];
            if (p.Masked || !names.Contains(p.LineName!) || !double.IsFinite(p.Field)) continue;
            total++;
            double predicted = ProcessingGridTools.Sample(grid,p.X,p.Y);
            double delta = predicted - p.Field;
            writer.WriteLine($"{i+1},{p.Line},{Csv(p.LineName)},{Format(p.X)},{Format(p.Y)},{Format(p.Field)},{Numeric(predicted)},{Numeric(delta)}");
            if (!double.IsFinite(delta)) continue;
            valid++;
            sum += delta;
            sum2 += delta*delta;
            peak = Math.Max(peak,Math.Abs(delta));
        }
        var stats = output.Statistics;
        stats["插值留出测线"] = string.Join("、",names);
        stats["留出有效 / 总点数"] = $"{valid} / {total}";
        stats["留出限定"] = "仅检验本步插值。上游处理仍可能使用这些测点。";
        if (valid>0)
        {
            stats["留出预测减输入均值 nT"] = Statistic(sum/valid);
            stats["留出残差 RMS nT"] = Statistic(Math.Sqrt(sum2/valid));
            stats["留出最大绝对残差 nT"] = Statistic(peak);
        }
        if (total!=valid) output.Warnings.Add($"留出点中有 {total-valid} 个不具备完整双线性插值条件，已保留空值。");
    }
}
