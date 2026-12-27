using System.Globalization;
using System.Xml.Linq;

namespace MagOps.Reporting;

internal static class BasicWordFormat
{
    internal static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main",
        R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
        A = "http://schemas.openxmlformats.org/drawingml/2006/main",
        Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture",
        Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing",
        M = "urn:magops:basic:1";
    internal const int BodyWidth = 8840;
    internal static XAttribute Attr(string name, object value) => new(W + name, value);
    internal static XElement Property(string name, object value) => new(W + name, Attr("val", value));
    internal static XElement TextRun(string value) =>
        new(W + "r", new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value));

    internal static XElement P(string value, string style = "Normal", bool keep = false,
        int before = -1, int after = -1, bool page = false)
    {
        var prop = new XElement(W + "pPr", Property("pStyle", style));
        if (keep) prop.Add(new XElement(W + "keepNext"));
        if (page) prop.Add(new XElement(W + "pageBreakBefore"));
        if (before >= 0 || after >= 0)
            prop.Add(new XElement(W + "spacing", before < 0 ? null : Attr("before", before), after < 0 ? null : Attr("after", after)));
        return new XElement(W + "p", prop, TextRun(value));
    }

    internal static IEnumerable<XElement> Prose(string text, string style = "Normal", bool keep = false) =>
        text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(t => P(t, style, keep));

    internal static XElement Spacer(int line = 20, bool page = false) =>
        new(W + "p", new XElement(W + "pPr", new XElement(W + "keepNext"), page ? new XElement(W + "pageBreakBefore") : null,
            new XElement(W + "spacing", Attr("before", 0), Attr("after", 0), Attr("line", line), Attr("lineRule", "exact"))));

    internal static XElement Heading(string title, int level) => P(title, "Heading" + level);

    private static XElement Font(string cjk, int size, bool bold)
        => new(W + "rPr", new XElement(W + "rFonts", Attr("ascii", "Times New Roman"), Attr("hAnsi", "Times New Roman"),
               Attr("eastAsia", cjk), Attr("cs", "Times New Roman")),
            bold ? new XElement(W + "b") : null, Property("color", "000000"), Property("sz", size), Property("szCs", size),
            new XElement(W + "lang", Attr("val", "en-US"), Attr("eastAsia", "zh-CN")));

    internal static XElement Styles()
    {
        XElement Style(string id, string name, int size, string align, int line, int before = 0, int after = 0,
            bool bold = false, bool keep = false, int indent = 0, string font = "宋体", int level = -1)
        {
            return new XElement(W + "style", Attr("type", "paragraph"), id == "Normal" ? Attr("default", 1) : null, Attr("styleId", id),
                Property("name", name), id == "Normal" ? null : Property("basedOn", "Normal"), Property("next", "Normal"),
                new XElement(W + "qFormat"),
                new XElement(W + "pPr",
                    keep ? new XElement(W + "keepNext") : null,
                    keep ? new XElement(W + "keepLines") : null,
                    level == 0 ? new XElement(W + "pageBreakBefore") : null,
                    Property("widowControl", 1),
                    new XElement(W + "spacing", Attr("before", before), Attr("after", after),
                        Attr("line", line), Attr("lineRule", "atLeast")),
                    new XElement(W + "ind", Attr("firstLine", indent)),
                    Property("jc", align), level < 0 ? null : Property("outlineLvl", level)),
                Font(font, size, bold));
        }
        var styles = new XElement(W + "styles", new XAttribute(XNamespace.Xmlns + "w", W),
            new XElement(W + "docDefaults", new XElement(W + "rPrDefault", Font("宋体", 24, false))),
            Style("Normal", "Normal", 24, "both", 438, after: 60, indent: 480),
            Style("Heading1", "heading 1", 34, "center", 540, 0, 300, true, true, font: "黑体", level: 0),
            Style("Heading2", "heading 2", 29, "center", 480, 180, 120, true, true, font: "黑体", level: 1),
            Style("Heading3", "heading 3", 25, "left", 420, 145, 75, true, true, font: "黑体", level: 2),
            Style("Item", "分项", 24, "left", 408, 100, 50, true, true),
            Style("Cover", "项目题名", 42, "center", 750, bold: true, keep: true, font: "黑体"),
            Style("Report", "成果报告", 47, "center", 840, bold: true, font: "黑体"),
            Style("Stamp", "编制信息", 29, "center", 550),
            Style("Status", "稿件状态", 23, "center", 430, 180, 80),
            Style("Index", "目录标题", 34, "center", 500, 0, 300, true, true, font: "黑体"),
            Style("Caption", "caption", 21, "center", 336, 70, 120, true),
            Style("TableTitle", "表题", 21, "center", 340, 130, 70, true, true),
            Style("TableHead", "表头", 21, "center", 300, 30, 30, true),
            Style("Cell", "表中居中", 21, "center", 298, 25, 25),
            Style("CellText", "表中文字", 21, "left", 298, 25, 25),
            Style("Signature", "署名", 26, "left", 470, 50, 50),
            Style("Figure", "图像", 20, "center", 240, 120, 0, keep: true),
            Style("Note", "图表注释", 21, "left", 340, 50, 110),
            Style("Foot", "正文页码", 20, "center", 300));
        for (int i = 1; i <= 2; i++)
        {
            var toc = Style("TOC" + i, "toc " + i, i == 1 ? 24 : 22, "left", i == 1 ? 420 : 354, i == 1 ? 90 : 0, 0, i == 1);
            var props = toc.Element(W + "pPr")!;
            props.Element(W + "widowControl")!.AddAfterSelf(new XElement(W + "tabs",
                new XElement(W + "tab", Attr("val", "right"), Attr("leader", "dot"), Attr("pos", BodyWidth))));
            props.Element(W + "ind")!.Add(Attr("left", i == 2 ? 480 : 0));
            styles.Add(toc);
        }
        return styles;
    }

    internal static XElement Section(bool body)
    {
        return new XElement(W + "sectPr",
            body ? new XElement(W + "footerReference", Attr("type", "default"), new XAttribute(R + "id", "footer")) : null,
            Property("type", "nextPage"),
            new XElement(W + "pgSz", Attr("w", 11906), Attr("h", 16838)),
            new XElement(W + "pgMar", Attr("top", 1440), Attr("right", 1416), Attr("bottom", 1360), Attr("left", 1650),
                Attr("header", 708), Attr("footer", 750), Attr("gutter", 0)),
            body ? new XElement(W + "pgNumType", Attr("start", 1)) : null);
    }

    internal static XElement Footer() => new(W + "ftr", new XAttribute(XNamespace.Xmlns + "w", W),
        new XElement(W + "p", new XElement(W + "pPr", Property("pStyle", "Foot")),
            new XElement(W + "fldSimple", Attr("instr", " PAGE "), TextRun("1"))));

    internal static XElement Contents()
    {
        var toc = new XElement(W + "p", new XElement(W + "pPr", Property("pStyle", "TOC1")),
            new XElement(W + "r", new XElement(W + "fldChar", Attr("fldCharType", "begin"), Attr("dirty", true))),
            new XElement(W + "r", new XElement(W + "instrText", new XAttribute(XNamespace.Xmlns + "w", W),
                new XAttribute(XNamespace.Xml + "space", "preserve"), " TOC \\o \"1-2\" \\h \\z ")),
            new XElement(W + "r", new XElement(W + "fldChar", Attr("fldCharType", "separate"))),
            TextRun("在 Word 中更新目录域以显示章节目次及页码。"),
            new XElement(W + "r", new XElement(W + "fldChar", Attr("fldCharType", "end"))));
        return toc;
    }

    internal static XElement Managed(string key, string label, int id, IEnumerable<XElement> content)
        => new(W + "sdt", new XElement(W + "sdtPr", Property("alias", label), Property("tag", "magops.basic." + key),
                Property("id", id)), new XElement(W + "sdtContent", content));

    internal static string Key(XElement sdt)
    {
        const string prefix = "magops.basic.";
        string tag = (string?)sdt.Element(W + "sdtPr")?.Element(W + "tag")?.Attribute(W + "val") ?? "";
        return tag.StartsWith(prefix, StringComparison.Ordinal) ? tag[prefix.Length..] : "";
    }

    // Fixed print widths in twips make the seven-column repeat table independent of the local Word default.
    internal static XElement Table(int[] weights, IEnumerable<string[]> data, bool signature = false,
        int[]? left = null, bool workNote = false, bool keepNext = false)
    {
        var widths = weights.Select(v => BodyWidth * v / weights.Sum()).ToArray();
        widths[^1] += BodyWidth - widths.Sum();
        XElement Border(string side, int size) => new(W + side, Attr("val", size == 0 ? "nil" : "single"), Attr("sz", size), Attr("color", "000000"));
        var table = new XElement(W + "tbl",
            new XElement(W + "tblPr", new XElement(W + "tblW", Attr("w", BodyWidth), Attr("type", "dxa")),
                Property("jc", "center"),
                new XElement(W + "tblBorders", Border("top", signature ? 0 : 12), Border("left", 0), Border("bottom", signature ? 0 : 12),
                    Border("right", 0), Border("insideH", 0), Border("insideV", 0)),
                new XElement(W + "tblLayout", Attr("type", "fixed")),
                new XElement(W + "tblCellMar",
                    new[] { "top", "left", "bottom", "right" }.Select(k => new XElement(W + k, Attr("w", k is "left" or "right" ? 70 : 25), Attr("type", "dxa"))))),
            new XElement(W + "tblGrid", widths.Select(width => new XElement(W + "gridCol", Attr("w", width)))));
        int row = 0;
        var rows = data.ToArray();
        bool compact = rows.Length <= 8 && rows.Sum(r => r.Sum(s => s.Length)) <= 450;
        foreach (var values in rows)
        {
            if (values.Length != widths.Length) throw new ArgumentException("数据列数与表头不一致。");
            bool header = !signature && row == 0;
            var tr = new XElement(W + "tr", new XElement(W + "trPr", new XElement(W + "cantSplit"), header ? new XElement(W + "tblHeader") : null));
            for (int col = 0; col < widths.Length; col++)
            {
                var cell = new XElement(W + "tc", new XElement(W + "tcPr",
                    new XElement(W + "tcW", Attr("w", widths[col]), Attr("type", "dxa")),
                    header ? new XElement(W + "tcBorders", Border("bottom", 6)) : null, Property("vAlign", "center")));
                var style = signature ? "Signature" : header ? "TableHead" : left?.Contains(col) == true ? "CellText" : "Cell";
                var lines = values[col].ReplaceLineEndings("\n").Split('\n');
                foreach (var line in lines)
                {
                    var p = P(line, style, header || compact && (row + 1 < rows.Length || keepNext));
                    if (workNote && row == 1 && col == widths.Length - 1)
                    {
                        // Maintain an editable note inside the managed table, even if the note starts empty.
                        p.Elements(W + "r").Remove();
                        var content = new List<XElement>();
                        foreach (string part in lines)
                        {
                            if (content.Count > 0) content.Add(new XElement(W + "r", new XElement(W + "br")));
                            content.Add(TextRun(part.Length == 0 ? "　" : part));
                        }
                        p.Add(Managed("note", "工作量备注", 93428, content));
                        cell.Add(p);
                        break;
                    }
                    cell.Add(p);
                }
                tr.Add(cell);
            }
            table.Add(tr);
            row++;
        }
        return table;
    }

    internal static XElement Picture(BasicImage image, string label, int imageId, int maxHeight)
    {
        long cx = BodyWidth * 635L, cy = (long)Math.Round((double)cx * image.Height / image.Width);
        if (cy > maxHeight * 635L)
        {
            cy = maxHeight * 635L;
            cx = (long)Math.Round((double)cy * image.Width / image.Height);
        }
        XElement Size(XName name) => new(name, new XAttribute("cx", cx), new XAttribute("cy", cy));
        var picture = new XElement(Pic + "pic",
            new XElement(Pic + "nvPicPr",
                new XElement(Pic + "cNvPr", new XAttribute("id", imageId), new XAttribute("name", label)),
                new XElement(Pic + "cNvPicPr", new XElement(A + "picLocks", new XAttribute("noChangeAspect", 1)))),
            new XElement(Pic + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", image.Id)),
                new XElement(A + "stretch", new XElement(A + "fillRect"))),
            new XElement(Pic + "spPr",
                new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", "0"), new XAttribute("y", "0")), Size(A + "ext")),
                new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
        var drawing = new XElement(W + "drawing", new XElement(Wp + "inline",
            Size(Wp + "extent"),
            new XElement(Wp + "docPr", new XAttribute("id", imageId), new XAttribute("name", label), new XAttribute("descr", label)),
            new XElement(Wp + "cNvGraphicFramePr", new XElement(A + "graphicFrameLocks", new XAttribute("noChangeAspect", 1))),
            new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Pic.NamespaceName), picture))));
        return new XElement(W + "p", new XElement(W + "pPr", Property("pStyle", "Figure"), new XElement(W + "keepNext")),
            new XElement(W + "r", drawing));
    }
}
