using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

// A report may use one file from a package. Its byte digest alone cannot capture a
// changed companion, withdrawn source, or later decision about the complete family.
public sealed record BasicPackageSource(string PackageId, string ManifestPath, string ManifestSha256,
    string WorkareaId, string Status, string ReviewId, string Reviewer, DateTimeOffset? ReviewedAt, string Problem)
{
    [JsonIgnore]
    public string Summary => Problem.Length > 0 ? Problem :
        $"已人工复核　{Reviewer}　{ReviewedAt?.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}　内部引用未验证";
}

public sealed partial class BasicReportStore
{
    private IReadOnlyList<BasicPackageSource> PackagesFor(IEnumerable<string> files, CancellationToken token = default)
    {
        try
        {
            return ExternalPackageService.InspectSources(root, files, token).Select(item =>
            {
                var last = item.History.LastOrDefault();
                string problem = item.WorkareaId.Length != 0 && item.WorkareaId != areaId ? "登记工区与当前报告工区不同。" :
                    item.Status switch
                    {
                        "VERIFIED" => "",
                        "RETIRED" => "已停用，请更换来源或重新核实。",
                        "MISSING" => "缺少包内文件或来源。" + item.Issues.FirstOrDefault(),
                        "STALE" => "文件、来源或登记状态已变化。" + item.Issues.FirstOrDefault(),
                        "UNREGISTERED" => "未找到本项目的外部包登记。",
                        _ => "整包待复核，请在“外业管理 → 外部成果登记 → 复核与汇总”核对。"
                    };
                return new BasicPackageSource(item.PackageId, item.ManifestPath, item.ManifestSha256,
                    item.WorkareaId, item.Status, last?.ReviewId ?? "", last?.Reviewer ?? "", last?.ReviewedAt, problem);
            }).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or InvalidDataException or NotSupportedException)
        {
            return [new("", "项目资料台账", "", "", "UNVERIFIED", "", "", null, "外部包登记无法核实。" + ex.Message)];
        }
    }

    private (int Count, int Changes) InspectHistoricalPackages(JsonElement manifest, IEnumerable<string> files,
        StringBuilder report, CancellationToken token)
    {
        if (!manifest.TryGetProperty("Packages", out var records)) return (0, 0);
        var previous = records.Deserialize<BasicPackageSource[]>(BasicReportData.Json)
            ?? throw new InvalidDataException("批次中的外部成果包记录不可读。");
        if (previous.Any(r => r is null || string.IsNullOrWhiteSpace(r.ManifestPath)))
            throw new InvalidDataException("批次中的外部成果包记录不完整。");
        var current = PackagesFor(files, token);
        int count = 0, changes = 0;
        foreach (var path in previous.Select(p => p.ManifestPath).Concat(current.Select(p => p.ManifestPath))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (count++ == 0) report.AppendLine().AppendLine("外部成果包复核记录对照");
            var before = previous.FirstOrDefault(p => p.ManifestPath.Equals(path, StringComparison.OrdinalIgnoreCase));
            var now = current.FirstOrDefault(p => p.ManifestPath.Equals(path, StringComparison.OrdinalIgnoreCase));
            bool same = before == now;
            if (!same) changes++;
            report.AppendLine((same ? "一致　" : "已变化　") + path)
                .AppendLine("    本批　" + (before?.Summary ?? "无此登记"))
                .AppendLine("    当前　" + (now?.Summary ?? "未找到原登记"));
            if (!same) report.AppendLine($"    记录 ID　{before?.ReviewId} → {now?.ReviewId}");
        }
        return (count, changes);
    }
}
