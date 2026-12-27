using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using static MagOps.Reporting.BasicWordFormat;

namespace MagOps.Reporting;

internal static partial class BasicWordDocument
{
    // Only used when an adopted file is no longer available at its original path.
    // A caption, relationship id or basename is never evidence of identical content.
    internal static Func<string, BasicImage?> PreviousImages(byte[]? prior)
    {
        Dictionary<string, BasicImage>? pictures = null;
        return expected =>
        {
            if (prior == null || expected.Length != 64) return null;
            if (pictures == null)
            {
                pictures = new(StringComparer.OrdinalIgnoreCase);
                using var doc = WordprocessingDocument.Open(new MemoryStream(prior, false), false);
                var main = doc.MainDocumentPart ?? throw new InvalidDataException("工作稿缺少正文。");
                var body = Read(main).Element(W + "body") ?? throw new InvalidDataException("工作稿缺少正文。");
                foreach (var id in body.Elements(W + "sdt").Where(s => Key(s).Length != 0)
                    .Descendants(A + "blip").Attributes(R + "embed").Select(a => a.Value).Distinct())
                {
                    if (!main.TryGetPartById(id, out var part) || part is not ImagePart image) continue;
                    using var source = image.GetStream(FileMode.Open, FileAccess.Read);
                    if (source.CanSeek && source.Length > BasicImage.MaxFileBytes) continue;
                    using var buffer = new MemoryStream();
                    source.CopyTo(buffer);
                    try
                    {
                        var kept = BasicImage.Read(buffer.ToArray());
                        pictures.TryAdd(kept.Hash, kept);
                    }
                    catch (InvalidDataException) { } // An unrelated author-inserted image may use another format.
                }
            }
            return pictures.GetValueOrDefault(expected);
        };
    }

    private static IEnumerable<string> ImageSequence(Dictionary<string, string> images, XElement xml)
    {
        foreach (var picture in xml.Descendants(A + "blip"))
        {
            string id = (string?)picture.Attribute(R + "embed") ?? "";
            if (!images.TryGetValue(id, out var sha)) throw new InvalidDataException("工作稿中的图片引用已失效。");
            yield return sha;
        }
    }

    private static void CheckAdoptedImages(Dictionary<string, string> images, XElement xml, BasicLayout layout)
    {
        if (!ImageSequence(images, xml).SequenceEqual(layout.Figures.Select(f => f.Sha256)) ||
            xml.Descendants(W + "pict").Any() || xml.Descendants(W + "drawing").Count() != layout.Figures.Count)
            layout.Issues.Add(new("图件与工作稿", "正文插图或顺序与本次图件清单不符。请登记新增图件并核实 Word 人工编辑。"));
    }

    // If Word re-encoded a plate while updating fields, do not certify it with the old hash.
    // A draft may also contain author-supplied figures. Compare with its actual staged bytes.
    internal static void VerifyPaginatedContent(byte[] before, byte[] after)
    {
        static (string[] Images, string[] Body, string[] Tables) Sequence(byte[] bytes)
        {
            using var doc = WordprocessingDocument.Open(new MemoryStream(bytes, false), false);
            var main = doc.MainDocumentPart ?? throw new InvalidDataException("分页稿缺少正文。");
            var xml = Read(main);
            var styles = StyleMap(main);
            var toc = new[] { "TOC1", "TOC2" }.Select(s => styles.GetValueOrDefault(s)).OfType<string>().ToHashSet();
            var paragraphs = xml.Descendants(W + "p")
                .Where(p => !toc.Contains((string?)p.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val") ?? ""))
                .Select(StringValue).Where(s => s.Length > 0).ToArray();
            var cells = xml.Descendants(W + "tc").Select(StringValue).ToArray();
            return (ImageSequence(Media(main), xml).ToArray(), paragraphs, cells);
        }
        var expected = Sequence(before);
        var saved = Sequence(after);
        if (!expected.Images.SequenceEqual(saved.Images))
            throw new InvalidDataException("Word 更新目录时改变了图片内容或顺序。请检查 Word 图像压缩设置，或取消分页后保存审阅稿。");
        if (!expected.Tables.SequenceEqual(saved.Tables))
            throw new InvalidDataException("Word 分页前后的表格内容不一致。请检查自动更新的域及表格数据。");
        if (!expected.Body.SequenceEqual(saved.Body))
            throw new InvalidDataException("Word 分页前后的正文内容不一致。请检查引用、自动更新的域及手工修改。");
    }
}
