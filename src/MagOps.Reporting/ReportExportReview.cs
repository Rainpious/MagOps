using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MagOps.Reporting;

/// <summary>Content check shared by the WinForms template export commands.</summary>
public sealed partial class ReportExportReview
{
    private readonly string path, revision;
    private ReportExportReview(string path, string revision, int fields, int examples, int pending, string[] samples)
    {
        this.path = path;
        this.revision = revision;
        PlaceholderCount = fields;
        ExampleCount = examples;
        PendingCount = pending;
        Examples = samples;
    }
    public int PlaceholderCount { get; }
    public int ExampleCount { get; }
    public int PendingCount { get; }
    public IReadOnlyList<string> Examples { get; }
    public bool ReviewOnly => PlaceholderCount + ExampleCount + PendingCount > 0;

    [GeneratedRegex(@"«[^»\r\n]{1,240}»|\{\{[^}]{1,240}\}\}")]
    private static partial Regex TemplateField();
    [GeneratedRegex(@"示例图|原模板图示|示意图待换|历史样稿|历史名册|历史报告示例|示例数据")]
    private static partial Regex Sample();

    public static ReportExportReview Inspect(string file)
    {
        string path = Path.GetFullPath(file);
        using var stream = WordWorkfilePackage.ReadSaved(path);
        string revision = WordWorkfilePackage.Fingerprint(stream);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        XNamespace w = BasicWordFormat.W;
        var markers = new List<string>();
        int fields = 0, examples = 0, pending = 0;
        foreach (var part in zip.Entries.Where(e => e.FullName == "word/document.xml" ||
                     e.FullName.StartsWith("word/header", StringComparison.Ordinal) ||
                     e.FullName.StartsWith("word/footer", StringComparison.Ordinal) ||
                     e.FullName is "word/footnotes.xml" or "word/endnotes.xml").Where(e => e.Name.EndsWith(".xml", StringComparison.Ordinal)))
        {
            var root = WordWorkfilePackage.Xml(zip, part.FullName);
            foreach (var p in root.Descendants(w + "p"))
            {
                string text = string.Concat(p.Descendants(w + "t").Where(t => t.Ancestors(w + "p").First() == p).Select(t => t.Value));
                Count(TemplateField(), ref fields);
                Count(Sample(), ref examples);
                Count(BasicReportChecks.PendingText(), ref pending);
                void Count(Regex pattern, ref int counter)
                {
                    foreach (Match m in pattern.Matches(text))
                    {
                        if (markers.Count < 6 && !markers.Contains(m.Value)) markers.Add(m.Value);
                        counter++;
                    }
                    text = pattern.Replace(text, " ");
                }
            }
            if (root.Descendants().Any(node => node.Name == w + "ins" || node.Name == w + "del" || node.Name == w + "commentReference"))
            {
                pending++;
                markers.Add("未处理的批注或修订");
            }
        }
        return new(path, revision, fields, examples, pending, markers.ToArray());
    }

    public string Summary => $"占位字段 {PlaceholderCount} 处，示例内容 {ExampleCount} 处，其他待核 {PendingCount} 处。" +
        (Examples.Count > 0 ? Environment.NewLine + string.Join("、", Examples) : "");

    public void Export(string destination, Action<string, string> copy, bool draft = false)
    {
        if (ReviewOnly && !draft) throw new InvalidOperationException("存在未完成内容，只能导出审阅稿。\n" + Summary);
        using var source = WordWorkfilePackage.ReadSaved(path);
        if (WordWorkfilePackage.Fingerprint(source) != revision)
            throw new IOException("导出检查后工作稿已有变动，请重新检查。");
        copy(path, destination);
    }
}
