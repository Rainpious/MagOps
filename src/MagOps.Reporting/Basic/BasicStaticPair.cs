using System.Text.Json;
using System.Xml.Linq;
using static MagOps.Reporting.BasicWordFormat;

namespace MagOps.Reporting;

public sealed partial class BasicReportStore
{
    internal const string PairTableRole = "静态一致性统计表 · ";

    public void AdoptStaticPair(BasicReportData data, string path, bool includeTable, string expectedHash)
    {
        CheckContext();
        path = Path.GetFullPath(path);
        var batch = ReadPair(path, expectedHash, includeTable);
        var label = "静态一致性 " + batch.Name;
        var entries = new List<BasicEvidence>
        {
            new() { Role = includeTable ? PairTableRole + batch.Name : label, Path = path, Sha256 = expectedHash }
        };
        foreach (var (file,hash) in batch.Files)
            entries.Add(new() { Role = label + " " + file, Path = Path.Combine(Path.GetDirectoryName(path)!,file), Sha256 = hash });
        data.Evidence.RemoveAll(e => entries.Any(x => x.Path.Equals(e.Path,StringComparison.OrdinalIgnoreCase) &&
            (x.Role == e.Role || x.Path == path && (e.Role == label || e.Role == PairTableRole + batch.Name))));
        data.Evidence.AddRange(entries);
    }

    internal StaticBatch ReadPair(string path, string expectedHash, bool includeTable)
    {
        string folder = Path.GetFullPath(StaticBatch.Folder(root,area)) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(path).StartsWith(folder,StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path) != "静态试验.json" || ReportSnapshotBuilder.Hash(path) != expectedHash)
            throw new InvalidDataException("请选择当前工区内未变更的静态试验。");
        var b = StaticBatch.Open(path);
        if (b.Kind != "PAIR" || ReportSnapshotBuilder.Hash(path) != expectedHash)
            throw new InvalidDataException("一致性试验类型或来源已变更。");
        if (includeTable && (b.Comparison is not { } c || c.Nearest.Count != b.Matches ||
            c.Nearest.Range != b.Range || b.End <= b.Start || !b.Files.ContainsKey("地面序列.csv") ||
            !Valid(c.Nearest) || !Valid(c.Centered)))
            throw new InvalidDataException("双方法统计与试验清单不符，请重新验算。");
        return b;

        static bool Valid(PairStats s) => s.Count >= 0 &&
            (s.Count == 0 ? s.Mean == null : s.Mean is double m && double.IsFinite(m)) &&
            (s.Count < 2 ? s.Range == null && s.Sd == null :
                s.Range is double r && double.IsFinite(r) && r >= 0 && s.Sd is double sd && double.IsFinite(sd) && sd >= 0);
    }
}

internal sealed partial class BasicLayout
{
    private void PairTables(BasicReportStore store)
    {
        var selected = d.Evidence.Where(e => e.Role.StartsWith(BasicReportStore.PairTableRole,StringComparison.Ordinal)).ToList();
        if (selected.Count == 0) return;
        var nodes = new List<XElement>();
        foreach (var item in selected.DistinctBy(e => e.Path,StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var b = store.ReadPair(item.Path,item.Sha256,true);
                if (item.Role != BasicReportStore.PairTableRole + b.Name || b.Files.Any(f =>
                    !d.Evidence.Any(e => e.Path.Equals(Path.Combine(Path.GetDirectoryName(item.Path)!,f.Key),StringComparison.OrdinalIgnoreCase)
                        && e.Sha256 == f.Value && e.Role == "静态一致性 " + b.Name + " " + f.Key)))
                    throw new InvalidDataException("配套证据不完整，请重新引用试验。");
                var c = b.Comparison!;
                if (nodes.Count == 0) nodes.Add(P("3. 静态一致性对比", "Item", keep: true));
                nodes.Add(P($"{b.Name}　{b.Start.UtcDateTime:yyyy-MM-dd HH:mm:ss} 至 {b.End.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC", "Normal", keep: true));
                nodes.Add(P("以地面站时刻配对，差值为机载磁场减地面磁场。统计结果供复核。", "Normal", keep: true));
                if(b.Review!=null)nodes.Add(P(b.Review.Description+"。","Normal",keep:true));
                static string[] Row(string name, PairStats s) =>
                    [name,Count(s.Count),Num(s.Mean,"0.000000"),Num(s.Sd,"0.000000"),Num(s.Range,"0.000000")];
                nodes.Add(Table([24,12,22,21,21], [
                    ["配对方法","对数","均值 (nT)","标准差 (nT)","极差 (nT)"],
                    Row("最近点",c.Nearest), Row("居中 1 s 均值",c.Centered)]));
                string note = $"地面日期调整 {c.Days:+0;-0;0} 天，时刻补偿 {c.Seconds:+0;-0;0} 秒，仅用于本次配对。";
                if (c.Fitted) note += "机载时标经拟合。";
                if (c.Centered.Count < 2 || c.Nearest.Count < 2) note += "有效配对不足时，未计算的统计量以横线表示。";
                nodes.Add(P(note, "Note"));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ArgumentException or UnauthorizedAccessException)
            {
                Issue("静态一致性", item.Role + " 未写入统计表。" + ex.Message);
            }
        }
        Add("pairStatistics","静态一致性对比",nodes.Count > 0 ? nodes : [Spacer()]);
    }
}
