using System.Text.Json;

namespace MagOps.Reporting;

public static partial class BasicReportAdoption
{
    private static void FillShared(BasicReportData d, IReadOnlyList<ReportSharedItem> selected)
    {
        void Use(string field, string value) { if (d[field].Length == 0) d[field] = value; }
        var signatures = new Dictionary<string, List<string>>();
        foreach (var group in selected.Where(i => i.Key.StartsWith("profile/", StringComparison.Ordinal)
            && i.Key.Split('/').Length == 4).GroupBy(i => i.Key[..i.Key.LastIndexOf('/')]))
        {
            string section = group.Key.Split('/')[1];
            string Get(string key) => group.FirstOrDefault(i => i.Key.EndsWith("/" + key, StringComparison.Ordinal))?.Value.Trim() ?? "";
            if (section == "project")
            {
                Use("Client", Get("client"));
                Use("Organization", Get("organization"));
            }
            if (section == "person" && Get("name").Length > 0)
            {
                // Two people with the same name may have different source records.
                if (!d.People.Any(p => p.SourceId == group.Key))
                    d.People.Add(new()
                    {
                        SourceId = group.Key,
                        Name = Get("name"),
                        Sex = Get("sex"),
                        Age = Get("age").Replace("岁", "").Trim(),
                        Specialty = Get("specialty"),
                        Title = Get("title"),
                        Job = Get("duty")
                    });
                string field = Get("signature") switch
                {
                    "项目负责" or "项目负责人" => "Leader",
                    "编写" or "编写人" => "Author",
                    "单位负责" or "单位负责人" => "Director",
                    _ => ""
                };
                if (field.Length > 0)
                {
                    if (!signatures.TryGetValue(field, out var names)) signatures[field] = names = [];
                    names.Add(Get("name"));
                }
            }
            if (section is "platform" or "probe" or "baseStation" && Get("model").Length > 0 &&
                !d.Instruments.Any(e => e.SourceId == group.Key))
            {
                var spec = ProjectReportProfile.Sections.Single(s => s.Key == section);
                string description = string.Join("。", spec.Columns.Where(c => c.Key != "model" && Get(c.Key).Length > 0)
                    .Select(c => c.Name + " " + Get(c.Key)));
                d.Instruments.Add(new() { SourceId = group.Key, Kind = spec.Name, Model = Get("model"), Description = description });
            }
        }
        foreach (var (key, names) in signatures) Use(key, string.Join("、", names));

        foreach (var group in selected.Where(i => i.Category == "设备" && i.Key.StartsWith("flight/", StringComparison.Ordinal)
            && i.Source.StartsWith("equipment.json#", StringComparison.Ordinal)).GroupBy(i => i.Source))
        {
            if (d.Instruments.Any(i => i.SourceId == group.Key)) continue;
            var item = group.First();
            string[] parts = item.Value.Split('，', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var ids = group.Select(i => i.Key).ToHashSet();
            string tests = string.Join("\n", selected.Where(i => i.Category == "试验条件" && ids.Contains(i.Parent))
                .Select(i => i.Value).Distinct());
            d.Instruments.Add(new()
            {
                SourceId = group.Key,
                Kind = item.Label.Split(' ').LastOrDefault() ?? "",
                Model = parts.FirstOrDefault() ?? "",
                Description = string.Join("\n", new[] { string.Join("，", parts.Skip(1)), tests }
                    .Where(v => !string.IsNullOrWhiteSpace(v)))
            });
        }
        Use("Base", string.Join("\n", selected.Where(i => i.Category == "基站").Select(i => i.Value).Distinct()));
        Use("Deployment", string.Join("\n", selected.Where(i => i.Category == "设计参数").Select(i => i.Value).Distinct()));
        foreach (var item in selected.Where(i => i.Category == "成果图" && !string.IsNullOrWhiteSpace(i.Value)))
            if (!d.Plates.Any(p => p.Path.Equals(item.Value, StringComparison.OrdinalIgnoreCase)))
                d.Plates.Add(new() { Role = ReportPlate.Other, Path = item.Value, Batch = item.Label, ReferenceOnly = true, SourceId = item.Key });
    }

    // The caller operates on an editor copy and displays the changes before accepting them.
    // Values that differ from the last adopted source are author edits and survive reselection.
    public static IReadOnlyList<string> SelectShared(BasicReportData data, IReadOnlyList<ReportSharedItem> items)
    {
        BasicReportData before = new(), after = new();
        FillShared(before, data.Shared);
        FillShared(after, items);
        var notes = new List<string>();
        foreach (var key in before.Values.Keys.Union(after.Values.Keys))
        {
            if (data[key] == after[key]) continue;
            string label = BasicFields.Get(key).Label;
            if (data[key] == before[key] || data[key].Length == 0)
            {
                data[key] = after[key];
                notes.Add(label + (after[key].Length == 0 ? "　撤下未修改的引用值" : "　更新为 " + after[key]));
            }
            else if (before[key] != after[key]) notes.Add(label + "　保留字典中的人工值");
        }

        void Merge<T>(List<T> live, List<T> old, List<T> next, Func<T, string> id, Func<T, string> label) where T : class
        {
            var fields = typeof(T).GetProperties().Where(f => f.CanWrite && f.PropertyType == typeof(string)
                && f.Name != "SourceId").ToArray();
            foreach (var row in live.ToArray())
            {
                string key = id(row);
                if (key.Length == 0) continue;
                var original = old.FirstOrDefault(p => id(p) == key);
                if (original == null) continue;
                var updated = next.FirstOrDefault(p => id(p) == key);
                if (updated == null)
                {
                    if (fields.All(f => Equals(f.GetValue(original), f.GetValue(row))))
                    {
                        live.Remove(row);
                        notes.Add(label(row) + "　撤下未改动的引用行");
                    }
                    else
                    {
                        typeof(T).GetProperty("SourceId")!.SetValue(row, "");
                        notes.Add(label(row) + "　解除引用，保留人工编辑行");
                    }
                    continue;
                }
                bool changed = false, preserved = false;
                foreach (var f in fields)
                {
                    var previous = f.GetValue(original);
                    var current = f.GetValue(row);
                    var proposed = f.GetValue(updated);
                    if (Equals(previous, proposed) || Equals(current, proposed)) continue;
                    if (!Equals(previous, current)) { preserved = true; continue; }
                    f.SetValue(row, proposed);
                    changed = true;
                }
                if (changed || preserved) notes.Add(label(row) + (changed ? "　更新共用资料" : "") + (preserved ? "　保留人工改动" : ""));
            }
            foreach (var row in next.Where(n => !live.Any(r => id(r) == id(n))))
            {
                live.Add(row);
                notes.Add(label(row) + "　新增引用");
            }
        }
        Merge(data.People, before.People, after.People, p => p.SourceId, p => p.Name);
        Merge(data.Instruments, before.Instruments, after.Instruments, p => p.SourceId, p => p.Model);
        foreach (var prior in before.Plates)
        {
            var adopted = data.Plates.FirstOrDefault(p => p.SourceId == prior.SourceId);
            if (adopted == null) continue;
            var next = after.Plates.FirstOrDefault(p => p.SourceId == prior.SourceId);
            if (next == null)
            {
                adopted.SourceId = "";
                adopted.ReferenceOnly = true;
                notes.Add(prior.Batch + "　图件解除引用，保留原图待核");
            }
            else if (adopted.Path != next.Path || adopted.Batch != next.Batch)
            {
                adopted.Path = next.Path;
                adopted.Batch = next.Batch;
                adopted.Sha256 = "";
                adopted.ReferenceOnly = true;
                notes.Add(next.Batch + "　图件已变更，需复核");
            }
        }
        data.Shared = [.. items];
        data.SharedReviewed = true;
        FillShared(data, items);
        return notes;
    }
}

public sealed partial class BasicReportStore
{
    private string[] SharedChanges(BasicReportData data)
    {
        if (data.Shared.Count == 0) return [];
        try
        {
            return ReportSharedSources.Changes(root, area, areaId, [.. data.Shared], data["Date"])
                .Select(s => "来源值有变化或无法唯一定位，请重新选择资料并核对　" + s).Distinct().ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            return ["暂时无法核对项目共用资料。" + ex.Message];
        }
    }
}
