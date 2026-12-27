using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using static MagOps.Reporting.BasicWordFormat;

namespace MagOps.Reporting;

// An author refers to the purpose and, when necessary, the block or repeat-pair name.
// The rendered Word number is only a display value. It can change on the next assembly.
public static partial class BasicFigureReference
{
    public static string Mark(string role, string block = "") =>
        "〔图·" + role + (string.IsNullOrWhiteSpace(block) ? "" : "·" + block.Trim()) + "〕";

    [GeneratedRegex(@"〔图·(?<role>[^·〔〕\r\n]+)(?:·(?<block>[^〔〕\r\n]+))?〕|〔值·(?<name>[^·〔〕\r\n]+)〕|〔附件·(?<attachment>[^〔〕\r\n]+)〕")]
    private static partial Regex MarkPattern();

    private static string KeyFor(string mark, string display) =>
        "ref." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(mark + "\n" + display)))[..20];

    internal static void Resolve(BasicLayout layout, BasicReportData data, BasicAmounts amounts)
    {
        int id = 200000;
        var rendered = BasicValueReference.All.ToDictionary(f => f.Name, f => f.Display(data, amounts));
        foreach (var block in layout.Blocks)
        {
            // The signature, work table and automatic image captions are not author paragraphs.
            if (!block.Author && block.Key is not ("totals" or "qualitySummary")) continue;
            foreach (var node in block.Content.Descendants(W + "t").Where(n => n.Value.Contains("〔图·") || n.Value.Contains("〔值·") || n.Value.Contains("〔附件·")).ToList())
            {
                string original = node.Value;
                var runs = new List<XElement>();
                int pos = 0;
                foreach (Match match in MarkPattern().Matches(original))
                {
                    if (pos < match.Index) runs.Add(TextRun(original[pos..match.Index]));
                    if (match.Groups["attachment"].Success)
                    {
                        string name = match.Groups["attachment"].Value;
                        int index = data.Attachments.FindIndex(item => item.Name == name);
                        string targetName = index < 0 ? "〔待补·附件 " + name + "〕" : "附件 " + (index + 1);
                        if (index < 0 || match.Value.Length > 100)
                        {
                            layout.Issues.Add(new(block.Label, index < 0 ? "找不到随附资料 " + name : "随附资料文件名过长，请缩短后再插入自动引用。"));
                            runs.Add(TextRun(targetName));
                        }
                        else runs.Add(Managed(KeyFor(match.Value, targetName), match.Value, ++id, [TextRun(targetName)]));
                        pos = match.Index + match.Length;
                        continue;
                    }
                    if (match.Groups["name"].Success)
                    {
                        string name = match.Groups["name"].Value;
                        string value = rendered.GetValueOrDefault(name, "");
                        if (value.Length == 0)
                        {
                            string problem = rendered.ContainsKey(name) ? "引用值缺失或逐线统计不完整" : "没有对应的字典字段";
                            layout.Issues.Add(new(block.Label, match.Value + " " + problem));
                            value = "〔待补·" + name + "〕";
                        }
                        if (match.Value.Length > 100) runs.Add(TextRun(value));
                        else runs.Add(Managed(KeyFor(match.Value, value), match.Value, ++id, [TextRun(value)]));
                        pos = match.Index + match.Length;
                        continue;
                    }
                    string role = match.Groups["role"].Value;
                    string target = match.Groups["block"].Value.Trim();
                    var hits = layout.Figures.Where(f => f.Role == role && (target.Length == 0 || f.Block.Trim() == target)).ToList();
                    string display;
                    if (hits.Count != 1 || match.Value.Length > 100)
                    {
                        string reason = hits.Count == 0 ? "没有对应图件" :
                            hits.Count > 1 ? "对应多幅图，请进一步指定区块或线号" : "引用名称过长，请缩短区块或线号";
                        layout.Issues.Add(new(block.Label, match.Value + " " + reason));
                        display = "〔待补·图号 " + role + (target.Length > 0 ? " " + target : "") + "〕";
                    }
                    else display = "图 " + hits[0].Number;
                    if (match.Value.Length > 100) runs.Add(TextRun(display));
                    else runs.Add(Managed(KeyFor(match.Value, display), match.Value, ++id, [TextRun(display)]));
                    pos = match.Index + match.Length;
                }
                if (pos < original.Length) runs.Add(TextRun(original[pos..]));
                string rest = MarkPattern().Replace(original, "");
                if (rest.Contains("〔图·", StringComparison.Ordinal) || rest.Contains("〔值·", StringComparison.Ordinal) || rest.Contains("〔附件·", StringComparison.Ordinal))
                    layout.Issues.Add(new(block.Label, "自动引用缺少名称或结束标记。请重新插入。"));
                node.Parent!.ReplaceWith(runs);
            }
        }
    }

    private static bool Dynamic(XElement anchor, out string mark)
    {
        mark = (string?)anchor.Element(W + "sdtPr")?.Element(W + "alias")?.Attribute(W + "val") ?? "";
        string display = string.Concat(anchor.Descendants(W + "t").Select(t => t.Value));
        return Key(anchor) == KeyFor(mark, display) && MarkPattern().IsMatch(mark);
    }

    // Only refresh the nested values when the surrounding author's words and the
    // reference targets already agree. The parent paragraph may carry Word formatting.
    internal static XElement? Refreshed(XElement live, XElement incoming, Func<XElement, string> read)
    {
        static IEnumerable<XElement> Links(XElement block) => block.Descendants(W + "sdt")
            .Where(s => Key(s).StartsWith("ref.", StringComparison.Ordinal));
        if (!Links(live).Any() || AuthoredValue(live, read) != AuthoredValue(incoming, read)) return null;
        var copy = new XElement(live);
        var replacements = new Queue<XElement>(Links(incoming));
        foreach (var anchor in Links(copy).ToList())
        {
            if (!Dynamic(anchor, out var mark))
            {
                anchor.ReplaceWith(anchor.Element(W + "sdtContent")?.Nodes().ToList());
                continue;
            }
            if (!replacements.TryDequeue(out var value) || !Dynamic(value, out var next) || next != mark) return null;
            var updated = new XElement(value);
            if (anchor.Element(W + "sdtPr")?.Element(W + "id") is { } id)
                updated.Element(W + "sdtPr")!.Element(W + "id")!.ReplaceWith(new XElement(id));
            anchor.ReplaceWith(updated);
        }
        return replacements.Count == 0 ? copy : null;
    }

    internal static string AuthoredValue(XElement region, Func<XElement, string> read)
    {
        var copy = new XElement(region);
        foreach (var anchor in copy.Descendants(W + "sdt").Where(s => Key(s).StartsWith("ref.", StringComparison.Ordinal)).ToList())
        {
            // Preserve a deliberate manual override. Only reconstruct an unchanged dynamic reference.
            if (Dynamic(anchor, out var mark))
                anchor.ReplaceWith(TextRun(mark));
        }
        return read(copy);
    }
}
