using System.Globalization;
using System.Text;
using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private static void CopyGrid(string from,string target)
    {
        File.Copy(from,target);
        foreach (var sidecar in new[] {".gi",".xml"})
            if (File.Exists(from+sidecar)) File.Copy(from+sidecar,target+sidecar);
    }

    internal static string HeightTag(double height) => "up_" + height.ToString("0.################",CultureInfo.InvariantCulture).Replace('.','_');
    private static string G(double value) => value.ToString("G17",CultureInfo.InvariantCulture);
    private static string TransformGrid(string dir,ProcessingStep step,ProcessingArtifact prior,StageOutput info,
        OasisMapOptions options,OasisSurveyInput survey,CancellationToken token)
    {
        string name = Path.GetFileNameWithoutExtension(prior.GridPath!);
        double previousHeight = ParseNumber(prior.Statistics.GetValueOrDefault("累计上延 m") ?? "0");
        bool equator = step.Tool == "rte" || (step.Tool == "reduce" &&
            OasisMapOptions.UsesEquatorReduction(survey.Inclination,Number(step,"threshold")));
        bool reduction = step.Tool is "reduce" or "rtp" or "rte";
        if (reduction && survey.TotalField <= 0)
            throw new InvalidDataException("化极或化赤需要有效的 Inc、Dec 和 Tof。请核实输入列或先通过 IGRF 步骤计算主场。");
        var (target,command) = step.Tool switch
        {
            "up" => (HeightTag(previousHeight + Number(step,"height")),"CNUP " + G(Number(step,"height"))),
            "dz1" or "dz2" => ((name is "rtp" or "rte" ? HeightTag(previousHeight) : name) + "_" + step.Tool,"DRVZ " + step.Tool[^1]),
            _ => equator ? ("rte","REDE") : ("rtp","REDP " + G(Number(step,"amplitude")))
        };
        if (name == target) name = "source";
        CopyGrid(prior.GridPath!,Path.Combine(dir,name+".grd"));
        OasisMapJob.Transform(options,dir,survey,target,token,(name,target,command,info.Unit,target));
        info.Statistics["MAGMAP 指令"] = command;
        if (reduction)
        {
            info.Channel = equator ? "RteGrid" : "RtpGrid";
            info.Statistics["实际变换"] = equator ? "化赤" : "化极";
            if (OasisPoleAmplitude.From(target,command,survey.Inclination) is {} angle)
            {
                info.Statistics["化极振幅倾角设置 °"] = Statistic(angle.RequestedDegrees);
                info.Statistics["按 REDP 规则等效 °"] = Statistic(angle.EquivalentDegrees);
                info.Statistics["折算依据"] = angle.Basis;
            }
            info.Statistics["平均磁倾角 °"] = Statistic(survey.Inclination);
            info.Statistics["格网磁偏角 °"] = Statistic(survey.GridDeclination);
            info.Statistics["主场 nT"] = Statistic(survey.TotalField);
        }
        return Path.Combine(dir,target);
    }

    private static string FilterGrid(string dir,ProcessingStep step,ProcessingArtifact prior,OasisMapGrid source,
        OasisMapOptions options,StageOutput info,CancellationToken token)
    {
        OasisMapGrid result;
        string name = step.Tool, template = prior.GridPath!;
        switch (step.Tool)
        {
            case "hanning":
                CopyGrid(template,Path.Combine(dir,"dt.grd"));
                options = options with { HanningPasses = (int)Number(step,"passes") };
                OasisMapJob.Hanning(options,dir,token);
                info.Statistics["汉宁遍数"] = options.HanningPasses.ToString();
                info.Statistics["边界"] = Value(step,"mask");
                if (Value(step,"mask") == "成图兼容") return Path.Combine(dir,"hn");
                name = "masked_hn";
                template = Path.Combine(dir,"hn.grd");
                result = OasisGridValues.Read(template,token);
                if (!ProcessingGridTools.Aligned(source,result)) throw new InvalidDataException("滤波后格网范围发生变化。");
                for (int i = 0; i < result.Values.Length; i++)
                    if (!float.IsFinite(source.Values[i])) result.Values[i] = float.NaN;
                break;
            case "area":
                double size = Number(step,"size");
                double area = source.Cell*source.Cell;
                double pixels = Value(step,"unit") == "格" ? size : Math.Ceiling(size / area);
                if (pixels > source.Values.Length) throw new InvalidDataException("最小面积大于整幅网格。");
                info.Statistics["最小连通面积"] = $"{pixels} 格 · {Statistic(pixels*area)} m²";
                info.Statistics["邻接"] = Value(step,"connectivity");
                result = ProcessingGridTools.Area(source,(int)pixels,Value(step,"connectivity") == "8",Value(step,"order"),token);
                break;
            case "clip":
                result = ProcessingGridTools.Clip(source,ClipRegion.Parse(step.Parameters),token);
                break;
            default: throw new InvalidDataException("不支持的网格处理。");
        }
        string stem = Path.Combine(dir,name);
        OasisGridValues.Write(template,stem+".grd",result,token);
        OasisMapJob.ExportNodes(options.Executable,dir,name,token);
        return stem;
    }

    private void GridStep(string dir,ProcessingStep step,ProcessingArtifact prior,StageOutput info,OasisMapOptions options,
        IProgress<string>? progress,CancellationToken token)
    {
        string stem;
        OasisMapGrid? source = null;
        OasisSurveyInput survey;
        PointFrame? frame = null;
        if (ReferenceGrid(step) is { } reference)
        {
            frame = ReadFrame(prior,token);
            survey = Survey(frame,token);
            stem = ImportGrid(dir,reference,frame,info,token);
        }
        else if (step.Tool == "grid")
        {
            frame = ReadFrame(prior,token);
            survey = Survey(frame,token);
            if (survey.Lines.Select(l => l.Name).Distinct().Count() < 2)
                throw new InvalidDataException("至少需要两条相邻实测线判断线间空隙。");
            options = GridSettings(step,options);
            // This step consumes the exact selected channel. Only an explicit microlevel step
            // may run DECORR/MICLEV, including when the selected input is not yet levelled.
            string folder = Directory.CreateDirectory(Path.Combine(dir,"input")).FullName;
            string fieldFile = OasisMapJob.Prepare(folder,survey with { IsLevelled = true },options,token);
            stem = OasisMapJob.GridPath(dir,fieldFile,survey,options,progress,token,out _,out var trial);
            info.Statistics["空白半径 m"] = trial.BlankingRadiusM is { } r ? Statistic(r) : "引擎未报告";
            info.Statistics["最长跨线空隙 m"] = Statistic(trial.LongestGapM);
            info.Statistics["比较区段"] = trial.ComparedSections.ToString();
            info.Statistics["保护空白样点"] = trial.ProtectedSamples.ToString();
            CheckHeldLines(dir,step,frame,survey,options,trial,info,progress,token);
        }
        else
        {
            survey = Load<OasisSurveyInput>(Path.Combine(prior.Directory,"survey.json"));
            source = OasisGridValues.Read(prior.GridPath!,token);
            stem = step.Tool is "area" or "clip" or "hanning"
                ? FilterGrid(dir,step,prior,source,options,info,token)
                : TransformGrid(dir,step,prior,info,options,survey,token);
        }
        Save(Path.Combine(dir,"survey.json"),survey with { Lines = [] });
        info.Grid = Path.GetRelativePath(dir,stem+".grd");
        info.Xyz = Path.GetRelativePath(dir,stem+".xyz");
        var grid = OasisGridValues.Read(stem+".grd",token);
        if (source != null && !ProcessingGridTools.Aligned(source,grid))
            throw new InvalidDataException("处理前后网格原点、尺寸或格距不一致。");
        double azimuth = step.Tool == "grid" ? Number(step,"azimuth",0,180)
            : ParseNumber(prior.Statistics["测线方位角 °"]);
        double height = step.Tool == "grid" ? 0 : ParseNumber(prior.Statistics["累计上延 m"]);
        info.Statistics["累计上延 m"] = Format(height+(step.Tool == "up" ? Number(step,"height") : 0));
        info.Statistics["测线方位角 °"] = Format(azimuth);
        GridStatistics(grid,source,info,prior.Unit,token);
        ProcessingDirectionalQuality.Evaluate(grid,azimuth,info.Unit,info.Statistics,token);
        if (frame != null) Residuals(dir,grid,frame,info,token);
        CheckProtectedLocations(dir,step,prior,frame,source,grid,info,token);
    }

    private static void CheckProtectedLocations(string dir,ProcessingStep step,ProcessingArtifact prior,PointFrame? frame,
        OasisMapGrid? source,OasisMapGrid grid,StageOutput info,CancellationToken token)
    {
        if (info.Unit != "nT") return;
        const string file = "control-points.json";
        var target = Path.Combine(dir,file);
        ProcessingControlPoint[] points;
        if (frame != null)
        {
            bool[] selected = frame.Points.Select(p => p.Protected).ToArray();
            foreach (var (first,last) in Ranges(Value(step,"protectedRows"),selected.Length))
                Array.Fill(selected,true,first-1,last-first+1);
            var controls = new List<ProcessingControlPoint>();
            int omitted = 0;
            for (int i=0;i<selected.Length;i++)
            {
                if (!selected[i]) continue;
                var p = frame.Points[i];
                if (p.Masked || !double.IsFinite(p.Field)) { omitted++; continue; }
                controls.Add(new(i+1,p.Line,p.LineName!,p.X,p.Y,p.Field));
            }
            if (omitted > 0) info.Warnings.Add($"有 {omitted} 个保护点在网格化前已被屏蔽，未纳入异常保留评价。");
            if (controls.Count == 0) return;
            points = controls.ToArray();
            Save(target,points);
        }
        else
        {
            string previous = Path.Combine(prior.Directory,file);
            if (!File.Exists(previous)) return;
            File.Copy(previous,target);
            if (step.Tool is not ("hanning" or "area" or "clip")) return;
            points = Load<ProcessingControlPoint[]>(target);
        }
        ProcessingGridQuality.Evaluate(dir,source,grid,points,info.Statistics,info.Warnings,token);
    }

    private static void GridStatistics(OasisMapGrid g,OasisMapGrid? previous,StageOutput info,string previousUnit,CancellationToken token)
    {
        int n = 0, sampled = 0, sign = 0, shared = 0, gained = 0, lost = 0;
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        double energy = 0, delta2 = 0, peak = 0;
        var v = g.Values;
        int w = g.Width;
        for (int i = 0; i < v.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            double x = v[i];
            double old = previous?.Values[i] ?? double.NaN;
            if (!double.IsFinite(x)) { if (double.IsFinite(old)) lost++; continue; }
            n++;
            min = Math.Min(min,x);
            max = Math.Max(max,x);
            if (double.IsFinite(old))
            {
                shared++;
                if (old*x < 0) sign++;
                delta2 += (x-old)*(x-old);
                peak = Math.Max(peak,Math.Abs(x-old));
            }
            else gained++;
            if (i < w || i >= v.Length-w || i%w == 0 || i%w == w-1) continue;
            double hp = x - ((double)v[i-1]+v[i+1]+v[i-w]+v[i+w])/4;
            if (double.IsFinite(hp)) { sampled++; energy += hp*hp; }
        }
        var stats = info.Statistics;
        stats["网格"] = $"{g.Width} × {g.Height}";
        stats["格距 m"] = Format(g.Cell);
        stats["有效格点"] = n.ToString();
        stats["磁场范围 " + info.Unit] = $"{Statistic(min)} ~ {Statistic(max)}";
        if (sampled > 0) stats["四邻域高频 RMS " + info.Unit] = Statistic(Math.Sqrt(energy/sampled));
        if (previous == null) return;
        stats["新增有效格点"] = gained.ToString();
        stats["新增空白格点"] = lost.ToString();
        if (shared > 0 && info.Unit == previousUnit)
        {
            stats["同位置变号格点"] = sign.ToString();
            stats["最大绝对变化 " + info.Unit] = Statistic(peak);
            stats["共同区变化 RMS " + info.Unit] = Statistic(Math.Sqrt(delta2/shared));
        }
    }

    private static void Residuals(string dir,OasisMapGrid grid,PointFrame frame,StageOutput info,CancellationToken token)
    {
        int count = 0;
        double sum = 0, squares = 0, peak = 0;
        using var output = new StreamWriter(Path.Combine(dir,"grid-samples.csv"),false,new UTF8Encoding(true));
        output.WriteLine("RecordId,Line,X,Y,InputNt,GridSampledRmiNt,GridSampleResidualNt");
        for (int i = 0; i < frame.Points.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var p = frame.Points[i];
            if (p.Masked || !double.IsFinite(p.Field)) continue;
            double value = ProcessingGridTools.Sample(grid,p.X,p.Y);
            double delta = value - p.Field;
            output.WriteLine($"{i+1},{Csv(p.LineName)},{Format(p.X)},{Format(p.Y)},{Format(p.Field)},{Numeric(value)},{Numeric(delta)}");
            if (!double.IsFinite(delta)) continue;
            count++;
            sum += delta;
            squares += delta*delta;
            peak = Math.Max(peak,Math.Abs(delta));
        }
        var stats = info.Statistics;
        stats["有效回采点"] = count.ToString();
        if (count == 0) { info.Warnings.Add("没有可用的双线性回采点。"); return; }
        stats["回采减输入均值 nT"] = Statistic(sum/count);
        stats["回采残差 RMS nT"] = Statistic(Math.Sqrt(squares/count));
        stats["回采最大绝对残差 nT"] = Statistic(peak);
    }
}
