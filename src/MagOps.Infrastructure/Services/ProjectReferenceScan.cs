using System.Text;
using System.Text.Json;
using MagOps.Infrastructure.Storage;

namespace MagOps.Infrastructure.Services;

// A textual occurrence is a review lead. It never authorises opening the referenced
// path or rewriting it. In particular the historical batch itself must keep its root.
public sealed record ProjectTextReference(string File, bool CurrentRoot, bool RegisteredRoot, bool PreviousRoot,
    bool ReportRoot, bool DirectoryMapping, bool HistoricalRecord);

public sealed record ProjectReferenceReview(string Root, int TotalFiles, int TextFiles,
    IReadOnlyList<ProjectTextReference> References, IReadOnlyList<string> Unverified);

internal sealed class ProjectReferenceScan
{
    internal const long MaxTextBytes = 16 * 1024 * 1024;
    private readonly string current;
    private readonly string registered;
    private readonly string[] mappings;
    private readonly string events;
    private readonly HashSet<string> previous = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> reports = new(StringComparer.OrdinalIgnoreCase);

    internal static ProjectReferenceReview Review(string root, string stored, string projectId,
        string[] mappings, IReadOnlyList<string> files, CancellationToken token)
    {
        List<string> warnings = [];
        var scan = new ProjectReferenceScan(root, stored, projectId, mappings, files, warnings, token);
        var projects = new WorkspaceService(new JsonStore());
        foreach (var area in projects.GetWorkareas(root))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string local = ProjectChangePreview.Within(root, area.Path);
                if (!Directory.Exists(local)) warnings.Add("工区目录缺失　" + area.Path);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException)
            {
                warnings.Add("工区路径需核实　" + area.DisplayName);
            }
        }

        int texts = 0;
        var details = new List<ProjectTextReference>();
        foreach (string path in files)
        {
            token.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".gdb" or ".om" or ".grd" or ".mxd" or ".qgz")
            {
                warnings.Add("内部引用未验证：" + relative);
                continue;
            }
            if (extension is not (".json" or ".jsonl" or ".kml" or ".xml" or ".txt" or ".csv" or ".md")) continue;
            try
            {
                if (new FileInfo(path).Length > MaxTextBytes)
                {
                    warnings.Add("文本引用扫描超出 16 MB：" + relative);
                    continue;
                }
                var match = scan.Match(path, relative, File.ReadAllText(path, new UTF8Encoding(false, true)));
                if (match != null) details.Add(match);
                texts++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                warnings.Add("文本无法完整读取，请检查编码或占用情况　" + relative);
            }
        }
        return new(root, files.Count, texts, details, warnings.Distinct().ToArray());
    }

    private ProjectReferenceScan(string root, string stored, string projectId, string[] proposed,
        IReadOnlyList<string> paths, List<string> blockers, CancellationToken token)
    {
        current = Root(root);
        registered = Root(stored);
        mappings = proposed;
        events = Path.Combine(ProjectPaths.DataDirectory(root), "events.jsonl");
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            bool log = path.Equals(events, StringComparison.OrdinalIgnoreCase);
            if (!log && !Path.GetFileName(path).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
            if (new FileInfo(path).Length > MaxTextBytes) continue;
            try
            {
                if (log)
                {
                    ReadEvents(path, token);
                    continue;
                }
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var m = doc.RootElement;
                if (Field(m, "Schema") != "magops-basic-report-batch-1" || Field(m, "ProjectId") != projectId) continue;
                string recorded = Root(Field(m, "ProjectRoot"));
                if (recorded.Length != 0) reports[Path.GetDirectoryName(path)!] = recorded;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                blockers.Add("无法读取路径记录　" + Path.GetRelativePath(root, path));
            }
            catch (JsonException)
            {
                // Other tools also write manifest.json. Only a damaged project event
                // stream here should raise a warning about incomplete root history.
                if (log) blockers.Add("无法完整识别重连日志中的曾用目录，请核对项目历史。");
            }
        }
    }

    private void ReadEvents(string path, CancellationToken token)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(File.ReadAllText(path)),
            new JsonReaderOptions { AllowMultipleValues = true });
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            using var document = JsonDocument.ParseValue(ref reader);
            var item = document.RootElement;
            if (Field(item, "event") != "project_root_relinked" || !item.TryGetProperty("details", out var info)) continue;
            string old = Root(Field(info, "previous_root"));
            if (old.Length > 0 && !Same(old, current) && !Same(old, registered)) previous.Add(old);
        }
    }

    private static string Field(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var item) &&
        item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    private static string Normalize(string value) => value.Replace("\\\\", "/").Replace('\\', '/');
    private static string Root(string? value) => !string.IsNullOrWhiteSpace(value) && Path.IsPathFullyQualified(value) &&
        !Path.EndsInDirectorySeparator(Path.TrimEndingDirectorySeparator(value)) ? Normalize(value).TrimEnd('/') : "";

    private static bool ContainsPath(string text, string path)
    {
        if (path.Length == 0) return false;
        // A sibling called "测区-2" is not inside "测区".
        for (int start = 0; start < text.Length;)
        {
            int index = text.IndexOf(path, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return false;
            int end = index + path.Length;
            if (end == text.Length || char.IsWhiteSpace(text[end]) || "/\"'<>|,;)]}，。；）".Contains(text[end]))
                return true;
            start = end;
        }
        return false;
    }

    private ProjectTextReference? Match(string path, string relative, string raw)
    {
        string? batchRoot = null;
        if (Path.GetFileName(path) is "manifest.json" or "采用快照.json" or "装配检查清单.txt")
            reports.TryGetValue(Path.GetDirectoryName(path)!, out batchRoot);
        bool now = false, prior = false, old = false, batch = false, mapped = false;
        void Scan(string text)
        {
            text = Normalize(text);
            now |= ContainsPath(text, current);
            prior |= !Same(current, registered) && ContainsPath(text, registered);
            old |= previous.Any(r => ContainsPath(text, r));
            batch |= batchRoot != null && ContainsPath(text, batchRoot);
            mapped |= mappings.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
        }

        Scan(raw);
        if (Path.GetExtension(path).ToLowerInvariant() is ".json" or ".jsonl" &&
            (raw.Contains(@"\u", StringComparison.Ordinal) || raw.Contains(@"\/", StringComparison.Ordinal)))
        {
            try
            {
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(raw),
                    new JsonReaderOptions { AllowMultipleValues = true });
                while (reader.Read())
                    if (reader.TokenType == JsonTokenType.String && reader.ValueIsEscaped) Scan(reader.GetString()!);
            }
            catch (JsonException) { } // Keep any plain text matches even in incomplete JSON.
        }
        if (!now && !prior && !old && !batch && !mapped) return null;
        return new(relative, now, prior, old, batch, mapped, batchRoot != null || Same(events, path));
    }
}
