using System.Globalization;
using System.Text;
using MagOps.Core.Geomagnetics;
using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private sealed record PointHeader(string Field,string Quantity,OasisRigaiDerivation? Derivation,string? AltitudeField);
    private PointFrame ReadFrame(ProcessingArtifact a,CancellationToken token)
    {
        var meta = Load<PointHeader>(Path.Combine(a.Directory,"frame.json"));
        using var reader = new BinaryReader(File.OpenRead(Path.Combine(a.Directory,"points.bin")));
        if (reader.ReadInt32() != 1 || reader.ReadInt32() != rows.Length)
            throw new InvalidDataException("测点版本与源表记录数不一致。");
        var points = new CleaningPoint[rows.Length];
        var fields = new FieldModel[rows.Length];
        var flags = new CleaningFlags[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            points[i] = rows[i].Point with { Field = reader.ReadDouble(), Altitude = reader.ReadDouble(),
                Masked = reader.ReadBoolean(), AltitudeMasked = reader.ReadBoolean(), Protected = reader.ReadBoolean() };
            fields[i] = new(reader.ReadDouble(),reader.ReadDouble(),reader.ReadDouble());
            flags[i] = (CleaningFlags)reader.ReadInt32();
        }
        return new(points,fields,meta.Field,meta.Quantity,flags,meta.Derivation,meta.AltitudeField);
    }

    private static string SignedChannel(string tool) => tool switch
    {
        "microlevel" => "MicrolevellingCorrectionNt", "heading" => "HeadingCorrectionNt",
        "level" or "crossover" => "LevellingCorrectionNt", "stitch" => "BlockAdjustmentNt",
        "igrf" => "AnomalyMinusInputNt", _ => "RepairCorrectionNt"
    };
    private static string Csv(string? text) => text == null ? "" :
        text.IndexOfAny([',','\r','\n','"']) < 0 ? text : "\"" + text.Replace("\"","\"\"") + "\"";
    private static string Numeric(double d) => double.IsFinite(d) ? Format(d) : "";
    private static string Statistic(double d) => d.ToString("0.######",CultureInfo.InvariantCulture);

    // Keep the source columns unchanged, including hidden and masked measurements. Working
    // channels and increment columns are explicitly named so they cannot be mistaken for raw data.
    private void WriteFrame(string dir,PointFrame frame,PointFrame? before,StageOutput output,
        CleaningFlags[]? changes,double[]? noise,CancellationToken token)
    {
        Save(Path.Combine(dir,"frame.json"),new PointHeader(frame.Field,frame.Quantity,frame.Derivation,frame.AltitudeField));
        using var writer = new BinaryWriter(File.Create(Path.Combine(dir,"points.bin")));
        writer.Write(1);
        writer.Write(rows.Length);
        output.Csv = "points.csv";
        using var csv = new StreamWriter(Path.Combine(dir,output.Csv),false,new UTF8Encoding(true));
        using var edits = new StreamWriter(Path.Combine(dir,"changes.csv"),false,new UTF8Encoding(true));
        string suffix = "RecordId,SourceRow,SegmentId,MagneticMasked,AltitudeMasked,Protected,ProcessingFlags,StepFlags,WorkingAltitudeM,AltitudeCorrectionM,WorkingInc,WorkingDec,WorkingTof,DecorrugationNoiseNt,"
            + SignedChannel(output.Tool) + ",Working_" + output.Channel;
        csv.WriteLine(string.Join(",",Source.Columns.Select(Csv)) + ",MagOpsAuditVersion," + suffix);
        edits.WriteLine("Line,X,Y,BeforeNt," + suffix);
        int count = 0, altitudeMasked = 0, changed = 0, sign = 0;
        double min = double.PositiveInfinity, max = double.NegativeInfinity, sum = 0, squares = 0, peakChange = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var r = rows[i];
            var p = frame.Points[i];
            var m = frame.Fields[i];
            var original = before?.Points[i] ?? p;
            double change = p.Field - original.Field;
            var flag = changes?[i] ?? CleaningFlags.None;
            writer.Write(p.Field);
            writer.Write(p.Altitude);
            writer.Write(p.Masked);
            writer.Write(p.AltitudeMasked);
            writer.Write(p.Protected);
            writer.Write(m.Inc);
            writer.Write(m.Dec);
            writer.Write(m.Tof);
            writer.Write((int)frame.Flags[i]);
            if (p.AltitudeMasked) altitudeMasked++;
            if (!p.Masked && double.IsFinite(p.Field))
            {
                count++;
                min = Math.Min(min,p.Field);
                max = Math.Max(max,p.Field);
                sum += p.Field;
                if (double.IsFinite(change))
                {
                    peakChange = Math.Max(peakChange,Math.Abs(change));
                    squares += change * change;
                    if (p.Field * original.Field < 0) sign++;
                }
            }
            string tail = string.Join(",", (i+1).ToString(),r.Number.ToString(),p.Line.ToString(),p.Masked ? "1":"0",
                p.AltitudeMasked ? "1":"0", p.Protected ? "1":"0",Csv(frame.Flags[i].ToString()),Csv(flag.ToString()),
                Numeric(p.Altitude),Numeric(p.Altitude-original.Altitude),m.Valid ? Numeric(m.Inc):"",
                m.Valid ? Numeric(m.Dec):"",m.Valid ? Numeric(m.Tof):"",noise == null ? "" : Numeric(noise[i]),
                Numeric(change),Numeric(p.Field));
            csv.WriteLine(string.Join(",",r.Values.Select(Csv))+",1,"+tail);
            if (p != original || flag != CleaningFlags.None)
            {
                changed++;
                edits.WriteLine($"{Csv(p.LineName)},{Format(p.X)},{Format(p.Y)},{Numeric(original.Field)},{tail}");
            }
        }
        var stats = output.Statistics;
        stats["输入磁场列"] = frame.Field;
        stats["输入海拔列"] = frame.AltitudeField ?? Source.Channels.GetValueOrDefault("Altitude") ?? "无";
        stats["有效测点"] = count.ToString();
        stats["磁场屏蔽"] = (rows.Length - count).ToString();
        stats["高程屏蔽"] = altitudeMasked.ToString();
        stats["变化或标记行"] = changed.ToString();
        if (count > 0)
        {
            stats["最小值 nT"] = Statistic(min);
            stats["最大值 nT"] = Statistic(max);
            stats["平均值 nT"] = Statistic(sum / count);
            if (before != null)
            {
                stats["本步最大绝对变化 nT"] = Statistic(peakChange);
                stats["本步变化 RMS nT"] = Statistic(Math.Sqrt(squares/count));
                if (output.Tool != "igrf") stats["测点正负变号"] = sign.ToString();
            }
        }
    }

    private PointFrame RemoveMainField(ProcessingStep step,PointFrame prior,IgrfModelSet model,StageOutput output,CancellationToken token)
    {
        int count = 0;
        double sum = 0;
        var fields = new FieldModel[rows.Length];
        var points = (CleaningPoint[])prior.Points.Clone();
        for (int i = 0; i < points.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (points[i].Masked) continue;
            fields[i] = Evaluate(rows[i],points[i],model);
            if (!fields[i].Valid) throw new InvalidDataException($"第 {rows[i].Number} 行地磁方向或总场超出范围。");
            points[i] = points[i] with { Field = points[i].Field - fields[i].Tof };
            sum += points[i].Field;
            count++;
        }
        if (count == 0) throw new InvalidDataException("没有可用于计算 IGRF 的测点。");
        OasisRigaiDerivation? derivation = null;
        if (prior.Quantity == "站差")
        {
            double t0 = Value(step,"reference") == "固定 T₀" ? Number(step,"t0") :
                MagneticPreLevelProcessingService.CenteredT0(sum,count);
            for (int i = 0; i < points.Length; i++)
                if (!points[i].Masked) points[i] = points[i] with { Field = points[i].Field + t0 };
            derivation = new(t0,points.Length,points.Length-count,model.SourcePath ?? "",model.SourceSha256 ?? "");
            output.Statistics["T₀ 基准"] = Value(step,"reference");
            output.Statistics["T₀ nT"] = Format(t0);
        }
        output.Statistics["IGRF SHA256"] = model.SourceSha256 ?? "";
        return prior with { Points = points,Fields = fields,Quantity = "调平前异常",Derivation = derivation };
    }

    private static OasisMapOptions LineSettings(ProcessingStep s,OasisMapOptions o) =>
        o with { Spacing = Number(s,"spacing"), Azimuth = Number(s,"azimuth") };
    private static OasisMapOptions GridSettings(ProcessingStep s,OasisMapOptions o) =>
        LineSettings(s,o) with { FirstCell = (int)Number(s,"firstCell"), CellStep = (int)Number(s,"cellStep"),
            LastCell = (int)Number(s,"lastCell"), StripLength = Number(s,"stripLength") };

    private void PointStep(string dir,ProcessingStep step,ProcessingArtifact? parent,OasisMapOptions options,
        IgrfModelSet? model,StageOutput output,CancellationToken token)
    {
        PointFrame? previous = parent == null ? null : ReadFrame(parent,token);
        PointFrame next;
        CleaningFlags[]? flags = null;
        double[]? noise = null;
        switch (step.Tool)
        {
            case "import":
                var (field,quantity) = Selected(step);
                next = Import(rows,Source.Columns,field,quantity,Value(step,"altitudeField"),Source.Channels.ContainsKey("RawMag"),token,output.Warnings);
                // Imported history remains in the cumulative flags, not in this operation's changes.
                flags = next.Flags.Select(f => f & (CleaningFlags.InvalidField | CleaningFlags.Masked)).ToArray();
                output.Warnings.AddRange(Source.Warnings.Except(output.Warnings).ToArray());
                output.Statistics["源表 SHA256"] = Source.Sha256;
                output.Statistics["通道含义"] = quantity;
                output.Statistics["投影"] = Source.Projection.ShortLabel;
                output.Statistics["连续测段"] = Source.LineCount.ToString();
                break;
            case "igrf":
                next = RemoveMainField(step,previous!,model!,output,token);
                break;
            case "microlevel":
                var survey = Survey(previous!,token);
                var points = (CleaningPoint[])previous!.Points.Clone();
                var ids = Enumerable.Range(0,points.Length).Where(i => !points[i].Masked && double.IsFinite(points[i].Field)).ToArray();
                noise = new double[points.Length];
                Array.Fill(noise,double.NaN);
                OasisMapJob.Prepare(dir,survey with { IsLevelled = false },LineSettings(step,options),token,(index,value,n) =>
                {
                    int id = ids[index];
                    points[id] = points[id] with { Field = value };
                    noise[id] = n;
                }, summary => output.Statistics["滤波窗口初筛"] = summary);
                next = previous with { Points = points,Quantity = "已调平异常" };
                output.Statistics["回读核验"] = $"{ids.Length} 点 · dT = miclev";
                break;
            default:
                var result = CleaningEngine.Apply(previous!.Points,step.Tool,step.Parameters,token);
                if (result.Points.Length != rows.Length) throw new InvalidDataException("清理后记录号数量发生变化。");
                flags = result.Flags;
                next = previous with { Points = result.Points,Flags = previous.Flags.Zip(flags,(a,b) => a | b).ToArray() };
                foreach (var (key,value) in result.Statistics) output.Statistics[key] = value;
                output.Warnings.AddRange(result.Warnings);
                bool changed = result.Corrections.Any(x => x != 0);
                if (!changed && (step.Tool is "heading" or "level" or "stitch" or "crossover" or "altitude"
                    || result.Statistics.GetValueOrDefault("本步磁场屏蔽") == "0"))
                    output.Channel = parent!.Channel;
                if (step.Tool == "heading" && Value(step,"confirmed") == "是" && !changed)
                    output.Warnings.Add("本步没有实际改正磁场，沿用输入通道。请核对方向差、支持线组和改正强度。");
                break;
        }
        output.Field = next.Field;
        WriteFrame(dir,next,previous,output,flags,noise,token);
        WriteCurrent(dir,next,output,token);
    }
}
