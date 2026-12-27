using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace MagOps.Reporting;

// This list is opt-in. Adopting a source, a plot, or a trial never authorises copying it
// into the standalone report folder.
public sealed class ReportAttachment
{
    public const string Corners = "工作范围拐点", Lines = "逐线质量统计", Repeats = "重复线检查统计",
        Pairs = "重复线配对明细", Crossings = "联络线交点明细", Trials = "静态试验统计", FileKind = "随附文件";
    public static IReadOnlyList<string> Tables { get; } = [Corners, Lines, Trials, Repeats, Pairs, Crossings];

    [DisplayName("附件文件名")] public string Name { get; set; } = "";
    [DisplayName("生成或选用方式")] public string Kind { get; set; } = "";
    [DisplayName("选用文件")] public string Path { get; set; } = "";
    [DisplayName("选用文件 SHA256")] public string Sha256 { get; set; } = "";

    public static ReportAttachment Table(string kind) => Tables.Contains(kind)
        ? new() { Name = kind + ".csv", Kind = kind }
        : throw new InvalidDataException("请选择可生成的报告附表。");

    public static ReportAttachment SelectFile(string file)
    {
        var path = System.IO.Path.GetFullPath(file);
        string name = System.IO.Path.GetFileName(path);
        ValidateName(name);
        var result = new ReportAttachment
        {
            Kind = FileKind, Path = path, Name = name,
            Sha256 = BasicAttachments.CheckFile(path).Hash
        };
        result.Validate();
        return result;
    }

    public static string Mark(string name) => "〔附件·" + name + "〕";

    internal void Validate()
    {
        ValidateName(Name);
        if (Kind == FileKind)
        {
            if (string.IsNullOrWhiteSpace(Path) || System.IO.Path.GetFileName(Path) != Name ||
                Sha256.Length != 64 || !Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("随附文件名、来源或指纹不完整，请重新选用。");
        }
        else if (!Tables.Contains(Kind) || Name != Kind + ".csv" || Path.Length != 0 || Sha256.Length != 0)
            throw new InvalidDataException("附表类型与文件名不符，请重新选择。");
    }

    internal static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 ||
            name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format || c is '〔' or '〕') ||
            name.Contains('/') || name.Contains('\\') || name.Contains(':') || name.StartsWith('.') || name.EndsWith('.') ||
            System.IO.Path.GetExtension(name).ToLowerInvariant() is not (".pdf" or ".csv" or ".png" or ".jpg" or ".jpeg") ||
            System.Text.RegularExpressions.Regex.IsMatch(name.Split('.')[0].Trim().ToUpperInvariant(),
                @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])$"))
            throw new InvalidDataException("附件须使用独立文件名，支持 PDF、CSV、PNG 或 JPEG。");
    }
}

public sealed record BasicAttachmentInfo(string Name, string Kind, long Length, int? Rows, string Sha256);
internal sealed record PreparedAttachment(BasicAttachmentInfo Info, string Source, byte[]? Content);

internal static class BasicAttachments
{
    private static bool Formula(string s)
    {
        string value = s.TrimStart(' ', '\r', '\n', '\t', '\uFEFF', '　');
        return value.Length != 0 && value[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠' &&
            !(double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v));
    }

    internal static (long Size, int? Rows, string Hash) CheckFile(string path, string? expectedHash = null)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("请选择实际文件，不能以链接作为附件。");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".png" or ".jpg" or ".jpeg" && file.Length > BasicImage.MaxFileBytes)
            throw new InvalidDataException("单幅附件图超过 100 MB，请改用适合印刷的分辨率。");
        string hash = Convert.ToHexString(SHA256.HashData(file));
        if (file.Length == 0 || expectedHash != null && !hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("随附文件为空或选用后已变化，请核对后重新选用。");
        int? rows = null;
        if (extension == ".pdf") BasicReportStore.CheckPdfFile(path);
        else if (extension == ".csv")
        {
            int width = -1, n = 0;
            try
            {
                using var parser = ReportCsvColumns.Open(path);
                while (!parser.EndOfData)
                {
                    long line = parser.LineNumber;
                    string[] cells = parser.ReadFields() ?? [];
                    if (width < 0) width = cells.Length;
                    if (cells.Length != width || cells.Any(v => v.Contains('\0') || Formula(v)))
                        throw new InvalidDataException($"随附 CSV 第 {line} 行列数不同，含控制符或公式样式文本，请先核实文件。");
                    n++;
                }
            }
            catch (MalformedLineException ex)
            { throw new InvalidDataException($"随附 CSV 第 {ex.LineNumber} 行格式不完整，请检查引号和分隔符。", ex); }
            catch (DecoderFallbackException ex)
            { throw new InvalidDataException("随附 CSV 编码无法识别，请另存为 UTF-8 后重选。", ex); }
            if (n < 2 || width < 1) throw new InvalidDataException("随附 CSV 应包含表头和资料行。");
            rows = n - 1;
        }
        else
        {
            file.Position = 0;
            byte[] bytes = new byte[checked((int)file.Length)];
            file.ReadExactly(bytes);
            var image = BasicImage.Read(bytes);
            if (image.Png != (extension == ".png")) throw new InvalidDataException("附件图片格式与后缀不符。");
        }
        return (file.Length, rows, hash);
    }

    internal static void Prepare(BasicLayout layout, BasicReportData data)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in data.Attachments)
        {
            try
            {
                item.Validate();
                if (!names.Add(item.Name.Normalize())) throw new InvalidDataException("附件重名。请从原位置另存并重新选用。");
                if (item.Kind == ReportAttachment.FileKind)
                {
                    string path = Path.GetFullPath(item.Path);
                    if (!File.Exists(path)) layout.MissingFiles.Add(path);
                    else layout.Sources.Add(new("随附文件 · " + item.Name, path, ReportSnapshotBuilder.Hash(path)));
                    var check = CheckFile(item.Path, item.Sha256);
                    layout.Prepared.Add(new(new(item.Name, item.Kind, check.Size, check.Rows, item.Sha256), path, null));
                }
                else
                {
                    byte[] bytes = Table(data, item.Kind, out int rows);
                    layout.Prepared.Add(new(new(item.Name, item.Kind, bytes.Length, rows,
                        Convert.ToHexString(SHA256.HashData(bytes))), "", bytes));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                MalformedLineException or ArgumentException or NotSupportedException or OverflowException)
            { layout.Issues.Add(new("随附资料", item.Name + "　" + ex.Message)); }
        }
    }

    private static byte[] Table(BasicReportData d, string type, out int rows)
    {
        using var buffer = new MemoryStream();
        using var writer = new StreamWriter(buffer, new UTF8Encoding(true), leaveOpen: true) { NewLine = "\r\n" };
        int count = 0;
        void Row(params object?[] fields)
        {
            string Field(object? value)
            {
                string text = value switch
                {
                    null => "",
                    bool flag => flag ? "是" : "否",
                    double number => number.ToString("R", CultureInfo.InvariantCulture),
                    IFormattable valueType => valueType.ToString(null, CultureInfo.InvariantCulture),
                    _ => value.ToString() ?? ""
                };
                if (Formula(text) || text.Contains('\0'))
                    throw new InvalidDataException($"第 {count + 1} 行包含公式样式文本或控制符，请核实原值。");
                return text.IndexOfAny([',', '"', '\r', '\n']) < 0 ? text : '"' + text.Replace("\"", "\"\"") + '"';
            }
            writer.WriteLine(string.Join(",", fields.Select(Field)));
            count++;
        }
        switch (type)
        {
            case ReportAttachment.Corners:
                Row("区块", "环号", "拐点编号", "经度（WGS 84，°E）", "纬度（WGS 84，°N）");
                foreach (var p in d.Corners) Row(p.Block, p.Ring, p.Name, p.Longitude, p.Latitude);
                break;
            case ReportAttachment.Lines:
                Row("区块", "测线号", "设计线号", "平均偏航距（m）", "最大偏航距（m）", "偏航有效点", "平均离地飞高（m）",
                    "飞高有效点", "动态噪声（nT）", "有效窗口", "噪声仅供参考");
                foreach (var l in d.Lines) Row(l.Block, l.Line, l.Design, l.Offset, l.MaxOffset, l.OffsetPoints,
                    l.Height, l.HeightPoints, l.Noise, l.Windows, l.Noise == null ? null : l.NoiseReference);
                break;
            case ReportAttachment.Trials:
                Row("试验名称", "类型", "开始 UTC", "结束 UTC", "原始点数", "抽点记录数", "时长（s）", "间隔（s）",
                    "有效窗口", "静态噪声（nT）", "平面重复性（m）", "高程重复性（m）", "有效磁值点数");
                foreach (var t in d.Trials) Row(t.Name, t.Kind, t.Start, t.End, t.InputPoints, t.ResampledPoints, t.Duration,
                    t.Interval, t.Windows, t.Noise, t.Plane, t.Vertical, t.ValidMagneticPoints);
                break;
            case ReportAttachment.Repeats:
                Row("线号或配对名", "长度（km）", "总点数", "计算点数", "剔除点数", "均方根误差（nT）", "仅作参考");
                foreach (var r in d.Repeats) Row(r.Name, r.Km, r.Total, r.Used, r.Removed, r.Error, r.ReferenceOnly);
                break;
            case ReportAttachment.Pairs:
                var items = d.Evidence.Where(e => e.Role == BasicRepeatBatch.SourceRole).ToList();
                if (d.RepeatSelection is not { } selection || items.Count != 1)
                    throw new InvalidDataException("请先引用重复线配对明细。");
                var batch = new BasicRepeatBatch(items[0].Path);
                if (!batch.Matches(d) || batch.Sha256 != items[0].Sha256 || batch.Sha256 != selection.Sha256)
                    throw new InvalidDataException("重复线点对与采用记录不一致。");
                Row("配对名称", "连续段", "点对编号", "起点距（m）", "原测磁场（nT）", "重复测量磁场（nT）", "是否采用", "剔除原因");
                foreach (var line in batch.Series)
                foreach (var p in line.Points) Row(line.Name, p.Segment, p.PointId, p.DistanceM, p.OriginalNt, p.RepeatNt, p.Included, p.Reason);
                break;
            case ReportAttachment.Crossings:
                if (d.CrossingSelection is not { Archive: false } c)
                    throw new InvalidDataException("请先引用列明处理版本、坐标系和剔除理由的交点明细。");
                Row("主测线号", "联络线号", "交点编号", "东坐标（m）", "北坐标（m）", "主测磁值（nT）", "联络磁值（nT）", "差值（nT）",
                    "磁通道", "处理版本", "坐标系", "是否采用", "剔除原因");
                foreach (var p in c.Points) Row(p.Main, p.Tie, p.Id, p.X, p.Y, p.MainNt, p.TieNt,
                    p.DifferenceNt, c.Channel, c.Version, c.Crs, p.Included, p.Reason);
                break;
        }
        writer.Flush();
        rows = count - 1;
        if (rows < 1) throw new InvalidDataException("所选附表没有资料行，请补资料或撤下该项。");
        return buffer.ToArray();
    }
}
