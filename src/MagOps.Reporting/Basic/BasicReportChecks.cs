using System.Globalization;
using System.Text.RegularExpressions;
using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

public sealed record BasicIssue(string Location, string Message)
{
    public override string ToString() => $"{Location}　{Message}";
}

// Use the same normalised amounts for the tables, the deployment description and the conclusion.
internal sealed class BasicAmounts
{
    public static readonly string[] Keys =
        ["Planned", "Actual", "Main", "MainKm", "Repeat", "RepeatKm", "RepeatPlan", "Tie", "TieKm", "TiePlan", "RepeatRate", "RepeatError"];
    private readonly Dictionary<string, decimal> numbers = [];
    public decimal? this[string key] => numbers.TryGetValue(key, out var value) ? value : null;
    public string Text(string key) => this[key]?.ToString("0.######", CultureInfo.InvariantCulture) ?? "—";
    public string Rate(string actual, string planned) => this[actual] is { } a && this[planned] is > 0
        ? (100m * a / this[planned]!.Value).ToString("0.##", CultureInfo.InvariantCulture) + "%" : "—";
    public BasicAmounts(BasicReportData d, List<BasicIssue> issues)
    {
        foreach (var key in Keys)
        {
            if (d[key].Length == 0) continue;
            bool count = key is "Main" or "Repeat" or "Tie";
            if (!decimal.TryParse(d[key], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                || value > 1_000_000_000 || value < 0 || count && value != decimal.Truncate(value) ||
                !count && decimal.Round(value, 6) != value || key is "Planned" or "Actual" or "Main" && value == 0)
            {
                issues.Add(new(BasicFields.Get(key).Target, "核对数值及单位，不能附带单位文字或负号：" + BasicFields.Get(key).Label));
                continue;
            }
            numbers[key] = value;
        }
        foreach (var prefix in new[] { "Tie", "Repeat" })
        {
            string km = prefix + "Km";
            if (this[prefix] is > 0 && this[km] is null or 0)
                issues.Add(new("表 1-1", "请补充 " + BasicFields.Get(km).Label));
            if (this[prefix] == 0 && this[km] is > 0)
                issues.Add(new("表 1-1", BasicFields.Get(km).Label + " 与零条数冲突"));
        }
    }

    public string LineSummary()
    {
        var result = new List<string>();
        foreach (var (key, label) in new[] { ("Main", "主测线"), ("Repeat", "重复线"), ("Tie", "联络线") })
        {
            if (this[key] is null) continue;
            string length = this[key + "Km"] is > 0 ? $"（{Text(key + "Km")} km）" : "";
            result.Add(label + " " + Text(key) + " 条" + length);
        }
        return string.Join("，", result);
    }
}

public static partial class BasicReportChecks
{
    public static string DisplayMetric(string role, double value)
    {
        string format = role == ReportPlate.Dynamic ? "0.000" : "0.00";
        string result = value.ToString(format, CultureInfo.InvariantCulture);
        return value != 0 && result is "0.000" or "0.00" or "-0.000" or "-0.00" ?
            value.ToString("G3", CultureInfo.InvariantCulture) : result;
    }

    // Template codes and editorial instructions must not pass through the candidate export.
    [GeneratedRegex(@"«[^»\r\n]{1,120}»|\{\{[^}]{1,120}\}\}|〔待补[^〕]*〕|待补|计算参考|待人工|待确认|待核|待填|待提供|待编写|待撰写|待完善|待替换|待插图|(?:^|[【（〔\s])待定(?=$|[】）〕，。\s])|示例图|示例数据|原模板图示|示意图待换|历史样稿|历史名册|历史报告示例|审阅专用|错误[!！]\s*(?:未找到|文档中没有)|Error!\s*(?:Reference|Bookmark|No table)", RegexOptions.IgnoreCase)]
    internal static partial Regex PendingText();

    [GeneratedRegex(@"(?<kind>主测线|重复线|联络线|切割线|联络测线|(?<!检查|重复|联络|切割|主)测线)(?:（检查线）)?(?:数量|数|共计|共|为|计|完成|布设|实测|为数)?\s*(?<number>\d+)\s*条|(?:共计|共|完成了?|布设|实测|合计)\s*(?<number>\d+)\s*条\s*(?<kind>主测线|测线|重复线|联络线|切割线)")]
    private static partial Regex Numbers();
    [GeneratedRegex(@"(?:实际完成面积|完成测量面积|完成面积|完成\s*1\s*[:：]\s*\d+\s*(?:无人机)?(?:航空磁测|航磁测量)(?:工作)?)(?:为|共|约|达)?\s*(?<number>\d+(?:\.\d+)?)\s*(?:km2|km²|平方千米|平方公里)", RegexOptions.IgnoreCase)]
    private static partial Regex Areas();
    [GeneratedRegex(@"(?:面积完成率|工作面积完成率|测区面积完成率)(?:为|达|约为)?\s*(?<rate>\d+(?:\.\d+)?)\s*[%％]")]
    private static partial Regex AreaRates();
    [GeneratedRegex(@"(?:原设计|设计|计划|原定|拟)(?:布设|安排|数量为|全区|共计|共|含)?\s*$")]
    private static partial Regex DesignPrefix();

    [GeneratedRegex(@"(?:总均方根误差|总均方误差)(?:为|约为|为±)?\s*±?\s*(?<rms>\d+(?:\.\d+)?)\s*nT|(?:重复线)?检查率(?:为|达)?\s*(?<rate>\d+(?:\.\d+)?)\s*[%％]", RegexOptions.IgnoreCase)]
    private static partial Regex Precision();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:[A-Za-z]:[\\/]|file:/+|\\\\[^\\/\s]+[\\/])", RegexOptions.IgnoreCase)]
    private static partial Regex LocalPath();

    [GeneratedRegex(@"(?:参与计算的交点|参加计算的交点|交点计算数|有效交点数)(?:共计|为|共|计)?\s*(?<count>\d+)\s*个|(?:交点差值均方根|交叉点差值均方根)(?:约为|为)?\s*(?<value>[+-]?\d+(?:\.\d+)?)\s*nT", RegexOptions.IgnoreCase)]
    private static partial Regex CrossingNumbers();

    [GeneratedRegex(@"(?<area>[a-zA-Z]{3,})\s*(?<kind>铁|金|银|铜|锡|锰|镍|钼|锂|铅锌|稀土)矿")]
    private static partial Regex Mine();

    private static void CheckMine(BasicReportData d, string text, string where, List<BasicIssue> issues)
    {
        var title = Mine().Match(d["Title"]);
        if (!title.Success) return;
        foreach (Match m in Mine().Matches(text))
            if (string.Equals(title.Groups["area"].Value, m.Groups["area"].Value, StringComparison.OrdinalIgnoreCase)
                && title.Groups["kind"].Value != m.Groups["kind"].Value)
                issues.Add(new(where, $"“{m.Value}”与报告题名“{title.Value}”矿种不一致，请核定项目名称。"));
    }

    public static IReadOnlyList<BasicIssue> CheckText(BasicReportData d, string text, string location)
    {
        var issues = new List<BasicIssue>();
        var a = new BasicAmounts(d, []);
        if (LocalPath().IsMatch(text)) issues.Add(new(location, "包含本机或网络文件路径。请用资料名称、图号或附件号替代绝对路径。"));
        var token = PendingText().Match(text);
        if (token.Success) issues.Add(new(location, "仍有待处理内容：" + token.Value));
        foreach (Match m in Numbers().Matches(text))
        {
            if (DesignPrefix().IsMatch(text[Math.Max(0, m.Index - 12)..m.Index])) continue;
            string key = m.Groups["kind"].Value switch { "重复线" => "Repeat", "主测线" or "测线" => "Main", _ => "Tie" };
            if (a[key] is { } n && decimal.TryParse(m.Groups["number"].Value, out var actual) && actual != n)
                issues.Add(new(location, $"“{m.Value}”与采用字典的{BasicFields.Get(key).Label} {a.Text(key)} 不符"));
        }
        foreach (Match m in Areas().Matches(text))
            if (a["Actual"] is { } area && decimal.TryParse(m.Groups["number"].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value) && value != area)
                issues.Add(new(location, $"“{m.Value}”与采用的完成面积 {a.Text("Actual")} km² 不符"));
        if (a["Planned"] is > 0 && a["Actual"] is { } measured)
        {
            decimal rate = 100 * measured / a["Planned"]!.Value;
            foreach (Match m in AreaRates().Matches(text))
                if (decimal.TryParse(m.Groups["rate"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                    && decimal.Round(rate, Math.Min((int)value.Scale, 2), MidpointRounding.AwayFromZero) !=
                        decimal.Round(value, Math.Min((int)value.Scale, 2), MidpointRounding.AwayFromZero))
                    issues.Add(new(location, $"“{m.Value}”与表 1-1 的面积完成率 {a.Rate("Actual", "Planned")} 不符"));
        }
        foreach (Match m in Precision().Matches(text))
        {
            string key = m.Groups["rms"].Success ? "RepeatError" : "RepeatRate";
            if (a[key] is { } n && decimal.TryParse(m.Groups[key == "RepeatError" ? "rms" : "rate"].Value,
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && n != value)
                issues.Add(new(location, $"“{m.Value}”与{BasicFields.Get(key).Label} {a.Text(key)} 不符"));
        }
        if (d.CrossingSelection is { } crossing &&
            (text.Contains("交点", StringComparison.Ordinal) || text.Contains("交叉点", StringComparison.Ordinal)))
        {
            CrossingStats? stats = null;
            foreach (Match m in CrossingNumbers().Matches(text))
            {
                stats ??= crossing.Stats();
                if (m.Groups["count"].Success)
                {
                    if (!int.TryParse(m.Groups["count"].Value, out int n) || n != stats.Used)
                        issues.Add(new(location, $"“{m.Value}”与采用的交点计算数 {stats.Used} 个不符"));
                }
                else if (decimal.TryParse(m.Groups["value"].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal read) &&
                    decimal.TryParse(ReportCrossingSelection.Format(stats.RmsNt), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal rms) &&
                    (read < 0 || read == 0 && rms != 0 || decimal.Round(rms, Math.Min((int)read.Scale, 6), MidpointRounding.AwayFromZero) !=
                        decimal.Round(read, 6, MidpointRounding.AwayFromZero)))
                    issues.Add(new(location, $"“{m.Value}”与交点差值均方根 {ReportCrossingSelection.Format(stats.RmsNt)} nT 不符"));
            }
        }
        CheckMine(d, text, location, issues);
        return issues;
    }

    internal static void Validate(BasicReportData d, BasicAmounts a, List<BasicIssue> issues)
    {
        void Issue(string location, string message) => issues.Add(new(location, message));
        foreach (var f in BasicFields.All)
        {
            if (f.Required && d[f.Key].Length == 0 && !(f.Key == "RepeatBasis" && a["Repeat"] == 0)) Issue(f.Target, "待补 " + f.Label);
            if (d[f.Key].Length > 0) issues.AddRange(CheckText(d, d[f.Key], f.Label));
        }
        if (a["MainKm"] == 0 && a["Main"] > 0)
            Issue("表 1-1", "主测线条数大于零，但实测长度为零。长度未核定时请留空。");
        if (a["RepeatRate"] is > 100 or 0 && a["Repeat"] > 0)
            Issue("总精度评价", "请核对重复线检查率的百分比及所用分母");
        if (d["Scale"].Length != 0 && !Regex.IsMatch(d["Scale"], @"^1\s*[:：]\s*[1-9]\d*$"))
            Issue("比例尺", "请按 1:5000 格式填写实际比例尺");
        var corners = d.Corners;
        if (corners.Count == 0) Issue("第一章工作范围", "缺少 WGS 84 工作范围拐点");
        foreach (var g in corners.GroupBy(c => c.Block.Trim()))
        {
            if (!g.Any(c => c.Ring == 1)) Issue("工作范围", g.Key + " 缺少外环");
            if (g.Key.Length == 0 && corners.Select(c => c.Block.Trim()).Distinct().Count() > 1)
                Issue("工作范围", "多区块需逐一命名");
            foreach (var ring in g.GroupBy(c => c.Ring))
            {
                if (ring.Key < 1 || ring.Select(c => (c.Longitude, c.Latitude)).Distinct().Count() < 3 ||
                    ring.Any(c => string.IsNullOrWhiteSpace(c.Name) ||
                        c.Longitude is null or < -180 or > 180 || c.Latitude is null or < -90 or > 90) ||
                    ring.Select(c => c.Name.Trim()).Distinct().Count() != ring.Count())
                {
                    Issue("工作范围", $"{g.Key} 第 {ring.Key} 环需至少三处有效坐标，拐点编号不能缺失或重复");
                    continue;
                }
                var closed = ring.Select(c => new GeoCoordinate(c.Longitude!.Value, c.Latitude!.Value)).ToList();
                if (closed[0] != closed[^1]) closed.Add(closed[0]);
                var audit = SpatialGeometryService.AuditGeometry(new() { Type = "Polygon", Coordinates = closed });
                if (audit.Errors.Count != 0 || audit.SelfIntersections > 0 || audit.DuplicatePoints > 0)
                    Issue("工作范围", $"{g.Key} 第 {ring.Key} 环有重复点、自交或异常坐标，请检查拐点顺序。");
            }
        }
        if (d.People.Count == 0 || d.People.Any(p => Empty(p.Name) || Empty(p.Job)))
            Issue("表 2-1", "请核对参加人员姓名及项目岗位");
        static string Name(string name) => Regex.Replace(name, @"\s+", "");
        var leaders = d.People.Where(p => p.Job.Trim() is "项目负责" or "项目负责人").Select(p => Name(p.Name)).ToArray();
        var signed = d["Leader"].Split(['、', '，', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Name);
        if (leaders.Length > 0 && d["Leader"].Length > 0 && !leaders.ToHashSet().SetEquals(signed))
            Issue("扉页与项目人员", "项目负责人与人员表的项目负责姓名不符，请核对署名及岗位");
        if (d.Instruments.Count == 0 || d.Instruments.Any(e => Empty(e.Kind) || Empty(e.Model) || Empty(e.Description)))
            Issue("仪器设备", "请列出采用的设备类别、型号和性能或使用条件");
        if (d.Lines.Any(l => Empty(l.Line)) || d.Lines.GroupBy(l => (l.Block.Trim(), l.Line.Trim())).Any(g => g.Count() > 1))
            Issue("逐线质量", "测线号缺失或同一区块内重复，请分清区块与航段");
        if (d.Lines.Where(l => l.MotherId.Length > 0).GroupBy(l => (l.Block.Trim(), l.MotherId.Trim())).Any(g => g.Count() > 1))
            Issue("逐线质量", "同一区块内母线身份重复，请核对名称、版本和统计范围。");
        foreach (var line in d.Lines)
        {
            if (line.Offset < 0 || line.MaxOffset < 0 || line.Noise < 0 || line.Height <= 0 ||
                line.Offset > line.MaxOffset || line.OffsetPoints < 0 || line.HeightPoints < 0 || line.Windows < 0 ||
                line.Offset != null && line.OffsetPoints == 0 || line.Height != null && line.HeightPoints == 0 ||
                line.Noise != null && line.Windows == 0)
                Issue("逐线质量", $"{line.Block} {line.Line} 数值范围、最大值或有效样本数需要核对");
        }
        ReportTrialRecord.Validate(d, issues);
        ReportMetricRecord.Validate(d, issues);
        if (d.Lines.Any(l => l.NoiseReference && l.Noise != null))
            Issue("逐线质量", "动态噪声包含参考值，请复核原始磁通道、采样节律、窗口和算法口径。");
        if (a["Main"] is { } main && d.Lines.Count > 0 && main != d.Lines.Count)
            Issue("逐线质量", $"逐线记录 {d.Lines.Count} 条，主测线 {main} 条。请核实采用范围");
        if (a["Repeat"] is { } repeat && repeat != d.Repeats.Count)
            Issue("表 2-2", $"检查线表列出 {d.Repeats.Count} 条重复线，工作量表采用 {repeat} 条");
        if (a["Repeat"] is > 0)
        {
            if (a["RepeatError"] is null) Issue("表 2-2", "缺少已核定的总均方根误差，不能对逐线误差作简单平均");
            if (a["RepeatRate"] is null) Issue("总精度评价", "请核定检查率及其分母，不能用面积完成率代替");
        }
        if (a["Repeat"] == 0 && (a["RepeatError"] != null || a["RepeatRate"] > 0))
            Issue("总精度评价", "重复线数量为零，请清除无对应依据的精度或检查率");
        foreach (var g in d.DesignLines.GroupBy(p => p.Kind))
        {
            if (g.Key is not (ReportLineDesign.Tie or ReportLineDesign.Repeat) || g.Any(l => Empty(l.Id) || Empty(l.Name)
                || Empty(l.Version) || l.LengthKm is null or <= 0 || l.ExtensionKm < 0
                || l.Basis is not (ReportLineDesign.Inside or ReportLineDesign.IncludingExtension or ReportLineDesign.Mother)
                || l.AdoptedKm == null) || g.GroupBy(l => l.Id).Any(v => v.Count() > 1) ||
                g.Select(l => l.Version).Distinct().Count() != 1 || g.Select(l => l.Basis).Distinct().Count() != 1)
                Issue("检查线设计", g.Key + " 设计线身份、版本或长度口径有冲突");
            if (g.Any(l => l.ReferenceOnly)) Issue("检查线设计", g.Key + " 设计尚为参考，请使用本工区已保存且来源可核实的版本");
            string key = g.Key == ReportLineDesign.Tie ? "TiePlan" : "RepeatPlan";
            if (a[key] is not { } totalKm || Math.Abs((double)totalKm - g.Sum(l => l.AdoptedKm ?? 0)) > 0.00000051)
                Issue("检查线设计", g.Key + " 逐线设计段合计与表 1-1 设计长度不一致");
        }
        foreach (var r in d.Repeats)
        {
            if ((r.DesignId.Length > 0 || d.DesignLines.Any(l => l.Kind == ReportLineDesign.Repeat)) &&
                !d.DesignLines.Any(l => l.Kind == ReportLineDesign.Repeat && l.Id == r.DesignId))
                Issue("检查线设计", r.Name + " 缺少与本次采用版本相符的重复线设计 ID");
        }
        d.RepeatSelection?.Check(d, issues);
        if (d.RepeatSelection == null && d.Evidence.Any(e => e.Role == BasicRepeatBatch.SourceRole))
            Issue("表 2-2", "点对明细的采用记录不完整，请撤下来源或重新引用配对表。");
        if (d.Repeats.GroupBy(r => r.Name.Trim()).Any(g => g.Count() > 1))
            Issue("表 2-2", "配对名重复，请区分实际测段");
        foreach (var r in d.Repeats)
        {
            if (Empty(r.Name) || r.Used is null or <= 0 || r.Removed is null or < 0 || r.Total is null or <= 0 ||
                (long?)r.Used + r.Removed != r.Total || r.Km is null or <= 0 || r.Error is null or < 0)
                Issue("表 2-2", $"请核对 {r.Name} 的距离、误差和点数。总点数应为计算点数加剔除点数");
            if (r.ReferenceOnly) Issue("表 2-2", r.Name + " 仍是计算参考，须核实实测通道和改正版本");
        }
        if (d.Repeats.Count > 0 && d.Repeats.All(r => r.Km != null) && a["RepeatKm"] is { } total &&
            Math.Abs(d.Repeats.Sum(r => r.Km ?? 0) - (double)total) > 0.0051 * (d.Repeats.Count + 1))
            Issue("表 2-2", "逐线距离合计与表 1-1 重复线长度不一致，请核对设计长度与实际长度的取值口径");
        if (d.MapRecords.GroupBy(r => r.Block.Trim()).Any(g => g.Count() > 1))
            Issue("成图批次", "同一区块引用了多组成图记录，请核对处理版本");
        foreach (var record in d.MapRecords)
        {
            var plates = d.Plates.Where(p => p.Block == record.Block && p.Role is ReportPlate.Field or ReportPlate.Pole or
                    ReportPlate.Equator or ReportPlate.First or ReportPlate.Second).ToList();
            if (plates.Count < 3 || plates.Any(p => p.Batch != record.Batch) || Empty(record.Description) || Empty(record.Mapping) ||
                !d.Evidence.Any(e => e.Path == record.Path && e.Sha256 == record.Sha256))
                Issue("成图批次", record.Block + " 的图件、处理记录或来源登记不完整，请重新引用成图清单");
        }
        foreach (var p in d.Plates)
        {
            if (!ReportPlate.Roles.Contains(p.Role)) Issue("图件", "未知图件用途：" + p.Role);
            if (p.ReferenceOnly) Issue(p.Role + (Empty(p.Block) ? "" : " · " + p.Block), "当前为参考图，请核对后采用或移除");
            if (Regex.IsMatch(p.Caption, @"^\s*图\s*[0-9]+\s*[-－—]\s*[0-9]+"))
                Issue("图件", p.Caption + " 已含图号，请只保留题名，图号由装配程序生成");
            if (BasicReportAdoption.StalePlate(d, p))
                Issue("图件", p.Role + " " + p.Block + " 所用边界、实测记录或试验选择已有变化，请按当前资料重绘或另选图件。");
            if (Empty(p.Batch)) Issue(p.Role, "图件未标明批次或来源：" + Path.GetFileName(p.Path));
        }
        foreach (var r in d.Evidence)
        {
            if (!Empty(r.Path)) CheckMine(d, Path.GetFileName(r.Path), "采用来源", issues);
            if (Empty(r.Path) || Empty(r.Role) || Empty(r.Sha256))
                Issue("采用来源", Empty(r.Role) ? "文件、用途及采用时指纹应完整" :
                    r.Role + " 的文件路径或指纹不完整，请核实后重新登记。");
        }
    }
    private static bool Empty(string value) => string.IsNullOrWhiteSpace(value);
}
