using System.Xml.Linq;
using static MagOps.Reporting.BasicWordFormat;
using static MagOps.Reporting.ReportPlate;

namespace MagOps.Reporting;

internal sealed partial class BasicLayout
{
    private void MethodsAndQuality(BasicReportStore store)
    {
        Title("chapter2", "第二章　工作方法技术与质量", 1);
        Title("standards", "第一节　工作执行的技术依据");
        Text("Standards");
        Title("deployment", "第二节　工作部署");
        var deployed = new List<XElement>();
        foreach (var group in d.DesignLines.GroupBy(l => l.Kind))
        {
            var design = group.First();
            string extra = group.All(l => l.ExtensionKm != null) ?
                $"其中区内段共 {Num(group.Sum(l => l.LengthKm))} km，两端外延共 {Num(group.Sum(l => l.ExtensionKm))} km。" : "";
            string reference = group.Any(l => l.ReferenceOnly) ? "（计算参考）" : "";
            deployed.Add(P($"{group.Key}设计清单列有 {group.Count()} 条{reference}，按{design.Basis}计 {Num(group.Sum(l => l.AdoptedKm))} km。" + extra));
        }
        deployed.Add(P(amount.LineSummary() is { Length: > 0 } lines ?
            $"本报告所列实测工作量为{lines}。" : "〔待补·测线部署数量〕"));
        Add("lineTotals", "部署与实测条数", deployed);
        Text("Deployment");
        Pictures("material", "工作区实际材料图", Material);

        Title("method", "第三节　工作方法");
        Title("personnel", "一、投入人员及设备", 3);
        var names = new List<XElement> { P($"项目组人员及分工见表 2-1。", keep: true), P("表 2-1　项目组人员表", "TableTitle") };
        if (d.People.Count == 0) names.Add(P("〔待补·人员及岗位〕", "Note"));
        else names.Add(Table([15, 8, 10, 16, 16, 18, 17], new[] { new[] { "姓名", "性别", "年龄", "专业", "职称", "岗位", "备注" } }
            .Concat(d.People.Select(p => new[] { p.Name, p.Sex, p.Age, p.Specialty, p.Title, p.Job, p.Note })), left: [6]));
        Add("people", "表 2-1 人员及分工", names);
        var devices = new List<XElement>();
        foreach (var instrument in d.Instruments)
        {
            devices.Add(P($"{instrument.Kind}　{instrument.Model}", "Item"));
            devices.AddRange(Prose(instrument.Description.Length == 0 ? "〔待补·设备参数及使用情况〕" : instrument.Description));
        }
        if (devices.Count == 0) devices.Add(P("〔待补·投入仪器及设备〕", "Note"));
        Add("devices", "设备型号与性能", devices);
        Title("measurement", "二、航磁测量工作方法", 3);
        Item("station", "1. 日变站选址及基值");
        Text("Base");
        Item("flight", "2. 测线飞行测量");
        Text("Methods");
        Item("checkmethod", "3. 质量检查线测量");
        Text("CheckMethod");
        Item("records", "4. 原始资料编录与检查");
        Text("Records");
        Title("quality", "第四节　航磁测量质量评述");
        Title("flightQuality", "一、飞行质量评价", 3);
        Item("navigation", "1. 导航定位质量");
        LineStats("Offset", "偏航距", "m", l => l.Offset, l => l.OffsetPoints);
        Text("Offset");
        Pictures("offsetFig", "偏航距统计图", Offset);
        Item("height", "2. 飞行高度评价");
        LineStats("Height", "离地飞高", "m", l => l.Height, l => l.HeightPoints);
        Text("Height");
        Pictures("heightFig", "飞高统计图", Height);
        Item("gps", "3. GPS 静态定位精度测试");
        Trial("Gps");
        Title("dataQuality", "二、数据质量评价", 3);
        Item("dynamic", "1. 动态噪声");
        LineStats("Dynamic", "动态噪声", "nT", l => l.Noise, l => l.Windows);
        Text("Dynamic");
        Pictures("dynamicFig", "动态噪声统计图", Dynamic);
        Item("static", "2. 静态噪声");
        Trial("Air");
        Pictures("airFig", "机载静态曲线", Air);
        Trial("Ground");
        Pictures("groundFig", "地面站静态曲线", Ground);
        PairTables(store);
        Title("precision", "三、总精度评价", 3);
        if (amount["Repeat"] == 0 && d["RepeatBasis"].Length == 0)
            Add("text.RepeatBasis", "重复线适用范围", [Spacer()], true);
        else Text("RepeatBasis");
        RepeatTable();
        Pictures("repeatFig", "重复测量对比图", Repeat);
        if (d.CrossingSelection is { } crossings) CrossingTable(crossings);
        Add("cross", "交叉点资料", d["Cross"].Length == 0 ? [Spacer()] : Prose(d["Cross"]), true);
        Add("qualitySummary", "质量评价结论", Prose(V("Assessment")));
    }

    private void Trial(string field)
    {
        var trials = d.Trials.Where(t => t.Field == field).ToList();
        string label = field == "Gps" ? "GPS" : field == "Air" ? "机载" : "地面站";
        // Keep a short trial record together so its UTC interval, effective samples
        // and resulting value do not appear on opposite sides of a page break.
        var summaries = trials.SelectMany(t => Prose(t.Description())).ToArray();
        foreach (var paragraph in summaries.Where(p => p.Value.Length < 300))
            paragraph.Element(W + "pPr")!.Add(new XElement(W + "keepLines"));
        Add("stats." + field, label + "静态试验统计", summaries.Length > 0 ? summaries : [Spacer()]);
        Text(field);
    }

    private void LineStats(string key, string label, string unit, Func<ReportQualityLine, double?> pick,
                           Func<ReportQualityLine, int?> count)
    {
        var lines = d.Lines.Where(l => pick(l) != null).ToArray();
        if (lines.Length == 0)
        {
            Add("stats." + key, label + "计算摘要", [Spacer()]);
            return;
        }
        var values = lines.Select(l => pick(l)!.Value).ToArray();
        string perLine = key == "Dynamic" ? "逐线动态噪声" : "逐线平均" + label;
        string F(double value) => BasicReportChecks.DisplayMetric(key == "Dynamic" ? Dynamic : label, value);
        string scope = lines.Length == d.Lines.Count ? $"共 {lines.Length} 条主测线" : $"本项纳入 {lines.Length} 条主测线";
        string text = lines.Length == 1 ? $"测线 {lines[0].Line} 的{perLine}为 {F(values[0])} {unit}。" :
            $"{scope}，{perLine}为 {F(values.Min())}～{F(values.Max())} {unit}，等权平均为 {F(values.Average())} {unit}。";
        string role = key == "Offset" ? Offset : key == "Height" ? Height : Dynamic;
        if (Provisional(role)) text = "计算参考　" + text;
        if (lines.All(l => count(l) > 0))
            text += $"纳入 {lines.Sum(l => (long)count(l)!.Value):N0} 个" + (key == "Dynamic" ? "有效窗口。" : "有效测点。");
        if (key == "Offset" && lines.All(l => l.MaxOffset != null))
            text += $"全部有效点的最大偏航距为 {Num(lines.Max(l => l.MaxOffset))} m。";
        if (lines.Length < d.Lines.Count)
        {
            text += $"另有 {d.Lines.Count - lines.Length} 条线未纳入该项。";
            Issue(label, "部分测线没有可用值，请复核统计范围");
        }
        var basis = d.Metrics.Where(m => m.Metric == role).Select(m => m.Method.TrimEnd('。')).Distinct().ToArray();
        if (basis.Length == 1 && basis[0].Length > 0 && !basis[0].Contains("请核对", StringComparison.Ordinal))
            text = basis[0] + "。" + text;
        Add("stats." + key, label + "计算摘要", [P(text)]);
    }

    private void RepeatTable()
    {
        if (amount["Repeat"] == 0 && d.Repeats.Count == 0)
        {
            Add("repeatTable", "重复线精度统计", [P("本报告工作量未列重复线，不计算重复线精度。")]);
            return;
        }
        var elements = new List<XElement>();
        string lead = amount["Repeat"] == null ? "重复线检查结果" : $"重复线 {amount.Text("Repeat")} 条";
        if (amount["RepeatRate"] != null) lead += "，检查率为 " + amount.Text("RepeatRate") + "%";
        if (amount["RepeatError"] != null) lead += "，总均方根误差为 ±" + amount.Text("RepeatError") + " nT";
        if (d.RepeatSelection is { } batch)
        {
            bool trial = !batch.Confirmed(d);
            if (trial) lead = "计算参考　" + lead;
            elements.Add(P(trial ? BasicRepeatBatch.Formula : BasicRepeatBatch.Formula.Replace("试算", "计算")));
        }
        elements.Add(P(lead + "。逐线统计见表 2-2。", keep: true));
        elements.Add(P("表 2-2　重复线检查均方根误差统计表", "TableTitle"));
        var rows = new List<string[]> { new[] { "序号", "线号", "距离\n（km）", "总点数", "计算点数", "剔除点数", "均方根误差\n（nT）" } };
        foreach (var r in d.Repeats)
            rows.Add([(rows.Count).ToString(),r.Name+(r.ReferenceOnly?"（参考）":""),Num(r.Km,"0.####"),
                Count(r.Total),Count(r.Used),Count(r.Removed),Num(r.Error,"0.######")]);
        string Sum(Func<ReportCheckLine, int?> select) => d.Repeats.All(r => select(r) != null) ?
            d.Repeats.Sum(r => (long)select(r)!.Value).ToString() : "—";
        if (d.Repeats.Count != 0)
        {
            rows.Add(["合计","",d.Repeats.All(r=>r.Km!=null)?Num(d.Repeats.Sum(r=>r.Km),"0.####"):"—",
                Sum(r=>r.Total),Sum(r=>r.Used),Sum(r=>r.Removed),amount.Text("RepeatError")]);
            elements.Add(Table([9, 16, 13, 13, 14, 14, 21], rows));
        }
        else elements.Add(P("〔待补·重复线配对和逐线误差〕", "Note"));
        Add("repeatTable", "表 2-2 检查线精度", elements);
    }

    private void CrossingTable(ReportCrossingSelection c)
    {
        string number = CrossingTableNumber;
        string content = c.Archive ? $"沿用检查线验算中已配对的 {c.Channel} 通道交点。原始剔除情况未记录。" :
            $"交点采用 {c.Channel} 通道，处理版本为 {c.Version}，坐标系为 {c.Crs}。";
        string lead = CrossingsConfirmed ? "" : "计算参考　";
        var elements = new List<XElement>
        {
            P(lead + content + "交点差值为联络线磁值减主测线磁值，合计按全部参与计算的交点求差值均方根。", keep: true),
            P($"表 {number}　联络线交点差值统计表", "TableTitle")
        };
        var rows = new List<string[]> { new[] { "联络线", "列入\n点数", "计算\n点数", "剔除\n点数", "最小差值\n（nT）", "最大差值\n（nT）", "差值均方根\n（nT）" } };
        string[] Row(string name, CrossingStats s) => [name, Count(s.Total), Count(s.Used), c.Archive ? "—" : Count(s.Removed),
            ReportCrossingSelection.Format(s.MinimumNt), ReportCrossingSelection.Format(s.MaximumNt), ReportCrossingSelection.Format(s.RmsNt)];
        foreach (var group in c.Points.GroupBy(p => p.Tie))
            rows.Add(Row(group.Key, CrossingStats.From(group)));
        rows.Add(Row("合计", c.Stats()));
        elements.Add(Table([18, 10, 10, 10, 16, 16, 20], rows));
        Add("crossTable", "表 " + number + " 联络线交点", elements);
    }

    private void AttachmentIndex()
    {
        var rows = new List<string[]> { new[] { "序号", "附件文件名", "资料行数" } };
        foreach (var entry in d.Attachments)
        {
            var info = Prepared.FirstOrDefault(a => a.Info.Name == entry.Name)?.Info;
            rows.Add([rows.Count.ToString(), entry.Name, info == null ? "待补" : Count(info.Rows)]);
        }
        Add("attachmentIndex", "随附资料", [
            P("随附资料", "Item", keep: true),
            P("下列文件位于报告同级的“附件”文件夹。", "Note", keep: true),
            Table([12, 70, 18], rows, left: [1])]);
    }

    private void InterpretationAndSummary()
    {
        Title("chapter3", "第三章　资料处理解释方法", 1);
        Title("processing", "第一节　航磁数据处理解释方法");
        Text("Processing");
        Add("processingRecord", "采用的成图参数", d.MapRecords.Count == 0 ? [Spacer()] :
            d.MapRecords.SelectMany(r => Prose(r.Description)));
        Title("mapping", "第二节　图件编制");
        Text("Mapping");
        Add("mappingRecord", "成图记录及单位", d.MapRecords.Count == 0 ? [Spacer()] :
            d.MapRecords.SelectMany(r => Prose(r.Mapping)));
        Title("chapter4", "第四章　物探异常解释推断", 1);
        Title("features", "第一节　异常基本特征");
        Text("Interpretation");
        Pictures("maps", "航磁异常及处理成果图", Field, Pole, Equator, First, Second, Other);
        Title("structure", "第二节　断裂构造解译");
        Text("Structure");
        Title("chapter5", "第五章　结论与建议", 1);
        Title("conclusion", "第一节　主要结论");
        Add("totals", "第五章完成量与质量评价", new[] { P(V("Area") + QuantitySummary()) }.Concat(Prose(V("Assessment"))));
        Text("Conclusions");
        Title("recommendations", "第二节　建议");
        Text("Recommendations");
    }
}
