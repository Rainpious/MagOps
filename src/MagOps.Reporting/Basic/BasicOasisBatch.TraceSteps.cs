using System.Globalization;
using System.Text.Json;

namespace MagOps.Reporting;

public sealed partial class BasicOasisBatch
{
    private sealed record TraceSteps(JsonElement Product = default, JsonElement Grid = default,
        JsonElement Points = default, JsonElement Import = default, JsonElement Igrf = default, bool? HasMicrolevel = null);

    private TraceSteps SelectTraceSteps(JsonElement flow, JsonElement payload, ReportMapRecord record)
    {
        var left = Part(flow, "ProductSteps");
        var right = Part(payload, "productSteps");
        string? gridId = Same(Value(flow, "GridStep"), Value(payload, "grid"), Value(left, "dt"), Value(right, "dt"));
        var steps = Part(payload, "steps");
        if (steps.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return new();
        if (steps.ValueKind != JsonValueKind.Array) throw new InvalidDataException("处理步骤列表格式不正确。");
        var index = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var step in steps.EnumerateArray())
            if (Value(step, "Id") is not { } id || !index.TryAdd(id, step))
                throw new InvalidDataException("处理步骤编号缺失或重复。");
        if (left.ValueKind != JsonValueKind.Object && right.ValueKind != JsonValueKind.Object) return new();

        JsonElement Find(string? id) => id != null && index.TryGetValue(id, out var s) ? s :
            throw new InvalidDataException("清单中找不到选定成图分支的处理步骤。");
        static void CheckParent(JsonElement step, JsonElement parent)
        {
            if (Value(step, "SourceId") != Value(parent, "Id"))
                throw new InvalidDataException("产品母场与处理分支的上游步骤不一致。");
            Same(Value(step, "ParentKey"), Value(parent, "Key"));
        }
        JsonElement Mapped(Product product)
        {
            string? id = Same(Value(left, product.Name), Value(right, product.Name));
            var step = Find(product.Name == "dt" ? Same(gridId, id) : id);
            Same(product.Name, Value(step, "grid"));
            Same(product.Unit, Value(step, "Unit"));
            string? tool = Value(step, "Tool");
            if (product.Name == "dt" && tool != "grid" || product.Name == "hn" && tool != "hanning" ||
                product.Name == record.Product && tool != "dz1" || product.Unit == "nT/m²" && tool != "dz2")
                throw new InvalidDataException("产品与处理工具或单位不对应。");
            if (product.Name is "rtp" or "rte")
            {
                if (tool != "reduce" && tool != product.Name) throw new InvalidDataException("实际的化极或化赤步骤与产品不符。");
                Same(product.Name == "rtp" ? "RtpGrid" : "RteGrid", Value(step, "Channel"));
            }
            return step;
        }

        // Trace only the selected parents. In older layouts another product (up_0) can alias hn.
        var chain = ProductChain(record.Product).Select(Mapped).ToArray();
        for (int i = 1; i < chain.Length; i++) CheckParent(chain[i], chain[i - 1]);
        if (record.IncludeSecond) CheckParent(Mapped(products[record.Product[..^1] + "2"]), chain[^2]);
        var grid = chain[0];
        var current = grid;
        JsonElement points = default, igrf = default;
        bool micro = false;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (Value(current, "SourceId") is { } parentId)
        {
            if (!visited.Add(parentId)) throw new InvalidDataException("成网输入步骤存在循环。");
            var parent = Find(parentId);
            CheckParent(current, parent);
            Same("nT", Value(parent, "Unit"));
            if (Value(parent, "grid") != null)
                throw new InvalidDataException("成网步骤不应引用其他网格作为测点通道。");
            if (visited.Count == 1) points = parent;
            switch (Value(parent, "Tool"))
            {
                case "igrf": igrf = parent; break;
                case "microlevel": micro = true; break;
            }
            current = parent;
        }
        if (Value(current, "Tool") != "import")
            throw new InvalidDataException("所选网格未追溯到测点导入步骤。");
        return new(chain[^1], grid, points, current, igrf, micro);
    }

    private static BasicOasisGridTrace? GridEvidence(JsonElement grid)
    {
        var stats = Part(grid, "Statistics");
        if (stats.ValueKind != JsonValueKind.Object || Value(grid, "Unit") != "nT") return null;
        const string ratio = "高频能量比（跨线/沿线）";
        var evidence = new BasicOasisGridTrace
        {
            CellM = Number(stats, "格距 m"),
            ValidNodes = Count(stats, "有效格点"),
            SampledPoints = Count(stats, "有效回采点"),
            ResidualMeanNt = Number(stats, "回采减输入均值 nT"),
            ResidualRmsNt = Number(stats, "回采残差 RMS nT"),
            MaximumAbsoluteResidualNt = Number(stats, "回采最大绝对残差 nT"),
            HighFrequencyRmsNt = Number(stats, "四邻域高频 RMS nT"),
            CrossToAlongEnergyRatio = Value(stats, ratio) is "未定义（双向能量均为零）" or "未定义（沿线能量为零）"
                ? null : Number(stats, ratio),
            DirectionCommonNodes = Count(stats, "方向高频共同格点"),
            LongestCrossLineGapM = Number(stats, "最长跨线空隙 m"),
            ProtectedBlankSamples = Count(stats, "保护空白样点")
        };
        if (evidence.DirectionCommonNodes > evidence.ValidNodes || evidence.CellM <= 0 || evidence.ResidualRmsNt < 0 || evidence.MaximumAbsoluteResidualNt < 0 ||
            evidence.CrossToAlongEnergyRatio < 0 || evidence.HighFrequencyRmsNt < 0 || evidence.LongestCrossLineGapM < 0 ||
            evidence.SampledPoints == 0 && (evidence.ResidualRmsNt != null || evidence.ResidualMeanNt != null || evidence.MaximumAbsoluteResidualNt != null))
            throw new InvalidDataException("网格统计超出有效范围，请核实成网步骤。");
        return evidence;
    }

    private static JsonElement Part(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var part) ? part : default;
    private static string? Value(JsonElement obj, string key)
    {
        var property = Part(obj, key);
        if (property.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (property.ValueKind != JsonValueKind.String) throw new InvalidDataException("成图记录的文本字段格式无效。");
        return property.GetString()?.Trim() is { Length: > 0 } value ? value : null;
    }

    private static string? Same(params string?[] values)
    {
        string? first = values.FirstOrDefault(v => v != null);
        if (values.Any(v => v != null && v != first))
            throw new InvalidDataException("成图与处理清单中的通道、单位或步骤记录不一致。");
        return first;
    }

    private static string? SameHash(string? a, string? b)
    {
        if (a != null && !ValidHash(a) || b != null && !ValidHash(b) || a != null && b != null && !a.Equals(b, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("成图与处理清单中的资料指纹无效或不一致。");
        return a ?? b;
    }

    private static T? Agree<T>(T? a, T? b) where T : struct, IEquatable<T>
    {
        if (a.HasValue && b.HasValue && !a.Value.Equals(b.Value))
            throw new InvalidDataException("成图与处理清单中的计数或参数不一致。");
        return a ?? b;
    }
    private static bool? Boolean(JsonElement obj, string key) => Part(obj, key).ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => throw new InvalidDataException("成图记录中存在无效的处理状态。")
    };
    private static double? Number(JsonElement obj, string key)
    {
        var data = Part(obj, key);
        if (data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (double.TryParse(data.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)) return n;
        throw new InvalidDataException("成图记录中存在无效的数值参数。");
    }
    private static long? Count(JsonElement obj, string key)
    {
        var data = Part(obj, key);
        if (data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (long.TryParse(data.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return n;
        throw new InvalidDataException("成图记录中存在无效的数量。");
    }
}
