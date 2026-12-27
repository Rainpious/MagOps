using System.Globalization;
using System.Security.Cryptography;
using System.Xml.Linq;
using static MagOps.Reporting.BasicWordFormat;
using static MagOps.Reporting.ReportPlate;

namespace MagOps.Reporting;

public sealed record BasicFigure(string Number, string Role, string Block, string Caption, string Batch, string Sha256, bool ReferenceOnly);
public sealed record BasicGraph(string Role, string Unit, string Caption, IReadOnlyList<(string Name, double? Value)> Values);
public delegate byte[] BasicGraphRenderer(BasicGraph graph);

internal sealed record BasicBlock(string Key, string Label, XElement Content, bool Author);

internal sealed partial class BasicLayout
{
    public readonly List<BasicIssue> Issues = [];
    public readonly Dictionary<string, BasicImage> Images = [];
    public readonly List<ReportSource> Sources = [];
    public readonly List<BasicFigure> Figures = [];
    public readonly List<PreparedAttachment> Prepared = [];
    public readonly List<BasicBlock> Blocks = [];
    private readonly List<(ReportPlate Plate, BasicImage Image)> figures = [];
    private readonly BasicReportData d;
    private readonly BasicAmounts amount;
    internal bool CrossingsConfirmed { get; }
    internal string CrossingTableNumber => amount["Repeat"] == 0 && d.Repeats.Count == 0 ? "2-2" : "2-3";
    private int figure2, figure4, shape;
    private string V(string key) => d[key].Length > 0 ? d[key] : "〔待补·" + BasicFields.Get(key).Label + "〕";
    private static string Num(double? v, string format = "0.###") => v?.ToString(format, CultureInfo.InvariantCulture) ?? "—";
    private static string Count(int? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "—";
    private static string Join(params string[] values) => string.Join("，", values.Where(v => !string.IsNullOrWhiteSpace(v)));
    private static string Caption(string title, int n, int chapter = 2) => $"图 {chapter}-{n}　{title}";
    private void Issue(string position, string what) => Issues.Add(new(position, what));

    public BasicLayout(BasicReportStore store, BasicReportData data, BasicGraphRenderer? render, Func<string, BasicImage?>? previousImage = null, bool crossingsVerified = false)
    {
        d = data;
        CrossingsConfirmed = crossingsVerified && d.CrossingSelection != null;
        amount = new BasicAmounts(d, Issues);
        BasicReportChecks.Validate(d, amount, Issues);
        foreach (var evidence in d.Evidence.Where(e => e.Path.Length != 0))
        {
            try
            {
                var path = Path.GetFullPath(evidence.Path);
                var hash = ReportSnapshotBuilder.Hash(path);
                bool changed = !string.Equals(hash, evidence.Sha256, StringComparison.OrdinalIgnoreCase);
                Sources.Add(new((changed ? "变更未采用·" : "") + evidence.Role, path, hash));
                if (changed && !string.IsNullOrWhiteSpace(evidence.Sha256))
                    Issue("采用来源", evidence.Role + " 已变化，请对照原始资料后重新采用。");
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                if (ex is FileNotFoundException or DirectoryNotFoundException) MissingFiles.Add(Path.GetFullPath(evidence.Path));
                Issue("采用来源", evidence.Role + " 无法读取：" + Path.GetFileName(evidence.Path));
            }
        }
        BasicAttachments.Prepare(this, d);
        ReadPlates(previousImage);
        if (render != null)
        {
            Draw(Offset, "m", l => l.Offset);
            Draw(Height, "m", l => l.Height);
            Draw(Dynamic, "nT", l => l.Noise);
            void Draw(string role, string unit, Func<ReportQualityLine, double?> select)
            {
                if (d.Plates.Any(p => p.Role == role) || !d.Lines.Any(l => select(l) != null)) return;
                var values = d.Lines.Select(l => ((l.Block.Length > 0 ? l.Block + " / " : "") + l.Line, select(l))).ToArray();
                AddPlate(new() { Role = role, ReferenceOnly = Provisional(role) }, BasicImage.Read(render(new(role, unit, Titles[role], values))));
            }
        }
        foreach (var record in d.MapRecords)
        {
            try
            {
                var source = new BasicOasisBatch(record.Path, (path, hash, matches) =>
                {
                    if (hash == null) MissingFiles.Add(path);
                    else Sources.Add(new((matches ? "" : "变更未采用·") + "Oasis 处理方案 · " + record.Block, path, hash));
                });
                var plates = source.ReadPlates(record.Product, record.Block, record.IncludeSecond, out var current);
                if (current.Sha256 != record.Sha256 || current.InputHash != record.InputHash || current.Description != record.Description
                    || current.Mapping != record.Mapping || plates.Any(original => !d.Plates.Any(p => p.Block == record.Block &&
                        p.Role == original.Role && p.Sha256 == original.Sha256 && p.Batch == record.Batch)))
                    Issue("成图批次", record.Block + " 采用图片或处理说明与原始成图清单不一致，请重新引用。");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or InvalidDataException or KeyNotFoundException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
            { Issue("成图批次", record.Block + " 无法复核成图记录：" + ex.Message); }
        }
        CheckGroups();
        FrontMatter();
        Introduction();
        MethodsAndQuality(store);
        InterpretationAndSummary();
        if (d.Attachments.Count > 0) AttachmentIndex();
        BasicFigureReference.Resolve(this, d, amount);
    }

    private bool Provisional(string role) =>
        role == Dynamic && d.Lines.Any(l => l.NoiseReference && l.Noise != null) ||
        d.Metrics.Any(m => m.Metric == role && !m.Confirmed(d));

    private void AddPlate(ReportPlate plate, BasicImage image)
    {
        if (figures.Any(f => f.Image.Hash == image.Hash)) Issue(plate.Role, "多处采用了完全相同的图像，请核对区块与图件用途。");
        Images[image.Id] = image;
        figures.Add((plate, image));
    }

    private void CheckGroups()
    {
        string[] blocks = d.Corners.Select(c => c.Block.Trim()).Distinct().ToArray();
        if (blocks.Length == 0) blocks = [""];
        foreach (string block in blocks)
        {
            bool Applies(ReportPlate p) => p.Block.Trim() == block || (blocks.Length == 1 && (block == "" || p.Block.Trim() == ""));
            bool Has(string role) => figures.Any(f => Applies(f.Plate) && f.Plate.Role == role);
            foreach (string role in new[] { Material, Field, First })
                if (!Has(role)) Issue(block + " " + Titles[role], "缺少本区块图件");
            if (!Has(Pole) && !Has(Equator)) Issue(block + " 第四章", "缺少化极或化赤图，请按实际采用批次选择");
        }
        foreach (string role in new[] { Offset, Height, Dynamic, Air, Ground })
            if (!figures.Any(f => f.Plate.Role == role)) Issue("第二章质量评述", "缺少" + Titles[role]);
        var comparisons = figures.Where(f => f.Plate.Role == Repeat).Select(f => f.Plate).ToList();
        if (amount["Repeat"] > 0 && comparisons.Count == 0) Issue("总精度评价", "缺少原测与重复测量对比图");
        if (d.Repeats.Count > 0 && comparisons.Count > 0)
        {
            bool allPairs = comparisons.Count == 1 && comparisons[0].Block.Trim() == "全部重复线";
            bool single = d.Repeats.Count == 1 && comparisons.Count == 1 && string.IsNullOrWhiteSpace(comparisons[0].Block);
            if (!allPairs && !single)
            {
                bool Match(ReportPlate p, ReportCheckLine r) =>
                    p.Block.Trim() == r.Name.Trim() || p.Block.Trim() == "线 " + r.Name.Trim();
                foreach (var pair in d.Repeats)
                    if (comparisons.Count(p => Match(p, pair)) != 1)
                        Issue("表 2-2 与对比图", pair.Name + " 应对应一张对比图。汇总图可在区块或线号栏填写“全部重复线”。");
                foreach (var plate in comparisons)
                    if (!d.Repeats.Any(r => Match(plate, r)))
                        Issue("表 2-2 与对比图", plate.Block + " 对比图的线号未在重复线检查表中登记");
            }
        }
        if (amount["Repeat"] == 0 && figures.Any(f => f.Plate.Role == Repeat)) Issue("总精度评价", "重复线为零但仍有重复线对比图");
        foreach (var row in figures.Where(f => f.Plate.Role is Material or Field or Pole or Equator or First or Second))
        {
            if (blocks.Length > 1 && string.IsNullOrWhiteSpace(row.Plate.Block))
                Issue("图件区块", row.Plate.Role + " 未标明区块，多区成果需明确归属");
            if (blocks.Any(b => b.Length > 0) && row.Plate.Block.Length > 0 && !blocks.Contains(row.Plate.Block.Trim()))
                Issue("图件区块", row.Plate.Block + " 与拐点表的区块名称不符");
        }
    }

    private void Add(string key, string label, IEnumerable<XElement> content, bool author = false)
    {
        var nodes = content.ToArray();
        if (nodes.Length == 0) throw new InvalidDataException("报告段落为空：" + label);
        if (Blocks.Any(b => b.Key == key)) throw new InvalidDataException("重复的报告位置：" + key);
        Blocks.Add(new(key, label, Managed(key, label, 90100 + Blocks.Count, nodes), author));
    }
    private void Text(string key)
    {
        var f = BasicFields.Get(key);
        Add("text." + key, f.Label, Prose(V(key)), true);
    }
    private void Title(string id, string title, int level = 2) => Add(id, title, [Heading(title, level)]);
    private void Item(string id, string title) => Add(id, title, [P(title, "Item")]);

    private void FrontMatter()
    {
        Add("cover", "封面", [
            P(V("Title"),"Cover",before:2540),P("无人机航空磁测报告","Report",before:120),
            P("审阅稿","Status"), P(V("Organization"),"Stamp",true,3950),P(V("Date"),"Stamp")]);
        Add("signature", "署名扉页", [
            Spacer(1420,true),P(V("Title"),"Cover"),P("无人机航空磁测报告","Report",before:160),
            P("","Note",true,2450,40),
            Table([11,20,69], new[]{"Organization","Author","Leader","Director","Date"}
                .Select(k=>new[]{"",k=="Date"?"提交时间":BasicFields.Get(k).Label,V(k)}),signature:true)]);
        Add("index", "目录标题", [P("目　录", "Index", page: true)]);
        // The actual TOC field is outside managed regions. Updating page numbers in Word must not
        // turn the field result into an apparent user edit.
    }

    private void Introduction()
    {
        var first = Heading("第一章　前言", 1);
        first.Element(W + "pPr")!.Add(Property("pageBreakBefore", 0));
        Add("chapter1", "第一章　前言", [first, Heading("第一节　项目概况", 2), Heading("一、项目基本情况", 3)]);
        Add("commission", "项目委托与范围", [
            P($"受{V("Client")}委托，{V("Organization")}在{V("Area")}开展 {V("Scale")} 无人机航空磁测工作。")]);
        Text("Scope");
        Title("purpose", "二、任务目标", 3);
        Text("Objectives");
        Title("extent", "三、工作范围", 3);
        var parts = new List<XElement>();
        foreach (var group in d.Corners.GroupBy(x => (Block: x.Block.Trim(), x.Ring)))
        {
            string block = group.Key.Block.Length > 0 ? group.Key.Block : V("Area");
            string suffix = group.Key.Ring > 1 ? "（内环 " + (group.Key.Ring - 1) + "）" : "";
            parts.Add(P($"{block}　工作范围拐点坐标{suffix}（WGS 84）", "TableTitle"));
            parts.Add(Table([22, 39, 39], new[] { new[] { "拐点编号", "经度（°E）", "纬度（°N）" } }
                .Concat(group.Select(c => new[] { c.Name, Num(c.Longitude, "0.#########"), Num(c.Latitude, "0.#########") }))));
        }
        if (parts.Count == 0) parts.Add(P("〔待补·工作范围拐点坐标〕", "Note"));
        Add("boundary", "工作范围拐点", parts);
        Title("completion", "第二节　工作完成情况");
        Title("work", "一、任务完成情况", 3);
        Add("workLead", "工作完成情况", [P(QuantitySummary() + "工作量见表 1-1。", keep: true)]);
        string Rate(string actual, string plan) => amount.Rate(actual, plan);
        string Lines(string key) => amount[key] == null ? "—" : amount.Text(key) + " 条";
        IEnumerable<string[]> MainLength()
        {
            if (amount["MainKm"] is > 0)
                yield return ["主测线实测长度", "km", "—", amount.Text("MainKm"), "—", "—", ""];
        }
        // A short closing paragraph should not be left alone on the last page of chapter one.
        bool groupAmounts = d["AreaBasis"].Length + d["Coverage"].Length <= 160 && d["Overview"].Length <= 220 &&
            d["WorkNote"].Length <= 90;
        Add("workTable", "表 1-1 工作量", [
            P("表 1-1　航磁工作量统计表","TableTitle"),
            Table([21,10,14,14,14,12,15],[
                ["工作项目","单位","设计量","完成量","完成率","条数","备注"],
                [V("Scale")+" 航磁测量","km²",amount.Text("Planned"),amount.Text("Actual"),Rate("Actual","Planned"),Lines("Main"),d["WorkNote"]],
                .. MainLength(),
                ["重复线","km",amount.Text("RepeatPlan"),amount.Text("RepeatKm"),Rate("RepeatKm","RepeatPlan"),Lines("Repeat"),""],
                ["联络线","km",amount.Text("TiePlan"),amount.Text("TieKm"),Rate("TieKm","TiePlan"),Lines("Tie"),""]
            ],left:[0,6],workNote:true,keepNext:groupAmounts)]);
        Add("areaBasis", "完成面积及批次范围", Prose("完成面积依据　" + V("AreaBasis"), "Note", groupAmounts)
            .Concat(Prose(d["Coverage"], "Note", groupAmounts)));
        Title("results", "二、主要成果", 3);
        Text("Overview");
    }

    private string QuantitySummary()
    {
        string line = amount.LineSummary();
        string part = amount["Actual"] != null ? $"完成 {V("Scale")} 无人机航空磁测 {amount.Text("Actual")} km²" :
            "〔待补·核定完成面积〕";
        return Join(part, line) + "。";
    }

    private void Pictures(string key, string label, params string[] roles)
    {
        var chosen = figures.Where(f => roles.Contains(f.Plate.Role)).ToArray();
        int chapter = key == "maps" ? 4 : 2;
        var content = new List<XElement>();
        if (chosen.Length > 0)
        {
            int start = 1 + (chapter == 2 ? figure2 : figure4);
            string refs = "图 " + chapter + "-" + start;
            if (chosen.Length > 1) refs += " 至图 " + chapter + "-" + (start + chosen.Length - 1);
            if ((key == "maps" || key == "material") && d["Coverage"].Length > 0)
                content.AddRange(d["Coverage"].ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => P(s, "Note", keep: true)));
            content.Add(P(label + "见" + refs + "。", keep: true));
            foreach (var (plate, image) in chosen)
            {
                string title = string.IsNullOrWhiteSpace(plate.Caption) ? Titles[plate.Role] : plate.Caption.Trim();
                string prefix = string.IsNullOrWhiteSpace(plate.Block) ? "" : plate.Block.Trim() + "　";
                bool preserved = retained.Contains(plate);
                bool reference = preserved || plate.ReferenceOnly || BasicReportAdoption.StalePlate(d, plate);
                string status = preserved ? "（沿用工作稿嵌图，来源待核）" : reference ? "（待核参考图）" : "";
                var caption = Caption(prefix + title + status, chapter == 2 ? ++figure2 : ++figure4, chapter);
                Figures.Add(new($"{chapter}-{(chapter == 2 ? figure2 : figure4)}", plate.Role, plate.Block, caption,
                    plate.Path.Length == 0 ? "本批逐线统计" : plate.Batch, image.Hash, reference));
                int height = chapter == 4 || plate.Role == Material ? 10900 : 6600;
                // Keep a short introduction and the first plate on one page where its
                // width will still be at least 12 cm in print. Tall narrow sheets keep
                // their independent page and the full available drawing height.
                if (chapter == 4 && ReferenceEquals(plate, chosen[0].Plate) && d["Coverage"].Length == 0)
                {
                    int lines = d["Interpretation"].ReplaceLineEndings("\n").Split('\n').Sum(s => 1 + s.Length / 34);
                    int available = 11500 - lines * 515;
                    if (available >= 9000 && (double)available * image.Width / image.Height >= 6804)
                        height = Math.Min(height, available);
                }
                // Leave room for short closing interpretations, especially after tall north-south map sheets.
                if (chapter == 4 && ReferenceEquals(plate, chosen[^1].Plate) && d["Structure"].Length is > 0 and <= 240)
                {
                    int lines = d["Structure"].ReplaceLineEndings("\n").Split('\n').Sum(s => 1 + s.Length / 34);
                    height = Math.Clamp(12000 - 520 * lines, 8200, height);
                }
                content.Add(Picture(image, caption, ++shape, height));
                bool last = ReferenceEquals(plate, chosen[^1].Plate);
                content.Add(P(caption, "Caption", last && (plate.Role == Repeat || chapter == 4 && d["Structure"].Length <= 240)));
            }
        }
        else
        {
            bool notApplicable = roles.Contains(Repeat) && amount["Repeat"] == 0;
            content.Add(notApplicable ? Spacer() : P("〔待补·" + label + "〕", "Note"));
        }
        Add(key, label, content);
    }
}
