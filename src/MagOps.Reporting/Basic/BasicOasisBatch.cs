using MagOps.Infrastructure.Services;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MagOps.Reporting;

public sealed class ReportMapRecord
{
    [DisplayName("区块")] public string Block { get; set; } = "";
    [DisplayName("批次")] public string Batch { get; set; } = "";
    [DisplayName("处理过程及参数")] public string Description { get; set; } = "";
    [DisplayName("制图记录")] public string Mapping { get; set; } = "";
    [DisplayName("一阶导数产品")] public string Product { get; set; } = "";
    [DisplayName("含二阶导数")] public bool IncludeSecond { get; set; }
    [DisplayName("输入 SHA256")] public string InputHash { get; set; } = "";
    [DisplayName("结果清单")] public string Path { get; set; } = "";
    [DisplayName("清单 SHA256")] public string Sha256 { get; set; } = "";
}

public sealed record BasicOasisOption(string Key, string Title);
public sealed partial class BasicOasisBatch
{
    private sealed record Product(string Name, string Title, string Parent, string Unit);
    private readonly string file, hash;
    private readonly JsonElement json;
    private readonly Dictionary<string, Product> products;
    private readonly Dictionary<string, string> artifacts = new(StringComparer.OrdinalIgnoreCase);
    public string Area { get; }
    public string Status { get; }
    public string Batch { get; }
    public IReadOnlyList<BasicOasisOption> Options { get; }
    public bool HasFingerprints => artifacts.Count > 0;

    // Follow the actual parentGrid chain. Earlier exports applied the reduction after
    // continuation, whereas later ones reduce the field first. Never infer this from today's settings.
    public BasicOasisBatch(string path) : this(path, null) { }

    internal BasicOasisBatch(string path, Action<string, string?, bool>? observeProcessing)
    {
        file = Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(file);
        hash = Convert.ToHexString(SHA256.HashData(bytes));
        using var source = JsonDocument.Parse(bytes);
        json = source.RootElement.Clone();
        var settings = json.GetProperty("options");
        Area = Text(settings, "AreaTitle");
        Status = Text(json, "status");
        Batch = Path.GetFileName(Path.GetDirectoryName(file)) + " · " + hash[..10];
        products = json.GetProperty("products").EnumerateArray().Select(p => new Product(Text(p, "name"),
            Text(p, "title"), Text(p, "parentGrid"), Text(p, "unit"))).ToDictionary(p => p.Name, StringComparer.Ordinal);
        if (!products.ContainsKey("dt") || !products.ContainsKey("hn") || !ValidHash(Text(json, "sha256")) ||
            products.Values.Any(p => !Regex.IsMatch(p.Name, @"^[0-9a-zA-Z_]+$") || p.Title.Length == 0 || p.Unit.Length == 0))
            throw new InvalidDataException("请选择完整的 Oasis 航磁成图 result.json。");
        if (json.TryGetProperty("artifactSha256", out var entries))
            foreach (var v in entries.EnumerateObject())
            {
                string key = v.Name.Replace('\\', '/');
                if (!key.StartsWith("maps/", StringComparison.OrdinalIgnoreCase)) continue;
                string value = v.Value.GetString() ?? "";
                if (!ValidHash(value) || !artifacts.TryAdd(key, value))
                    throw new InvalidDataException("图件清单指纹格式错误或有重复记录。");
            }
        HashSet<string>? eligible = null;
        if (json.TryGetProperty("processing", out var workflow))
        {
            if (workflow.TryGetProperty("BasicReportCompatible",out var compatible) && compatible.ValueKind == JsonValueKind.False)
                throw new InvalidDataException("当前处理分支缺少完整的汉宁、化极或化赤及一阶垂导母场关系，请选择单一成图分支。");
            if (workflow.TryGetProperty("ReportProducts",out var options))
                eligible = options.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet(StringComparer.Ordinal);
            VerifyProcessingRecord(workflow, observeProcessing);
        }
        Options = products.Values.Where(p => p.Name.EndsWith("_dz1", StringComparison.Ordinal) &&
                (eligible == null || eligible.Contains(p.Name)))
            .Select(p => new BasicOasisOption(p.Name, p.Title)).ToList();
        if (Options.Count == 0) throw new InvalidDataException("成图清单没有可识别的一阶垂导产品。");
    }

    private void VerifyProcessingRecord(JsonElement workflow, Action<string, string?, bool>? observe = null)
    {
        string manifest = Text(workflow,"ProcessingManifest"), expected = Text(workflow,"ProcessingSha256");
        if (manifest != "processing.json" || !ValidHash(expected))
            throw new InvalidDataException("处理方案记录或指纹缺失，请重新选择导出的完整批次。");
        string path = Path.Combine(Path.GetDirectoryName(file)!, manifest);
        if (new FileInfo(path).LinkTarget != null)
            throw new InvalidDataException("处理方案记录必须是本批次目录中的 processing.json 文件，不能使用链接。");
        string? actual = File.Exists(path) ? ReportSnapshotBuilder.Hash(path) : null;
        bool matches = string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        // An incomplete report can still be reviewed. Pin what the preview actually saw,
        // including a missing record, before raising the consistency issue.
        observe?.Invoke(path, actual, matches);
        if (!matches) throw new IOException("处理方案记录已变化或缺失，请核对批次中的 processing.json。");
    }

    private List<Product> ProductChain(string key)
    {
        List<Product> chain = [];
        var current = products[key];
        while (true)
        {
            if (chain.Contains(current)) throw new InvalidDataException("处理产品的上游格网关系存在循环。");
            chain.Add(current);
            if (current.Name == "dt") break;
            if (!products.TryGetValue(current.Parent, out current!))
                throw new InvalidDataException("未找到处理产品所用的上游格网。");
        }
        chain.Reverse();
        return chain;
    }

    public IReadOnlyList<ReportPlate> ReadPlates(string key, string block, bool includeSecond, out ReportMapRecord record)
    {
        if (!Options.Any(o => o.Key == key)) throw new InvalidDataException("所选高度不属于本次成图批次。");
        if (ReportSnapshotBuilder.Hash(file) != hash) throw new IOException("成图清单已变化，请重新选择。");
        var result = new List<ReportPlate>();
        var chain = ProductChain(key);
        var reductions = chain.Where(p => p.Name is "rtp" or "rte" || p.Name.EndsWith("_rtp", StringComparison.Ordinal)
            || p.Name.EndsWith("_rte", StringComparison.Ordinal)).ToList();
        if (reductions.Count != 1 || !chain.Any(p => p.Name == "hn")) throw new InvalidDataException("化极或化赤母场关系不明确。");
        var reduction = reductions[0];
        string method = reduction.Name.EndsWith("rte", StringComparison.Ordinal) ? "rte" : "rtp";
        if (json.TryGetProperty("reduction", out var reductionInfo) && Text(reductionInfo, "method") != method)
            throw new InvalidDataException("成图清单的磁场处理方式与产品母场不一致。");
        if (key == "up_0_dz1" && json.TryGetProperty("originalSurface", out var surface) &&
            surface.ValueKind != JsonValueKind.Null)
        {
            if (surface.ValueKind != JsonValueKind.Object || Text(surface,"product") != method ||
                Text(surface,"hanning") != "hn" || chain[^2].Name != method ||
                !surface.TryGetProperty("heightM",out var height) || height.ValueKind != JsonValueKind.Number ||
                height.GetDouble()!=0 || !surface.TryGetProperty("derivatives",out var orders) ||
                orders.ValueKind != JsonValueKind.Array || !orders.EnumerateArray().Any(x=>x.ValueEquals(key)) ||
                includeSecond && !orders.EnumerateArray().Any(x=>x.ValueEquals("up_0_dz2")))
                throw new InvalidDataException("0 m 导数与原观测面不一致，请检查化极或化赤母场。");
        }
        string ext = Text(json.GetProperty("options"), "Format").ToLowerInvariant();
        if (ext is not ("png" or "jpg" or "jpeg")) throw new InvalidDataException("成图清单没有可用的印刷图片格式。");
        void Add(Product p, string role, string unit)
        {
            if (p.Unit != unit) throw new InvalidDataException(p.Title + " 的图件单位与图位不一致。");
            string name = p.Name + "." + ext;
            string path = Path.Combine(Path.GetDirectoryName(file)!, "maps", name);
            if (!File.Exists(path)) throw new FileNotFoundException("清单所列印刷图件缺失：" + name, path);
            string actual = ReportSnapshotBuilder.Hash(path);
            if (HasFingerprints && (!artifacts.TryGetValue("maps/" + name, out string? expected) ||
                    !actual.Equals(expected, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(name + " 与成图清单不符，请核对图件和版本。");
            result.Add(new()
            {
                Block = block,
                Role = role,
                Path = path,
                Batch = Batch,
                Caption = p.Title + "图（" + unit + "）",
                Sha256 = actual,
                ReferenceOnly = true
            });
        }
        Add(products["dt"], ReportPlate.Field, "nT");
        Add(reduction, method == "rte" ? ReportPlate.Equator : ReportPlate.Pole, "nT");
        Add(products[key], ReportPlate.First, "nT/m");
        string second = key[..^1] + "2";
        if (includeSecond)
        {
            if (!products.TryGetValue(second, out var dz2) || dz2.Parent != products[key].Parent)
                throw new InvalidDataException("未找到同一母场和高度的二阶垂导产品。");
            Add(dz2, ReportPlate.Second, "nT/m²");
        }
        string source = Text(json, "inputStage");
        string input = source.Length > 0 ? $"输入阶段为 {source}。" : "";
        bool workspace = json.TryGetProperty("processing",out var workflow);
        bool referenceGrid = workspace && workflow.TryGetProperty("UsesReferenceGrid",out var reference) &&
            reference.ValueKind == JsonValueKind.True;
        if (workspace)
        {
            VerifyProcessingRecord(workflow);
            if (referenceGrid)
                input += "回采测点仅用于逐点核验，本批直接引用配套母网格，未重新插值。";
            else if (Text(workflow,"InputQuantity") == "网格回采异常")
                input += "输入为网格回采值，再成网结果仅供对照。";
            if (workflow.TryGetProperty("PointSteps",out var actions) && actions.GetArrayLength() > 0)
                input += "测点处理记录包括" + string.Join("、",actions.EnumerateArray().Select(x => x.GetString())) + "。";
        }
        if (Text(json, "gridInput") == "miclev")
            input += "采用 Oasis 微调平输出 miclev 作为网格化输入 dT。";
        else if (workspace && workflow.TryGetProperty("HasMicrolevel",out var micro) && micro.ValueKind == JsonValueKind.True)
            input += "微调平后继续处理测点，以本批次最终选择的工作通道网格化。";
        else if (workspace && !referenceGrid && source is "rigai" or "dTgz")
            input += "本方案直接网格化选定磁异常，未执行微调平。";
        else if (!workspace && source is "rigai" or "dTgz")
            input += "旧批次未标明微调平输出通道，需核对原始处理脚本。";
        string reductionTitle = method == "rte" ? "化赤" : "化极";
        var parameters = new List<string>();
        void Number(string field, string label, string unit)
        {
            if (json.TryGetProperty(field, out var n) && n.ValueKind == JsonValueKind.Number)
                parameters.Add(label + " " + n.GetDouble().ToString("0.######", CultureInfo.InvariantCulture) + unit);
        }
        Number("cell", "计算格距", " m");
        Number("blankingRadiusM", "空白半径", " m");
        if (json.TryGetProperty("projection", out var projection) && projection.ValueKind == JsonValueKind.Object
            && Text(projection, "Label") is { Length: > 0 } label)
            parameters.Add("成图投影 " + label);
        else Number("Meridian", "中央经线", "°");
        Number("Inclination", "磁倾角", "°");
        Number("GridDeclination", "格网磁偏角", "°");
        if (reductionInfo.ValueKind == JsonValueKind.Object && reductionInfo.TryGetProperty("thresholdDegrees", out var angle)
            && angle.ValueKind == JsonValueKind.Number)
            parameters.Add("本批化极与化赤切换阈值 " + angle.GetDouble().ToString("0.##", CultureInfo.InvariantCulture) + "°");
        if (reductionInfo.ValueKind == JsonValueKind.Object)
        {
            var pole = json.TryGetProperty("Inclination", out var inc) && inc.ValueKind == JsonValueKind.Number
                ? OasisPoleAmplitude.From(method, Text(reductionInfo,"command"), inc.GetDouble()) : null;
            if (reductionInfo.TryGetProperty("poleAmplitude", out var saved) && saved.ValueKind != JsonValueKind.Null)
            {
                if (pole == null || saved.ValueKind != JsonValueKind.Object ||
                    !saved.TryGetProperty("RequestedDegrees", out var req) || req.ValueKind != JsonValueKind.Number ||
                    !saved.TryGetProperty("EquivalentDegrees", out var eq) || eq.ValueKind != JsonValueKind.Number ||
                    req.GetDouble() != pole.RequestedDegrees || eq.GetDouble() != pole.EquivalentDegrees)
                    throw new InvalidDataException("振幅倾角与实际指令或磁倾角不符，请核对成图清单。");
            }
            if (pole != null) parameters.Add(pole.Description);
        }
        string context = string.IsNullOrWhiteSpace(block) ? "" : block + "　";
        string Step(Product item)
        {
            if (item == reduction) return reductionTitle;
            // Older titles include previous operations. The parent chain already describes them.
            if (!Regex.IsMatch(item.Name, @"^(v[0-9]+_)?up_")) return item.Title;
            int total = item.Title.LastIndexOf("（累计上延", StringComparison.Ordinal);
            string title = total < 0 ? item.Title : item.Title[..total];
            int index = title.LastIndexOf("上延", StringComparison.Ordinal);
            return index >= 0 ? item.Title[index..] : item.Title;
        }
        string steps = string.Join("、", chain.Skip(1).SkipLast(1).Select(Step));
        string deriv = includeSecond ? "一阶和二阶垂向导数" : "一阶垂向导数";
        string opts = parameters.Count == 0 ? "" : string.Join("，", parameters) + "。";
        string palette = json.TryGetProperty("palette", out var paletteInfo) ? Text(paletteInfo, "name") : "";
        string map = palette.Length == 0 ? "" : "采用 " + palette + " 色标。";
        record = new()
        {
            Block = block,
            Batch = Batch,
            Path = file,
            Sha256 = hash,
            InputHash = Text(json, "sha256"),
            Product = key,
            IncludeSecond = includeSecond,
            Description = $"{context}{input}{opts}依次进行{steps}，再计算{deriv}。",
            Mapping = $"{context}按本批次的{reductionTitle}处理成果编图。{map}磁异常用 nT 表示，垂向一阶导数用 nT/m 表示" +
                (includeSecond ? "，二阶导数用 nT/m² 表示。" : "。")
        };
        return result;
    }

    public static void Remove(BasicReportData data, string block)
    {
        foreach (var record in data.MapRecords.Where(r => r.Block == block).ToArray())
        {
            data.Evidence.RemoveAll(e => e.Path == record.Path && e.Role == "Oasis 成图记录 · " + block);
            data.Plates.RemoveAll(p => p.Block == block && p.Batch == record.Batch);
            data.MapRecords.Remove(record);
        }
    }

    public void ApplyTo(BasicReportData d, string key, string block, bool includeSecond)
    {
        var plates = ReadPlates(key, block, includeSecond, out var record);
        Remove(d, block);
        d.Plates.RemoveAll(p => p.Block == block && p.Role is ReportPlate.Field or ReportPlate.Pole or ReportPlate.Equator
            or ReportPlate.First or ReportPlate.Second);
        d.Plates.AddRange(plates);
        d.MapRecords.Add(record);
        d.Evidence.Add(new() { Role = "Oasis 成图记录 · " + block, Path = record.Path, Sha256 = record.Sha256 });
    }

    private static bool ValidHash(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
    private static string Text(JsonElement obj, string field) => obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? "" : "";
}
