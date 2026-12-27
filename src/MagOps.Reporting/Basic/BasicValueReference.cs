using System.Globalization;

namespace MagOps.Reporting;

// These references are inserted explicitly. Free-form numbers in an author's text
// are never changed by a pattern match.
public sealed record BasicValueReference(string Group, string Name, string Field, string Unit = "")
{
    public string Mark => "〔值·" + Name + "〕";
    public string Label => Name + (Unit.Length == 0 ? "" : "（" + Unit + "）");
    public static IReadOnlyList<BasicValueReference> All { get; } = new BasicValueReference[]
    {
        new("项目与署名","项目名称","Title"), new("项目与署名","工作区","Area"), new("项目与署名","委托单位","Client"),
        new("项目与署名","编写单位","Organization"), new("项目与署名","编写人","Author"),
        new("项目与署名","项目负责","Leader"), new("项目与署名","单位负责","Director"),
        new("项目与署名","提交日期","Date"), new("项目与署名","比例尺","Scale"),
        new("工作量","设计面积","Planned","km²"), new("工作量","完成面积","Actual","km²"),
        new("工作量","面积完成率","Completion","%"), new("工作量","主测线数","Main","条"),
        new("工作量","主测线长度","MainKm","km"), new("工作量","重复线数","Repeat","条"),
        new("工作量","重复线设计长度","RepeatPlan","km"), new("工作量","重复线实测长度","RepeatKm","km"),
        new("工作量","联络线数","Tie","条"), new("工作量","联络线设计长度","TiePlan","km"),
        new("工作量","联络线实测长度","TieKm","km"),
        new("质量统计","交点计算数","CrossUsed","个"), new("质量统计","交点差值均方根","CrossRms","nT"),
        new("质量统计","重复线检查率","RepeatRate","%"), new("质量统计","总均方根误差","RepeatError","nT"),
        new("质量统计","逐线偏航距等权平均","OffsetMean","m"), new("质量统计","最大偏航距","OffsetMax","m"),
        new("质量统计","逐线飞高等权平均","HeightMean","m"), new("质量统计","逐线动态噪声等权平均","NoiseMean","nT")
    };

    internal string Display(BasicReportData data, BasicAmounts amounts)
    {
        string value;
        if (Field is "CrossUsed" or "CrossRms")
        {
            if (data.CrossingSelection is not { } crossing) return "";
            var stats = crossing.Stats();
            value = Field == "CrossUsed" ? stats.Used.ToString(CultureInfo.InvariantCulture) : ReportCrossingSelection.Format(stats.RmsNt);
            return value + " " + Unit;
        }
        if (Field == "Completion") return amounts.Rate("Actual", "Planned") is "—" ? "" : amounts.Rate("Actual", "Planned");
        if (Field is "OffsetMean" or "HeightMean" or "NoiseMean" or "OffsetMax")
        {
            double?[] values = data.Lines.Select(l => Field switch
            {
                "OffsetMean" => l.Offset,
                "OffsetMax" => l.MaxOffset,
                "HeightMean" => l.Height,
                _ => l.Noise
            }).ToArray();
            // Do not silently quote a partial population as an all-line summary.
            if (values.Length == 0 || values.Any(n => !n.HasValue)) return "";
            value = Field == "OffsetMax" ? values.Max()!.Value.ToString("0.###", CultureInfo.InvariantCulture) :
                BasicReportChecks.DisplayMetric(Field == "NoiseMean" ? ReportPlate.Dynamic : Field, values.Average()!.Value);
        }
        else if (BasicAmounts.Keys.Contains(Field))
        {
            if (amounts[Field] == null) return "";
            value = amounts.Text(Field);
        }
        else return data[Field];
        if (Field == "RepeatError") value = "±" + value;
        return value + (Unit == "%" ? "" : " ") + Unit;
    }
}
