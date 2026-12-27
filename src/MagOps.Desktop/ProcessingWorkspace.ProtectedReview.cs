using System.Globalization;
using System.Text;
using MagOps.Infrastructure.Services;
using Microsoft.VisualBasic.FileIO;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    // Keep the profile measures together. "保护空白样点" belongs to interpolation coverage.
    private const string SegmentCounts = "保护选段 / 可比较局部峰谷段";
    private const string PolarityCounts = "局部主极性反转 / 变平 / 正负并列";
    private static readonly string[] ProfileMeasures =
    [
        SegmentCounts, PolarityCounts,
        "局部主振幅最大绝对变化 nT", "局部主峰谷位置变化段", "局部主峰谷最大沿线位移 m",
        "保护点 / 共同有效", "保护点丢失 / 新增 / 双缺 / 坐标缺失", "保护点基线"
    ];

    private static string ProtectedReview(ProcessingArtifact? artifact)
    {
        const string title = "【保护段复核】";
        if (artifact == null) return title + "尚未执行本步，暂无回采结果。";
        var stats = artifact.Statistics;
        if (!stats.ContainsKey(SegmentCounts))
            return title + "本步没有可用的保护选段。请核对网格化保护行及上游屏蔽状态。";

        var text = new StringBuilder(title).AppendLine("按各连续段首尾连线比较局部峰谷。");
        foreach (var key in ProfileMeasures)
            if (stats.TryGetValue(key, out var value)) text.AppendLine($"{key}    {value}");
        if (!stats.ContainsKey(PolarityCounts))
            text.AppendLine("缺少连续共同有效位置，无法比较局部峰谷。");
        else if (!stats.ContainsKey("局部主峰谷最大沿线位移 m"))
            text.AppendLine("未报告主峰谷最大位移。并列或缺少极值时无法定位。");

        // Called only on opening the statistics tab. Never load the full point audit or scan all segments.
        const int limit = 8;
        try
        {
            using var file = File.OpenRead(Path.Combine(artifact.Directory, "protected-segments.csv"));
            using var reader = new TextFieldParser(file, Encoding.UTF8, true) { TrimWhiteSpace = false };
            reader.SetDelimiters(",");
            var headers = reader.ReadFields() ?? throw new InvalidDataException();
            if (reader.EndOfData) throw new InvalidDataException();
            text.AppendLine("原数据行从 1 起算。沿线位移按记录顺序计，— 表示不可比。");
            for (int i = 0; i < limit && !reader.EndOfData; i++)
            {
                var fields = reader.ReadFields();
                if (fields?.Length != headers.Length) throw new InvalidDataException();
                text.AppendLine(ProfileRow(headers.Zip(fields).ToDictionary(p => p.First, p => p.Second)));
            }
            if (!reader.EndOfData) text.AppendLine($"仅列前 {limit} 个连续段。完整明细可另存保护段评价 CSV。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MalformedLineException
            or InvalidDataException or KeyNotFoundException or ArgumentException)
        {
            text.AppendLine("保护段明细缺失或无法完整读取，请核对本步 protected-segments.csv。");
        }
        return text.ToString().TrimEnd();
    }

    private static string ProfileRow(Dictionary<string, string> r)
    {
        string line = r["Line"].ReplaceLineEndings(" ");
        string where = $"{line}  行 {r["FirstRecordId"]}–{r["LastRecordId"]}    ";
        string gap = r["Coverage"] switch
        {
            "Lost" => "回采丢失", "Gained" => "新增覆盖", "MissingBoth" => "前后均缺测",
            "InvalidPosition" => "坐标缺失", "Common" => "", _ => "覆盖状态未知"
        };
        if (gap.Length > 0) return where + gap + "，不跨缺口比较。";
        string from = r["PolarityBefore"], to = r["PolarityAfter"];
        if (from == "" || to == "") return where + "连续有效位置不足。";
        static string Polarity(string value) => value switch
        {
            "Peak" => "峰", "Trough" => "谷", "Tie" => "正负并列", "Flat" => "平", _ => "未知"
        };
        static string Signed(string value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v)
                ? (v > 0 ? "+" : "") + v.ToString("G6", CultureInfo.InvariantCulture) : "—";
        string Shift(string feature) => r[feature + "BeforeTied"] == "1" || r[feature + "AfterTied"] == "1"
            ? "位置并列" : Signed(r[feature + "ShiftAlongM"]);
        string change = r["PolarityFlip"] == "1" ? "（反转）" : to == "Flat" && from != "Flat" ? "（变平）" : "";
        string main = Shift("Dominant");
        if (main is not ("—" or "位置并列"))
            main += $"（{r["DominantBeforeRecordId"]}→{r["DominantAfterRecordId"]}）";
        return where + $"{Polarity(from)}→{Polarity(to)}{change}    主振幅变化 {Signed(r["AmplitudeChangeNt"])} nT"
            + $"\r\n    沿线位移 m    主峰谷 {main}    峰 {Shift("Peak")}    谷 {Shift("Trough")}";
    }
}
