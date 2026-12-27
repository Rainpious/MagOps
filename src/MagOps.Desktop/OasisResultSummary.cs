using System.Globalization;
using System.Text.Json;

namespace MagOps.Desktop;

internal static class OasisResultSummary
{
    internal static string Read(string directory)
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(directory, "result.json"));
            using var document = JsonDocument.Parse(stream);
            return Format(document.RootElement);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return "无法读取 result.json，仍可查看已保存图件。";
        }
    }

    internal static string Format(JsonElement root)
    {
        static JsonElement Field(JsonElement obj, string key) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;
        var parts = new List<string>();
        void Metres(string key, string title)
        {
            var value = Field(root, key);
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double m) && double.IsFinite(m))
                parts.Add(title + " " + m.ToString("G10", CultureInfo.InvariantCulture) + " m");
        }
        var projection = Field(root, "projection");
        if (Field(projection, "Label") is { ValueKind: JsonValueKind.String } label) parts.Add(label.GetString()!);
        Metres("cell", "计算格距");
        Metres("blankingRadiusM", "空白半径");
        var palette = Field(root, "palette");
        var name = palette.ValueKind == JsonValueKind.String ? palette : Field(palette, "name");
        if (name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString()))
            parts.Add("色卡 " + name.GetString());
        var display = Field(root, "display");
        if (display.ValueKind == JsonValueKind.Object)
        {
            foreach (var (key, title) in new[] { ("image", "图片"), ("kmz", "KMZ") })
            {
                var scales = new SortedSet<int>();
                foreach (var product in display.EnumerateObject())
                {
                    var factor = Field(Field(product.Value, key), "Multiplier");
                    if (factor.ValueKind == JsonValueKind.Number && factor.TryGetInt32(out int n) && n > 0)
                        scales.Add(n);
                }
                if (scales.Count > 0) parts.Add(title + " " + string.Join("、", scales.Select(n => $"{n}×")));
            }
        }
        if (Field(root, "gridInput").ToString() == "miclev") parts.Add("微调平输出 miclev → dT");
        else if (Field(root, "inputStage").ToString() is "rigai" or "dTgz")
            parts.Add("旧批次未标明微调平输出，请核对脚本或重新成图");
        return string.Join("  ·  ", parts);
    }
}
