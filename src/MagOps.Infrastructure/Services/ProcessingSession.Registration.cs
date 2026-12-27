using System.Text.Json;

namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    /// <summary>Register only the selected branch and the colour zones used by its own images.</summary>
    public static List<string> MapFilesForRegistration(string result)
    {
        string root = Path.GetFullPath(result);
        string manifest = Path.Combine(root,"result.json");
        string maps = Path.Combine(root,"maps");
        using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
        JsonElement meta = document.RootElement;
        var list = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string file,string? sha)
        {
            if (string.IsNullOrWhiteSpace(sha) || !File.Exists(file) ||
                !string.Equals(FileHash(file,default),sha,StringComparison.OrdinalIgnoreCase))
                throw new IOException("登记文件与批次清单不符，请核对 " + Path.GetFileName(file));
            if (known.Add(file)) list.Add(file);
        }
        foreach (var entry in meta.GetProperty("artifactSha256").EnumerateObject())
        {
            string path = Child(root,entry.Name);
            if (string.Equals(Path.GetDirectoryName(path),maps,StringComparison.OrdinalIgnoreCase) &&
                Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".kmz")
                Add(path,entry.Value.GetString());
        }
        if (list.Count == 0) throw new InvalidDataException("批次缺少图件记录。");
        foreach (var legend in meta.GetProperty("legends").EnumerateArray())
        {
            var transform = legend.GetProperty("Transform");
            string zone = Child(root,transform.GetProperty("ZoneFile").GetString()!);
            if (!zone.EndsWith(".zon",StringComparison.OrdinalIgnoreCase) ||
                Path.GetRelativePath(root,zone).Split(Path.DirectorySeparatorChar)[0].Equals("branches",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("色带文件不属于当前图件分支。");
            Add(zone,transform.GetProperty("ZoneSha256").GetString());
        }
        if (meta.TryGetProperty("processing",out var processing))
            Add(Path.Combine(root,"processing.json"),processing.GetProperty("ProcessingSha256").GetString());
        list.Add(manifest);
        return list;
    }
}
