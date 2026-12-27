using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using static MagOps.Reporting.BasicWordFormat;

namespace MagOps.Reporting;

internal static partial class BasicWordDocument
{
    // Word localises style IDs on save (e.g. Heading1 becomes 1 on a Chinese installation).
    // Resolve by the persistent style name before inserting a fresh managed block.
    private static Dictionary<string, string> StyleMap(MainDocumentPart main)
    {
        var source = Read(main.StyleDefinitionsPart ?? throw new InvalidDataException("工作稿丢失了样式定义。"));
        var styles = source.Elements(W + "style").Where(s => (string?)s.Attribute(W + "type") == "paragraph")
            .ToLookup(s => (string?)s.Element(W + "name")?.Attribute(W + "val") ?? "", StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> result = [];
        foreach (var style in Styles().Elements(W + "style"))
        {
            string key = (string)style.Attribute(W + "styleId")!;
            string name = (string)style.Element(W + "name")!.Attribute(W + "val")!;
            string? id = (string?)styles[name].FirstOrDefault()?.Attribute(W + "styleId");
            if (id != null) result[key] = id;
        }
        return result;
    }

    private static void ApplyStyleMap(XElement block, Dictionary<string, string> map)
    {
        foreach (var node in block.Descendants(W + "pStyle"))
        {
            string from = (string)node.Attribute(W + "val")!;
            if (!map.TryGetValue(from, out string? to))
                throw new InvalidDataException("工作稿的段落样式已移除或改名，请恢复样式后再更新：" + from);
            node.SetAttributeValue(W + "val", to);
        }
    }

    private static bool HasRevisions(XElement xml) => xml.Descendants().Any(x => x.Name.Namespace == W &&
        x.Name.LocalName is "del" or "ins" or "moveFrom" or "moveTo" or "rPrChange" or "pPrChange"
            or "sectPrChange" or "tblPrChange" or "trPrChange" or "tcPrChange" or "cellIns" or "cellDel");

    // These sections can be edited in Word independently of the managed body.
    // Keep the author's text on an update, but include it in the pre-signature review.
    private static void ReviewAuxiliaryParts(BasicReportData data, BasicLayout layout, MainDocumentPart main)
    {
        foreach (var item in main.HeaderParts) Scan(item, "页眉");
        foreach (var item in main.FooterParts) Scan(item, "页脚");
        if (main.FootnotesPart is { } footnotes) Scan(footnotes, "脚注");
        if (main.EndnotesPart is { } endnotes) Scan(endnotes, "尾注");
        void Scan(OpenXmlPart part, string location)
        {
            var xml = Read(part);
            var text = StringValue(xml);
            layout.Issues.AddRange(BasicReportChecks.CheckText(data, text, location));
            if (text.Contains("审阅稿", StringComparison.Ordinal) || text.Contains("〔值·", StringComparison.Ordinal) ||
                text.Contains("〔图·", StringComparison.Ordinal) || text.Contains("〔附件·", StringComparison.Ordinal))
                layout.Issues.Add(new(location, "请核对 Word 中的审阅标记和手工引用。"));
            if (HasRevisions(xml) || xml.Descendants(W + "commentReference").Any())
                layout.Issues.Add(new(location, "仍有批注或修订，请在 Word 中处理后重新装配。"));
        }
    }

    private static void ReviewText(BasicReportData data, BasicLayout layout, XElement body)
    {
        foreach (var control in body.Elements(W + "sdt").Where(x => Key(x) != ""))
        {
            string key = Key(control);
            string label = layout.Blocks.First(x => x.Key == key).Label;
            var text = StringValue(control);
            // Reference plates and provisional results already have actionable per-source checks.
            // Re-scan any free author text, including that entered directly in Word.
            if (text.Contains("〔图·", StringComparison.Ordinal) || text.Contains("〔值·", StringComparison.Ordinal) || text.Contains("〔附件·", StringComparison.Ordinal))
                layout.Issues.Add(new(label, "存在未解析的自动引用，请在正文编辑框重新插入。"));
            // Suppress only placeholders already accounted for by an empty field or row.
            // A typed placeholder inside supplied text is never an acceptable final value.
            if (text.Contains("〔待补", StringComparison.Ordinal) && layout.Issues.Count > 0)
            {
                foreach (var f in BasicFields.All.Where(f => data[f.Key].Length == 0))
                    text = text.Replace("〔待补·" + f.Label + "〕", "");
                if (data.People.Count == 0) text = text.Replace("〔待补·人员及岗位〕", "");
                if (data.Instruments.Count == 0) text = text.Replace("〔待补·投入仪器及设备〕", "");
                if (data.Corners.Count == 0) text = text.Replace("〔待补·工作范围拐点坐标〕", "");
                if (data.Repeats.Count == 0) text = text.Replace("〔待补·重复线配对和逐线误差〕", "");
                if (data["Actual"].Length == 0) text = text.Replace("〔待补·核定完成面积〕", "");
                if (data["Main"].Length == 0) text = text.Replace("〔待补·测线部署数量〕", "");
            }
            if (key is "maps" or "material" or "airFig" or "groundFig" or "repeatFig" or "dynamicFig" or "offsetFig" or "heightFig")
                text = text.Replace("（待核参考图）", "").Replace("（沿用工作稿嵌图，来源待核）", "");
            if (key.StartsWith("stats.", StringComparison.Ordinal) || key == "lineTotals" ||
                key == "crossTable" && !layout.CrossingsConfirmed ||
                key == "repeatTable" && data.RepeatSelection is { } pairing && !pairing.Confirmed(data))
                text = text.Replace("计算参考", "");
            layout.Issues.AddRange(BasicReportChecks.CheckText(data, text, label));
        }
        foreach (var item in body.Elements().Where(n => Key(n) == "" && n.Name != W + "sectPr"))
        {
            string text = StringValue(item);
            if (text.Length > 0) layout.Issues.AddRange(BasicReportChecks.CheckText(data, text, "目录或控件外正文"));
        }
        var all = StringValue(body);
        var narrative = string.Join("\n", body.Elements().Where(e => Key(e) != "attachmentIndex").Select(StringValue));
        foreach (Match m in Regex.Matches(narrative, @"附件\s*(?<index>\d+)(?![\d年])"))
        {
            if (!int.TryParse(m.Groups["index"].Value, out var number) || number < 1 || number > data.Attachments.Count)
                layout.Issues.Add(new("随附资料", "找不到正文所引的 " + m.Value + "，请检查附件目录。"));
        }
        foreach (Match m in Regex.Matches(all, @"(?<kind>图|表)\s*(?<num>[1-9]\d*)\s*[-－—]\s*(?<id>[1-9]\d*)"))
        {
            string number = m.Groups["num"].Value + "-" + m.Groups["id"].Value;
            bool exists = m.Groups["kind"].Value == "图" ? layout.Figures.Any(f => f.Number == number) :
                number is "1-1" or "2-1" || number == "2-2" && layout.CrossingTableNumber == "2-3" ||
                data.CrossingSelection != null && number == layout.CrossingTableNumber;
            if (!exists) layout.Issues.Add(new("正文引用", "找不到对应的图表，请检查 " + m.Value));
        }
    }

    // Verify the saved package, not the on-screen field display. Word may leave its dirty flag
    // unset after an update, even when the displayed directory is correct.
    internal static void VerifyPagination(byte[] bytes, bool candidate)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(bytes, false), false);
        var main = doc.MainDocumentPart ?? throw new InvalidDataException("缺少报告正文。");
        var styles = StyleMap(main);
        var body = Read(main).Element(W + "body")!;
        string StyleOf(XElement p) => (string?)p.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val") ?? "";
        var headings = body.Descendants(W + "p").Where(p => StyleOf(p) == styles.GetValueOrDefault("Heading1") ||
            StyleOf(p) == styles.GetValueOrDefault("Heading2")).Select(StringValue).ToList();
        var toc = body.Descendants(W + "p").Where(p => StyleOf(p) == styles.GetValueOrDefault("TOC1") ||
            StyleOf(p) == styles.GetValueOrDefault("TOC2")).Select(StringValue).Where(t => t.Length > 0).ToArray();
        if (headings.Count < 5 || toc.Length != headings.Count)
            throw new InvalidDataException("目录未保存完整，或一、二级标题已被修改。请在工作稿中核对标题和目录域。");
        int previous = 0;
        for (int i = 0; i < headings.Count; i++)
        {
            string heading = headings[i];
            if (!toc[i].StartsWith(heading, StringComparison.Ordinal) || !int.TryParse(toc[i][heading.Length..].Trim(), out int page) ||
                page < 1 || page < previous || i == 0 && page != 1)
                throw new InvalidDataException("目录条目或页码未完整保存，请核对：" + heading);
            previous = page;
        }
        if (candidate)
        {
            var text = StringValue(body);
            if (BasicReportChecks.PendingText().IsMatch(text) || text.Contains("审阅稿", StringComparison.Ordinal) ||
                body.Descendants(W + "sdt").Any(s => Key(s) != "") ||
                main.CustomXmlParts.Any(p => Read(p).Name == M + "state"))
                throw new InvalidDataException("候选稿中仍有审阅提示、无效引用或工作稿绑定。");
        }
        else if (body.Descendants(W + "sdt").Count(s => Key(s) == "note") != 1 || Read(StatePart(main)).Name != M + "state")
            throw new InvalidDataException("目录更新后工作稿的编辑信息不完整。");
    }

    // Word records the Windows/Office profile on save. This technical field is separate
    // from the report's author and approvers. Only process newly staged copies.
    internal static void ClearLastEditor(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        if (zip.GetEntry("docProps/core.xml") is not { } entry) return;
        XDocument props;
        using (var input = entry.Open()) props = XDocument.Load(input, LoadOptions.PreserveWhitespace);
        XNamespace cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        var names = props.Descendants(cp + "lastModifiedBy").ToList();
        if (names.Count == 0) return;
        names.Remove();
        using var output = entry.Open();
        output.SetLength(0);
        props.Save(output, SaveOptions.DisableFormatting);
    }

    // Word automation only opens our staged copy. Exclude attached templates, linked resources
    // and fields that could reach out to other documents or services, including in headers.
    internal static void CheckForPagination(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            string file = entry.FullName;
            if (file.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ||
                file.StartsWith("word/embeddings/", StringComparison.OrdinalIgnoreCase) ||
                file.StartsWith("word/activeX/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("工作稿中存在嵌入对象，无法由 Word 自动分页。请改用内嵌图片。");
            if (!file.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) &&
                !(file.StartsWith("word/", StringComparison.Ordinal) && file.EndsWith(".xml", StringComparison.Ordinal))) continue;
            using var input = entry.Open();
            XElement xml = XElement.Load(input, LoadOptions.PreserveWhitespace);
            if (file.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
            {
                if (xml.Elements().Any(e => string.Equals((string?)e.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("文档含外部链接，无法自动分页。请断开链接或取消自动更新后保存审阅稿。");
                continue;
            }
            var fields = new Stack<StringBuilder>();
            foreach (var node in xml.Descendants())
            {
                if (node.Name == W + "fldChar")
                {
                    string? kind = (string?)node.Attribute(W + "fldCharType");
                    if (kind == "begin") fields.Push(new StringBuilder());
                    else if (kind == "end" && fields.Count > 0) Allowed(fields.Pop().ToString());
                }
                else if (node.Name == W + "fldSimple") Allowed((string?)node.Attribute(W + "instr") ?? "");
                else if (node.Name == W + "instrText")
                {
                    if (fields.Count == 0) throw new InvalidDataException("文档中有不完整的域。");
                    fields.Peek().Append(node.Value);
                }
                else if (node.Name == W + "altChunk" || node.Name == W + "object")
                    throw new InvalidDataException("请将外部对象改为内嵌图片或文本。");
            }
            if (fields.Count > 0) throw new InvalidDataException("文档中有未闭合的域。");
        }
        static void Allowed(string instruction)
        {
            string field = instruction.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.ToUpperInvariant() ?? "";
            if (field is not ("TOC" or "PAGE" or "PAGEREF" or "REF" or "SEQ" or "NUMPAGES" or "SECTIONPAGES" or "STYLEREF"))
                throw new InvalidDataException("工作稿的域不支持自动分页，请转成普通文本后再装配：" + field);
        }
    }
}
