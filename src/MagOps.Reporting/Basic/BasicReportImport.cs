using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MagOps.Reporting;

public sealed partial class BasicReportStore
{
    public BasicReportData ReadSnapshot(string source)
    {
        CheckContext();
        string path = Path.GetFullPath(source);
        string folder = Path.GetDirectoryName(path)!;
        var bytes = File.ReadAllBytes(path);
        using var parsed = JsonDocument.Parse(bytes);
        var json = parsed.RootElement;
        BasicReportData data;
        if (json.TryGetProperty("Report", out var envelope))
        {
            CheckIds(json);
            data = BasicReportData.Parse(envelope.GetRawText());
            if (json.TryGetProperty("ProjectRelativePaths", out var relative) && relative.GetBoolean())
                TransformPaths(data, ExpandProjectPath);
        }
        else if (json.TryGetProperty("工作区", out _) && json.TryGetProperty("统计", out _))
        {
            data = BasicReportAdoption.FromReview(json, folder);
            data.Evidence.Add(new() { Role = "前期审阅字典", Path = path, Sha256 = Digest(bytes) });
        }
        else
        {
            string manifest = Path.Combine(folder, "manifest.json");
            string recordedRoot = "";
            if (File.Exists(manifest))
            {
                using var m = JsonDocument.Parse(File.ReadAllBytes(manifest));
                if (m.RootElement.TryGetProperty("Schema", out var type) && type.GetString() == BatchSchema)
                {
                    CheckIds(m.RootElement);
                    if (m.RootElement.TryGetProperty("ProjectRoot", out var parent)) recordedRoot = parent.GetString() ?? "";
                    if (!string.Equals(m.RootElement.GetProperty("DataSha256").GetString(), Digest(bytes), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("采用快照与本批装配清单指纹不符，请检查是否修改。");
                }
            }
            data = BasicReportData.Parse(json.GetRawText());
            RestoreBatchPaths(data, recordedRoot);
        }
        TransformPaths(data, value => SnapshotFilePath(value, folder));
        return data;

        void CheckIds(JsonElement owner)
        {
            if (owner.GetProperty("ProjectId").GetString() != projectId || owner.GetProperty("WorkareaId").GetString() != areaId)
                throw new InvalidDataException("所选采用快照属于其他项目或工区。请在原项目与工区下读取。");
        }

    }
}

public static partial class BasicReportAdoption
{
    // The earlier eight-chapter review has a different numbering scheme. Its calculated
    // coverage and boundary are informative only. Neither one is an accepted work amount.
    internal static BasicReportData FromReview(JsonElement root, string folder)
    {
        var d = new BasicReportData();
        string Get(string key) => root.GetProperty(key).GetString() ?? "";
        string day = Get("成图测日");
        d["Area"] = Get("工作区");
        d["Title"] = d["Area"];
        var stats = root.GetProperty("统计");
        string Metric(string key) => stats.GetProperty(key).GetDouble().ToString("0.##", CultureInfo.InvariantCulture);
        string share = stats.GetProperty("shotShare").GetDouble().ToString("0.#%", CultureInfo.InvariantCulture);
        d["Scope"] = $"本报告采用 {day} 成图批次。核对边界面积为 {Metric("boundaryArea")} km²，" +
            $"设计主测线共 {stats.GetProperty("mainCount").GetInt32()} 条，边界内设计线长 {Metric("plannedInsideKm")} km。";
        d["Coverage"] = $"{day} 测量批次在核对边界内覆盖 {Metric("shotAreaInside")} km²，" +
            $"占核对范围的 {share}。批次覆盖不计入全区完成率。";
        var points = root.GetProperty("边界经纬度").EnumerateArray().Select(p => (Lon: p[0].GetDouble(), Lat: p[1].GetDouble())).ToList();
        if (points.Count >= 4 && points.First() == points.Last()) points.RemoveAt(points.Count - 1);
        foreach (var point in points)
            d.Corners.Add(new()
            {
                Block = d["Area"],
                Name = (d.Corners.Count + 1).ToString(CultureInfo.InvariantCulture),
                Longitude = point.Lon,
                Latitude = point.Lat
            });
        foreach (var row in stats.GetProperty("lines").EnumerateArray())
        {
            d.Lines.Add(new()
            {
                Line = row.GetProperty("line").ToString(),
                Design = row.GetProperty("design").ToString(),
                Offset = row.GetProperty("average").GetDouble(),
                OffsetPoints = row.GetProperty("valid").GetInt32()
            });
        }
        d["Offset"] = $"偏航距采用 {day} 批次的 {d.Lines.Count} 条实测线与对应设计线的统计结果。";
        var binding = new Dictionary<string, (string Role, string Batch)>
        {
            ["图4-1"] = (ReportPlate.Material, day + "、" + Get("联络线测日")),
            ["图5-1"] = (ReportPlate.Offset, day),
            ["图5-4"] = (ReportPlate.Air, Get("静态试验测日")),
            ["图5-5"] = (ReportPlate.Ground, Get("静态试验测日")),
            ["图7-1"] = (ReportPlate.Field, day),
            ["图7-2"] = (ReportPlate.Pole, day),
            ["图7-3"] = (ReportPlate.First, day),
            ["图7-4"] = (ReportPlate.Second, day)
        };
        foreach (var item in root.GetProperty("图件").EnumerateObject())
        {
            if (!binding.TryGetValue(item.Name, out var spec))
                throw new InvalidDataException("无法确定原审阅字典的图件用途：" + item.Name);
            string path = Path.GetFullPath(item.Value.GetString() ?? "", folder);
            if (!path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("前期审阅字典的图件应位于同一资料目录内。");
            d.Plates.Add(new() { Role = spec.Role, Batch = spec.Batch, Path = path, ReferenceOnly = true });
        }
        return d;
    }
}
