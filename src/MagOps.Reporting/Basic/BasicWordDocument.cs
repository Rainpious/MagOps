using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using static MagOps.Reporting.BasicWordFormat;

namespace MagOps.Reporting;

public sealed record BasicChange(string Position, string Action, string Before, string After, bool Conflict = false);

internal sealed record BasicWordResult(byte[] Document, List<BasicChange> Changes, Dictionary<string, string> WordEdits);

internal static partial class BasicWordDocument
{
    private static readonly XNamespace Ds = "http://schemas.openxmlformats.org/officeDocument/2006/customXml";
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static XElement Read(OpenXmlPart part)
    {
        using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
        return XElement.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static void Write(OpenXmlPart part, XElement xml)
    {
        using var stream = part.GetStream(FileMode.Create, FileAccess.Write);
        xml.Save(stream, SaveOptions.DisableFormatting);
    }

    private static string StringValue(XElement root) => string.Join("\n", root.DescendantsAndSelf(W + "p")
        .Select(p => string.Concat(p.Descendants().Where(x => x.Name == W + "t" || x.Name == W + "br" || x.Name == W + "tab")
        .Select(t => t.Name == W + "br" ? "\n" : t.Name == W + "tab" ? "\t" : t.Value))).Select(s => s.Trim())).Trim();

    private static XElement? Note(XElement xml) => xml.Descendants(W + "sdt").SingleOrDefault(s => Key(s) == "note");
    private static string NoteValue(XElement xml) => string.Concat(Note(xml)?.Descendants()
        .Where(t => t.Name == W + "t" || t.Name == W + "br" || t.Name == W + "tab")
        .Select(t => t.Name == W + "br" ? "\n" : t.Name == W + "tab" ? "\t" : t.Value) ?? []).Replace("\n　\n", "\n\n").Trim();

    // Word routinely rewrites run boundaries, field results and relationship ids. Compare the text
    // by paragraph and compare image payloads rather than comparing the OpenXML markup.
    private static string Digest(XElement xml, IReadOnlyDictionary<string, string> resources)
    {
        var copy = new XElement(xml);
        Note(copy)?.Remove();
        var pictures = copy.Descendants(A + "blip").Select(b =>
        {
            string id = (string?)b.Attribute(R + "embed") ?? "";
            return resources.TryGetValue(id, out var hash) ? hash : throw new InvalidDataException("工作稿的图片关系缺失或外链尚未嵌入。");
        });
        string links = string.Concat(copy.Descendants(W + "sdt").Select(Key).Where(k => k.StartsWith("ref.", StringComparison.Ordinal)));
        return Hash(StringValue(copy) + "\n" + string.Join("\n", pictures) + links);
    }

    private static string Brief(XElement xml) => StringValue(xml);
    private static CustomXmlPart StatePart(MainDocumentPart main)
        => main.CustomXmlParts.SingleOrDefault(p => Read(p).Name == M + "state")
           ?? throw new InvalidDataException("未找到基础成果版装配记录。请保留原稿并检查是否另存时移除了内容控件或自定义 XML。");

    private static (MainDocumentPart Main, CustomXmlPart State) Initialize(WordprocessingDocument doc)
    {
        var main = doc.AddMainDocumentPart();
        Write(main.AddNewPart<StyleDefinitionsPart>(), Styles());
        Write(main.AddNewPart<FooterPart>("footer"), Footer());
        Write(main.AddNewPart<DocumentSettingsPart>(), new XElement(W + "settings", new XAttribute(XNamespace.Xmlns + "w", W),
            Property("zoom", "bestFit"), Property("defaultTabStop", 420), Property("updateFields", 1),
            new XElement(W + "compat", new XElement(W + "compatSetting", Attr("name", "compatibilityMode"),
                Attr("uri", "http://schemas.microsoft.com/office/word"), Attr("val", "15"))),
            new XElement(W + "doNotAutoCompressPictures")));
        var custom = main.AddCustomXmlPart(CustomXmlPartType.CustomXml);
        Write(custom.AddNewPart<CustomXmlPropertiesPart>(), new XElement(Ds + "datastoreItem",
            new XAttribute(XNamespace.Xmlns + "ds", Ds), new XAttribute(Ds + "itemID", Guid.NewGuid().ToString("B").ToUpperInvariant()),
            new XElement(Ds + "schemaRefs", new XElement(Ds + "schemaRef", new XAttribute(Ds + "uri", M.NamespaceName)))));
        return (main, custom);
    }

    private static XElement Document() => new(W + "document",
        new XAttribute(XNamespace.Xmlns + "w", W), new XAttribute(XNamespace.Xmlns + "r", R),
        new XAttribute(XNamespace.Xmlns + "wp", Wp), new XAttribute(XNamespace.Xmlns + "a", A),
        new XAttribute(XNamespace.Xmlns + "pic", Pic), new XElement(W + "body"));

    private static void CheckCurrent(XElement xml, MainDocumentPart main)
    {
        if (HasRevisions(xml))
            throw new InvalidDataException("工作稿有未处理的修订。请在 Word 中逐项接受或拒绝修订后保存并关闭。");
        if (main.VbaProjectPart != null || main.ExternalRelationships.Any() || main.EmbeddedObjectParts.Any() ||
            main.AlternativeFormatImportParts.Any() || xml.Descendants(W + "object").Any() || xml.Descendants(W + "altChunk").Any())
            throw new InvalidDataException("工作稿含外部对象或未嵌入的内容，请在副本中改用内嵌图片和正文。");
    }

    private static Dictionary<string, string> Media(MainDocumentPart main)
    {
        var result = new Dictionary<string, string>();
        foreach (var image in main.ImageParts)
        {
            using var stream = image.GetStream(FileMode.Open, FileAccess.Read);
            result.Add(main.GetIdOfPart(image), Convert.ToHexString(SHA256.HashData(stream)));
        }
        return result;
    }

    private static void AddImages(MainDocumentPart main, XElement xml, BasicLayout layout, Dictionary<string, string> old)
    {
        foreach (var b in xml.Descendants(A + "blip"))
        {
            string id = (string?)b.Attribute(R + "embed") ?? "";
            if (!layout.Images.TryGetValue(id, out var image)) continue;
            var match = old.FirstOrDefault(x => x.Value == image.Hash);
            if (match.Key != null) { b.SetAttributeValue(R + "embed", match.Key); continue; }
            if (old.ContainsKey(id)) throw new InvalidDataException("图片标识冲突，请重新选择来源。");
            var part = main.AddImagePart(image.Png ? ImagePartType.Png : ImagePartType.Jpeg, id);
            using var stream = new MemoryStream(image.Bytes, false);
            part.FeedData(stream);
            old[id] = image.Hash;
        }
        var used = xml.DescendantsAndSelf().Attributes().Where(a => a.Name.Namespace == R).Select(a => a.Value).ToHashSet();
        foreach (var id in old.Keys.Where(id => !used.Contains(id))) main.DeletePart(id);
        int index = 1;
        foreach (var shape in xml.Descendants(Wp + "docPr")) shape.SetAttributeValue("id", index++);
    }

    internal static BasicWordResult Render(string project, string area, BasicReportData data, BasicLayout layout,
        byte[]? current, bool restoreAutomatic)
    {
        var changes = new List<BasicChange>();
        var edits = new Dictionary<string, string>();
        using var target = new MemoryStream();
        if (current != null) { target.Write(current); target.Position = 0; }
        var hashes = layout.Images.ToDictionary(x => x.Key, x => x.Value.Hash);
        using (var doc = current == null ? WordprocessingDocument.Create(target, WordprocessingDocumentType.Document) :
                  WordprocessingDocument.Open(target, true))
        {
            MainDocumentPart main;
            CustomXmlPart custom;
            XElement xml;
            XElement? previous = null;
            if (current == null)
            {
                (main, custom) = Initialize(doc);
                xml = Document();
            }
            else
            {
                main = doc.MainDocumentPart ?? throw new InvalidDataException("工作稿缺少正文。");
                custom = StatePart(main);
                previous = Read(custom);
                if ((string?)previous.Attribute("version") != "1" || (string?)previous.Attribute("project") != project ||
                   (string?)previous.Attribute("area") != area)
                    throw new InvalidDataException("现有基础成果工作稿不属于当前项目和工区，或文件版本不兼容。");
                xml = Read(main);
                CheckCurrent(xml, main);
            }
            var body = xml.Element(W + "body") ?? throw new InvalidDataException("工作稿正文无法读取。");
            var existing = body.Elements(W + "sdt").Where(x => Key(x).Length > 0).ToList();
            var oldMedia = Media(main);
            // Only a declared optional block can be retired. A user-edited table requires
            // the same explicit conflict resolution as other automatic regions.
            void Retire(string key, string label, string adjacentBefore, string? adjacentAfter)
            {
                if (previous?.Elements(M + "part").SingleOrDefault(e => (string?)e.Attribute("key") == key) is not { } retired) return;
                int at = existing.FindIndex(x => Key(x) == key);
                string? after = at >= 0 && at + 1 < existing.Count ? Key(existing[at + 1]) : null;
                if (at < 1 || Key(existing[at - 1]) != adjacentBefore || after != adjacentAfter ||
                    (string?)retired.Attribute("hash") is not { Length: > 0 } saved)
                    throw new InvalidDataException(label + "控件已删除、移动或缺少基线，请先核对工作稿。");
                var table = existing[at];
                bool modified = Digest(table, oldMedia) != saved;
                string action = key switch { "crossTable" => "撤下交点表", "pairStatistics" => "撤下静态一致性统计表", _ => "撤下附件目录" };
                changes.Add(new(label, modified ? "撤下时发现 Word 编辑" : action, Brief(table), "", modified));
                table.Remove();
                existing.RemoveAt(at);
            }
            if (!layout.Blocks.Any(x => x.Key == "pairStatistics"))
                Retire("pairStatistics", "静态一致性对比", "groundFig", "precision");
            if (data.CrossingSelection == null) Retire("crossTable", "联络线交点统计表", "repeatFig", "cross");
            if (data.Attachments.Count == 0) Retire("attachmentIndex", "随附资料", "text.Recommendations", null);
            // Early basic drafts predate the optional trial and crossing blocks.
            // A missing control that was recorded in the prior baseline is always an error.
            var additions = new HashSet<string>();
            if (previous != null)
                foreach (var key in new[] { "stats.Air", "stats.Ground", "stats.Gps", "crossTable", "attachmentIndex", "pairStatistics" })
                    if (!previous.Elements(M + "part").Any(e => (string?)e.Attribute("key") == key)) additions.Add(key);
            if (previous != null && !existing.Select(Key).SequenceEqual(layout.Blocks.Select(b => b.Key).Where(k => !additions.Contains(k))))
                throw new InvalidDataException("工作稿章节控件有增删或顺序发生变化。请保留当前文档，恢复基础成果版控件后再装配。");
            var styles = StyleMap(main);
            string workNote = data["WorkNote"].ReplaceLineEndings("\n");
            var state = new XElement(M + "state", new XAttribute("version", 1), new XAttribute("project", project),
                new XAttribute("area", area), new XAttribute("note", Hash(workNote)));
            int index = 0;
            foreach (var b in layout.Blocks)
            {
                XElement incoming = new(b.Content);
                ApplyStyleMap(incoming, styles);
                string digest = Digest(incoming, hashes);
                state.Add(new XElement(M + "part", new XAttribute("key", b.Key), new XAttribute("hash", digest)));
                if (previous == null)
                {
                    body.Add(incoming);
                    if (b.Key == "index")
                    {
                        body.Add(Contents());
                        body.Add(new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "spacing", Attr("line", "20"),
                            Attr("lineRule", "exact"), Attr("before", 0), Attr("after", 0)), Section(false))));
                    }
                    continue;
                }
                if (additions.Contains(b.Key))
                {
                    var next = index < existing.Count ? existing[index] : body.Element(W + "sectPr")
                        ?? throw new InvalidDataException("工作稿缺少末尾分节信息，请先核对。");
                    next.AddBeforeSelf(incoming);
                    string label = b.Key switch { "crossTable" => "新增交点表", "attachmentIndex" => "新增附件目录", _ => "新增试验引用" };
                    changes.Add(new(b.Label, label, "", Brief(incoming)));
                    continue;
                }
                var actual = existing[index++];
                string stored = (string?)previous.Elements(M + "part").SingleOrDefault(e => (string?)e.Attribute("key") == b.Key)?.Attribute("hash")
                    ?? throw new InvalidDataException("工作稿缺少更新基线：" + b.Label);
                string live = Digest(actual, oldMedia);
                bool user = live != stored, source = stored != digest || restoreAutomatic && !b.Author && live != digest;
                if (b.Key == "workTable")
                {
                    var note = Note(actual) ?? throw new InvalidDataException("表 1-1 备注控件已移除，请保留控件再修改备注。");
                    string noteText = NoteValue(actual), before = (string?)previous.Attribute("note") ?? "";
                    bool changed = Hash(noteText) != before, next = Hash(workNote) != before;
                    if (changed && noteText != workNote)
                    {
                        edits["WorkNote"] = noteText;
                        changes.Add(new("表 1-1 备注", next ? "两处均有改动" : "保留 Word 备注", noteText, data["WorkNote"], next));
                    }
                    if (!next || noteText == workNote) Note(incoming)!.ReplaceWith(new XElement(note));
                    else
                    {
                        changes.Add(new("工作量备注", "更新", noteText, data["WorkNote"]));
                        if (!source)
                        {
                            note.ReplaceWith(new XElement(Note(incoming)!));
                            if (user) changes.Add(new(b.Label, "保留 Word 编辑", Brief(actual), Brief(incoming)));
                            continue;
                        }
                    }
                }
                if (live == digest) continue;
                if (b.Author && source && BasicFigureReference.Refreshed(actual, incoming, StringValue) is { } refreshed &&
                    Digest(refreshed, oldMedia) == digest)
                {
                    changes.Add(new(b.Label, "更新引用", Brief(actual), Brief(refreshed)));
                    actual.ReplaceWith(refreshed);
                    continue;
                }
                if (user && b.Author)
                {
                    string key = b.Key == "cross" ? "Cross" : b.Key["text.".Length..];
                    edits[key] = BasicFigureReference.AuthoredValue(actual, StringValue);
                }
                if (!source)
                {
                    changes.Add(new(b.Label, "保留 Word 编辑", Brief(actual), Brief(incoming)));
                    if (!b.Author) layout.Issues.Add(new(b.Label, "Word 中的自动取数区域与字典不同，请核对后在字典中同步。"));
                    continue;
                }
                changes.Add(new(b.Label, user ? "两处均有改动" : "更新", Brief(actual), Brief(incoming), user));
                actual.ReplaceWith(incoming);
            }
            if (previous == null)
            {
                changes.Add(new("新建基础成果报告", "新建", "", $"五章，{layout.Images.Count} 张不同图像"));
                body.Add(Section(true));
            }
            if (edits.Count > 0)
                layout.Issues.Add(new("人工内容", "请先将 Word 中已改的正文和备注读回采用字典，再生成签审候选稿。"));
            ReviewText(data, layout, body);
            ReviewAuxiliaryParts(data, layout, main);
            if (xml.Descendants(W + "commentRangeStart").Any() || xml.Descendants(W + "commentReference").Any() ||
                main.WordprocessingCommentsPart is { } comments && Read(comments).Elements(W + "comment").Any())
                layout.Issues.Add(new("文档批注", "工作稿含批注，请在签审前逐条处理。"));
            // Inserting an earlier reference can give a newly-generated nested control
            // the same numeric id as a retained one. Word requires distinct ids on save.
            var ids = new HashSet<string>();
            int nextId = 300000;
            foreach (var id in body.Descendants(W + "sdtPr").Elements(W + "id").Attributes(W + "val"))
            {
                if (ids.Add(id.Value)) continue;
                do { id.Value = (++nextId).ToString(System.Globalization.CultureInfo.InvariantCulture); } while (!ids.Add(id.Value));
            }
            AddImages(main, xml, layout, oldMedia);
            CheckAdoptedImages(oldMedia, xml, layout);
            Write(custom, state);
            Write(main, xml);
        }
        var bytes = target.ToArray();
        Validate(bytes, current == null);
        return new(bytes, changes, edits);
    }

    internal static byte[] Candidate(byte[] work)
    {
        using var stream = new MemoryStream();
        stream.Write(work); stream.Position = 0;
        using (var doc = WordprocessingDocument.Open(stream, true))
        {
            var main = doc.MainDocumentPart!;
            var xml = Read(main);
            CheckCurrent(xml, main);
            var cover = xml.Descendants(W + "sdt").Single(s => Key(s) == "cover");
            cover.Descendants(W + "p").Where(p => StringValue(p) == "审阅稿").Remove();
            foreach (var region in xml.Descendants(W + "sdt").Where(s => Key(s).Length > 0).Reverse().ToArray())
                region.ReplaceWith(region.Element(W + "sdtContent")!.Elements().ToArray());
            var text = StringValue(xml);
            if (BasicReportChecks.PendingText().IsMatch(text) || text.Contains("审阅稿", StringComparison.Ordinal))
                throw new InvalidDataException("文档仍有审阅提示、占位内容或错误引用，请检查工作稿。");
            main.DeletePart(StatePart(main));
            Write(main, xml);
        }
        var result = stream.ToArray();
        Validate(result, false);
        return result;
    }

    internal static void Validate(byte[] bytes, bool schema)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(bytes, false), false);
        var main = doc.MainDocumentPart ?? throw new InvalidDataException("生成的 Word 缺少正文。");
        var xml = Read(main);
        if (xml.Descendants(A + "blip").Any(b => !main.TryGetPartById((string?)b.Attribute(R + "embed") ?? "", out var p) || p is not ImagePart))
            throw new InvalidDataException("报告存在未嵌入的图片。");
        if (!schema) return; // Word may add extension elements after a manual edit.
        var errors = new OpenXmlValidator(FileFormatVersions.Office2019).Validate(doc).Take(8).ToArray();
        if (errors.Length != 0) throw new InvalidDataException("报告结构检查失败：" + string.Join("；", errors.Select(x => x.Path?.XPath + " " + x.Description)));
    }
}
