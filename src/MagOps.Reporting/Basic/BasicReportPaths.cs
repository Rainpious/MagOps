namespace MagOps.Reporting;

public sealed partial class BasicReportStore
{
    // Only typed file references follow a copy of this project. Never find a different
    // file by basename or edit authored prose, source JSON, logs, or completed batches.
    private static void TransformPaths(BasicReportData data, Func<string, string> transform)
    {
        foreach (var plate in data.Plates) plate.Path = transform(plate.Path);
        foreach (var item in data.Attachments.Where(a => a.Kind == ReportAttachment.FileKind)) item.Path = transform(item.Path);
        foreach (var item in data.Evidence) item.Path = transform(item.Path);
        foreach (var item in data.MapRecords) item.Path = transform(item.Path);
        foreach (var item in data.Metrics) item.Path = transform(item.Path);
        foreach (var item in data.Trials) item.Path = transform(item.Path);
        for (int i = 0; i < data.Shared.Count; i++)
        {
            var item = data.Shared[i];
            if (item.Category != "成果图" || !item.Key.StartsWith("figure/", StringComparison.Ordinal)) continue;
            data.Shared[i] = item with
            {
                Value = transform(item.Value),
                ReviewedValue = item.ReviewedValue is { } reviewed ? transform(reviewed) : null
            };
        }
    }

    private static bool Inside(string parent, string file)
    {
        var folder = Path.GetFullPath(parent);
        if (!Path.EndsInDirectorySeparator(folder)) folder += Path.DirectorySeparatorChar;
        return Path.GetFullPath(file).StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }

    private static string ProjectRelative(string parent, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string full = Path.GetFullPath(path);
        return Inside(parent, full) ? Path.GetRelativePath(parent, full).Replace('\\', '/') : full;
    }

    private string ExpandProjectPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        if (Path.IsPathFullyQualified(path)) return path;
        if (Path.IsPathRooted(path) || path.Contains(':'))
            throw new InvalidDataException("报告字典中的项目相对路径格式无效。");
        string full = Path.GetFullPath(path, root);
        if (!Inside(root, full) || path.Split('/', '\\').Contains(".."))
            throw new InvalidDataException("报告相对路径超出本项目范围，请核对采用字典。");
        return full;
    }

    private BasicReportData ForStorage(BasicReportData data)
    {
        var copy = BasicReportData.Parse(data.ToJson());
        TransformPaths(copy, path => ProjectRelative(root, path));
        return copy;
    }

    private string RestoreBatchPath(string path, string recordedRoot) =>
        Path.IsPathFullyQualified(recordedRoot) && Path.IsPathFullyQualified(path) && Inside(recordedRoot, path)
            ? ExpandProjectPath(ProjectRelative(recordedRoot, path)) : path;

    private void RestoreBatchPaths(BasicReportData data, string recordedRoot) =>
        TransformPaths(data, path => RestoreBatchPath(path, recordedRoot));

    private static string SnapshotFilePath(string value, string folder)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var full = Path.GetFullPath(value, folder);
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.StartsWith("//", StringComparison.Ordinal))
            throw new InvalidDataException("导入快照含网络或设备路径，请先将相关资料保存到本地。");
        return full;
    }
}
