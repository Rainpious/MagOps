using System.Globalization;
using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    private static string Format(double x) => x.ToString("R", CultureInfo.InvariantCulture);
    private static string Value(ProcessingStep s, string key) => s.Parameters.TryGetValue(key, out var value)
        ? value.Trim() : ProcessingCatalog.Get(s.Tool).Parameters.Single(p => p.Key == key).Default;

    private static double Number(ProcessingStep step, string key, double min = -1e20, double max = 1e20, bool integer = false)
    {
        string v = Value(step, key);
        if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            || !double.IsFinite(n) || n < min || n > max || (integer && n != Math.Truncate(n)))
            throw new InvalidDataException($"{ProcessingCatalog.Get(step.Tool).Parameters.Single(p => p.Key == key).Label} 应为 {min:G} 至 {max:G} 的有效{(integer ? "整数" : "数值")}。");
        return n;
    }

    private static string Infer(string field) => SurveyMagneticColumns.Name(field).ToLowerInvariant() switch
    {
        "dt" or "miclev" or "rmimicrolevellednt" or "rmilevellednt" or "rmifinalnt" => "已调平异常",
        "dtgz" or "rmiprelevelnt" or "rmiigrfcorrectednt" => "调平前异常",
        "roverbasedifferencent" or "rigai" => "站差",
        "mag" or "rawmagnt" or "magraw" or "tmirawnt" or "tmicleanednt" or "tmi" or "原始观测" => "原始总场",
        "tmidiurnalcorrectednt" => "日变校正总场",
        "gridsampledrmint" => "网格回采异常",
        _ => "自动"
    };
    private static string InputChannel(string quantity) => quantity switch
    {
        "原始总场" => "TmiRawNt", "站差" => "RoverBaseDifferenceNt", "日变校正总场" => "TmiDiurnalCorrectedNt",
        "调平前异常" => "RmiPreLevelNt", "已调平异常" => "RmiFinalNt",
        "网格回采异常" => "GridSampledRmiNt",
        _ => throw new InvalidDataException("请选择输入列的物理含义。原始总场需先完成日变校正。")
    };

    private (string Field, string Quantity) Selected(ProcessingStep step)
    {
        string field = Value(step, "field");
        if (field is "" or "自动") field = Source.Field;
        field = Source.Fields.LastOrDefault(f => f.Equals(field, StringComparison.OrdinalIgnoreCase)) ??
            throw new InvalidDataException($"源表没有可用的磁场列 {field}。");
        string quantity = Value(step, "quantity");
        if (quantity is "" or "自动") quantity = field == Source.Field ? Source.RecordedQuantity ?? Infer(field) : Infer(field);
        return (field, quantity);
    }

    public ProcessingPlan CreatePlan(string template, OasisMapOptions options, string? field = null, string? quantity = null)
    {
        var plan = new ProcessingPlan { Name = template switch
        {
            "A" => "A · 原流程基准", "B" => "B · 方向改正", "C" => "C · 邻线直接调平",
            "D" => "D · 方向改正与残差调平", _ => throw new InvalidDataException("请选择 A、B、C 或 D 方案。")
        }};
        ProcessingStep Add(string tool)
        {
            var s = ProcessingCatalog.Create(tool);
            void Set(string key, double value) { if (s.Parameters.ContainsKey(key)) s.Parameters[key] = Format(value); }
            Set("spacing", options.Spacing);
            Set("azimuth", options.Azimuth);
            Set("firstCell", options.FirstCell);
            Set("lastCell", options.LastCell);
            Set("cellStep", options.CellStep);
            Set("stripLength", options.StripLength);
            Set("passes", options.HanningPasses);
            Set("amplitude", options.RtpAmplitudeInclination);
            Set("threshold", options.ReductionInclinationThreshold);
            Set("maxSpacingM", options.Spacing * 1.6);
            plan.Steps.Add(s);
            return s;
        }

        var input = Add("import");
        input.Parameters["field"] = field ?? Source.Field;
        input.Parameters["quantity"] = quantity ?? "自动";
        string kind = Selected(input).Quantity;
        if (kind == "网格回采异常")
        {
            plan.Name = template + " · 回采值与母网格核验";
            Add("grid");
            return plan;
        }
        if (kind == "原始总场")
        {
            plan.Name = template switch
            {
                "A" => "A · 总场诊断", "B" => "B · 总场方向差", "C" => "C · 总场测点检查",
                _ => "D · 测点检查和方向差"
            };
            Add("invalid");
            if (template is "C" or "D")
            {
                Add("stationary");
                Add("spike");
                Add("altitude");
            }
            if (template is "B" or "D") Add("heading");
            return plan;
        }
        if (kind is "站差" or "日变校正总场") Add("igrf");
        if (template is "B" or "D") Add("heading");
        // C and D need the same strength to isolate the effect of heading correction.
        if (template is "C" or "D") Add("level");
        if (kind is not ("已调平异常" or "网格回采异常")) Add("microlevel");
        Add("grid");
        Add("hanning");
        Add("reduce");
        foreach (double height in options.Heights.Distinct().Order())
        {
            // The legacy 0 m display is an alias of hn. No continuation or FFT occurs there.
            if (height != 0) Add("up").Parameters["height"] = Format(height);
            Add("dz1");
            Add("dz2");
        }
        return plan;
    }

    private static IEnumerable<(int First,int Last)> Ranges(string text,int total)
    {
        foreach (string range in text.Split([',','，',';','；','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = range.Split('-',StringSplitOptions.TrimEntries);
            if (pair.Length > 2 || !int.TryParse(pair[0],out int first) || !int.TryParse(pair[^1],out int last)
                || first <= 0 || last < first || last > total)
                throw new InvalidDataException($"保护行 {range} 无效。首条数据为 1，最多 {total} 行。");
            yield return (first,last);
        }
    }

    private void ValidateParameters(ProcessingStep s, ToolDefinition t)
    {
        if (s.Parameters is null || s.Parameters.Any(kv => kv.Value is null || !t.Parameters.Any(p => p.Key == kv.Key)))
            throw new InvalidDataException("参数与工具版本不匹配，请检查方案。");
        foreach (var p in t.Parameters)
            if (p.Choices is { } choices && !choices.Contains(Value(s, p.Key)))
                throw new InvalidDataException($"{p.Label} 选项无效。");
        switch (s.Tool)
        {
            case "grid":
                _ = Ranges(Value(s,"protectedRows"),rows.Length).Count();
                if (Value(s,"sourceGrd") is { Length: >0 } path)
                {
                    if (Value(s,"holdoutLines").Length > 0) throw new InvalidDataException("引用既有母网格时不能重新留线插值，请清空留出线号。");
                    if (!Path.IsPathFullyQualified(path) || !File.Exists(path) ||
                        Path.GetExtension(path).ToLowerInvariant() is not (".grd" or ".zip"))
                        throw new InvalidDataException("请指定本地 GRD 或包含唯一 GRD 的 ZIP 文件完整路径。");
                    break;
                }
                var cell = Number(s,"firstCell",1,1000000,true);
                Number(s,"lastCell",cell,1000000,true);
                Number(s,"cellStep",1,1000000,true);
                Number(s,"stripLength",1e-6);
                goto case "microlevel";
            case "microlevel":
                Number(s,"spacing",1e-6);
                if (Number(s,"azimuth",0,180) >= 180) throw new InvalidDataException("测线方位角应小于 180°。");
                break;
            case "igrf": Number(s,"t0"); break;
            case "area": Number(s,"size",1e-9,1e15,Value(s,"unit") == "格"); break;
            case "clip": ClipRegion.Parse(s.Parameters); break;
            case "hanning": Number(s,"passes",1,100,true); break;
            case "reduce": Number(s,"threshold",0,90); goto case "rtp";
            case "rtp": Number(s,"amplitude",-90,90); break;
            case "up": Number(s,"height",0.000001,100000); break;
        }
    }

    private static void CheckShape(ProcessingPlan plan)
    {
        if (plan.Version != 1 || plan.Steps == null || plan.Steps.Count is < 1 or > 512)
            throw new InvalidDataException("无法读取方案。请检查方案版本和步骤数量。");
        if (plan.Steps.Any(s => s == null || string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Tool))
            || plan.Steps.Select(s => s.Id).Distinct().Count() != plan.Steps.Count)
            throw new InvalidDataException("步骤编号缺失或重复。");
        if (plan.Steps[0].Tool != "import" || !plan.Steps[0].Enabled || plan.Steps.Count(s => s.Tool == "import") != 1)
            throw new InvalidDataException("第一步必须是唯一已启用的输入测点。");
    }

    public ProcessingNode[] Validate(ProcessingPlan plan)
    {
        CheckShape(plan);
        var byId = plan.Steps.ToDictionary(s => s.Id);
        var resolved = new Dictionary<string, ProcessingNode>();
        var visiting = new HashSet<string>();
        var ancestry = new Dictionary<string, HashSet<string>>();
        var kinds = new Dictionary<string, string>();
        ProcessingNode Resolve(ProcessingStep s)
        {
            if (resolved.TryGetValue(s.Id, out var known)) return known;
            string? parent = s.SourceId;
            string label = s.Tool;
            bool grid = ProcessingCatalog.IsGrid(s.Tool);
            ProcessingNode Error(string text) => new(s.Id, parent, label, "", "", grid, text);
            if (!visiting.Add(s.Id)) return Error("存在循环引用。");
            try
            {
                var t = ProcessingCatalog.Get(s.Tool);
                label = t.Label;
                if (!s.Enabled) return resolved[s.Id] = new(s.Id, null, label, "", "", grid);
                ValidateParameters(s, t);
                string channel, unit = "nT", warning = "", kind;
                var path = new HashSet<string>();
                if (s.Tool == "import")
                {
                    if (parent != null) throw new InvalidDataException("输入测点不能引用后续步骤。");
                    var selected = Selected(s);
                    kind = selected.Quantity;
                    string canonical = SurveyMagneticColumns.Name(selected.Field);
                    var standard = Infer(canonical);
                    if (selected.Field == Source.Field && Source.RecordedQuantity is { } recorded && kind != recorded)
                        throw new InvalidDataException($"有效测点表记录为“{recorded}”，不能改为其他物理量。");
                    if (standard != "自动" && standard != kind &&
                        (canonical.EndsWith("Nt",StringComparison.OrdinalIgnoreCase) ||
                         canonical.Equals("miclev",StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException($"标准通道 {selected.Field} 表示“{standard}”，不能改为其他物理量。");
                    if ((selected.Field != Source.Field || Source.RecordedQuantity == null) &&
                        SurveyMagneticColumns.NeedsReview(Source.Csv,selected.Field,Source.Columns) && Value(s,"quantity") is "自动" or "")
                        throw new InvalidDataException($"文件名或回采列提示可能为处理成果，请先明确 {selected.Field} 的含义，再按当前通道新建流程。");
                    channel = selected.Field == Source.Field && Source.RecordedChannel is { } declared ? declared :
                        SurveyMagneticColumns.SpecificChannel(canonical,kind) ?? InputChannel(kind);
                    if ((selected.Field == Source.Field && Source.HasHeadingCorrection) ||
                        canonical.EndsWith("HeadingCorrectedNt",StringComparison.OrdinalIgnoreCase))
                        path.Add("heading");
                    string altitude = Value(s,"altitudeField");
                    if (altitude is not ("" or "自动") && SurveyTableChannels.Find(Source.Columns, altitude) < 0)
                        throw new InvalidDataException("未找到所选海拔列。");
                    if (canonical.Equals("rigai", StringComparison.OrdinalIgnoreCase) && Source.RecordedQuantity == null && Value(s,"quantity") == "自动")
                        warning = "按站差解释 rigai。若为网格回采值，请指定通道含义。";
                    if (kind == "网格回采异常") warning = "网格回采值仅用于对照，再成网会有差异。";
                    if (kind == "原始总场") warning = "当前为原始总场。完成日变校正前仅供测点清理和方向差诊断。";
                }
                else
                {
                    if (parent == null)
                    {
                        var previous = plan.Steps.TakeWhile(p => p.Id != s.Id).Where(p => p.Enabled).Reverse();
                        if (s.Tool is "up" or "dz1" or "dz2")
                            previous = previous.Where(p => p.Tool is not ("dz1" or "dz2") && (s.Tool != "up" || p.Tool != "up"));
                        parent = previous.FirstOrDefault()?.Id;
                    }
                    if (parent == null || !byId.TryGetValue(parent, out var source))
                        throw new InvalidDataException("指定的输入步骤不存在，请重新选择。");
                    if (!source.Enabled) throw new InvalidDataException("指定的输入已停用，请重新选择。");
                    var prior = Resolve(source);
                    if (prior.Error.Length != 0)
                        throw new InvalidDataException(prior.Error.Contains("循环") ? "存在循环引用。" : $"上游“{prior.Label}”需要调整。");
                    path.UnionWith(ancestry[parent]);
                    kind = kinds[parent];
                    bool needsGrid = grid && s.Tool != "grid";
                    if (prior.IsGrid != needsGrid)
                        throw new InvalidDataException(needsGrid ? "需要网格，请先网格化或指定网格输入。" : "需要测点，请在网格化前执行或指定测点输入。");
                    if (needsGrid && prior.Unit != "nT" && s.Tool is not ("area" or "hanning" or "clip"))
                        throw new InvalidDataException("请选择单位为 nT 的磁场网格，不能串接垂向导数。");
                    unit = prior.Unit;
                    if (kind == "网格回采异常" && !grid)
                        throw new InvalidDataException("网格回采值只能核验成品，不能作为实测点进行清理、调平或重复改正。");
                    if (s.Tool == "grid")
                    {
                        bool useOriginal = Value(s,"sourceGrd").Length > 0;
                        if (kind != "网格回采异常" && useOriginal)
                            throw new InvalidDataException("引用母网格时，输入通道请明确选为网格回采异常。");
                        if (useOriginal) label = "核验并引用母网格";
                        else if (kind == "网格回采异常") warning = "再成网结果仅供对照，不可采用或导出正式图件。";
                    }
                    if (kind == "原始总场" && s.Tool is "igrf" or "grid" or "level" or "microlevel" or "stitch" or "crossover")
                        throw new InvalidDataException("请先完成日变校正，原始总场不能直接作为磁异常。");
                    if (kind == "原始总场" && s.Tool == "heading" && Value(s,"confirmed") == "是")
                        throw new InvalidDataException("原始总场仅支持方向诊断，请在日变校正后应用改正。");
                    bool beforeIgrf = kind is "站差" or "日变校正总场";
                    if (s.Tool == "igrf" && !beforeIgrf) throw new InvalidDataException("异常或回采值不能再次扣除 IGRF。");
                    if (beforeIgrf && s.Tool is "grid" or "microlevel" or "level" or "stitch" or "crossover")
                        throw new InvalidDataException("请先按当前有效点计算 IGRF 与异常基准。");
                    if (s.Tool == "microlevel" && kind is "已调平异常" or "网格回采异常")
                        throw new InvalidDataException("已有调平成果或回采结果，不能重复微调平。");
                    if (s.Tool is "reduce" or "rtp" or "rte" && path.Overlaps(["reduce","rtp","rte"]))
                        throw new InvalidDataException("当前分支已经化极或化赤，请另选原始磁场网格。");
                    if (s.Tool == "heading" && Value(s,"confirmed") == "是" && path.Contains("heading"))
                        throw new InvalidDataException("源表或当前分支已有方向改正，不能重复应用。可以仅估计剩余方向差。");
                    if (s.Tool == "heading" && Value(s, "confirmed") != "是")
                        warning = "当前只估计方向差，未应用改正。";
                    if (s.Tool == "grid" && kind == "调平前异常") warning = "将直接网格化，不追加微调平。";
                    if (s.Tool == "altitude" && path.Contains("igrf")) warning = "此处修改高程不会重算先前的 IGRF。";
                    if (s.Tool == "igrf") kind = "调平前异常";
                    if (s.Tool == "microlevel") kind = "已调平异常";
                    if (s.Tool == "up") label += " " + Value(s,"height") + " m";
                    if (s.Tool == "dz1") unit = "nT/m";
                    if (s.Tool == "dz2") unit = "nT/m²";
                    string prefix = kind is "日变校正总场" or "原始总场" ? "Tmi" : "Rmi";
                    channel = s.Tool switch
                    {
                        "igrf" => kinds[parent] == "日变校正总场" ? "RmiIgrfCorrectedNt" : "RmiPreLevelNt",
                        "microlevel" => "RmiMicrolevelledNt", "grid" => "RmiGrid",
                        "hanning" => "RmiHanningGrid", "area" or "clip" => "RmiCleanedGrid",
                        "reduce" => "RtpGrid/RteGrid", "rtp" => "RtpGrid", "rte" => "RteGrid",
                        "up" => "UpwardContinuedGrid", "dz1" => "FirstVerticalDerivativeGrid", "dz2" => "SecondVerticalDerivativeGrid",
                        "altitude" => prior.Channel, _ when kind == "站差" => "RoverBaseDifferenceNt",
                        "heading" when Value(s,"confirmed") != "是" => prior.Channel,
                        "heading" => prefix + "HeadingCorrectedNt",
                        "level" or "crossover" or "stitch" => prefix + "LevelledNt",
                        _ => prefix + "CleanedNt"
                    };
                }
                if (s.Tool != "heading" || Value(s,"confirmed") == "是") path.Add(s.Tool);
                ancestry[s.Id] = path;
                kinds[s.Id] = kind;
                return resolved[s.Id] = new(s.Id, parent, label, channel, unit, grid, Warning: warning);
            }
            catch (InvalidDataException e) { return resolved[s.Id] = Error(e.Message); }
            finally { visiting.Remove(s.Id); }
        }
        return plan.Steps.Select(Resolve).ToArray();
    }
}
