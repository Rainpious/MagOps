using System.Text.Json;
using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

public sealed partial class BasicCrossingBatch
{
    private sealed record ArchivePair(string Original, string Check, int? Count, double? RepeatLengthM,
        double? RmsNt, double? PrecisionNt);
    private sealed record ArchiveResult(string Mode, string Channel, string SourceFingerprint, string[] SourceFiles,
        string[]? SourceFileHashes, int Count, double? RmsDifferenceNt, double? PrecisionNt,
        string QualityStatus, ArchivePair[] Pairs);

    private static bool HashText(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private ArchiveResult ReadArchive(string folder, string project, string area)
    {
        string path = Path.Combine(folder, "检查线精度结果.json");
        if (!File.Exists(path)) throw new InvalidDataException("请保留原验算目录中的汇总、配对点和两份身份文件。");
        string before = ReportSnapshotBuilder.Hash(path);
        ArchiveResult? result;
        try
        {
            result = JsonSerializer.Deserialize<ArchiveResult>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true, AllowDuplicateProperties = false });
        }
        catch (JsonException ex) { throw new InvalidDataException("无法解析检查线精度结果，请核对原验算文件。", ex); }
        if (result?.Mode != "TIE")
            throw new InvalidDataException("这里只接受联络线交点验算（TIE）。重复线点对请在重复线页单独处理。");
        if (result.QualityStatus != "REFERENCE" || string.IsNullOrWhiteSpace(result.Channel) ||
            !HashText(result.SourceFingerprint) || result.SourceFiles is not { Length: > 0 } ||
            result.SourceFiles.Any(string.IsNullOrWhiteSpace) ||
            result.SourceFileHashes is { } hashes && (hashes.Length != result.SourceFiles.Length || hashes.Any(h => !HashText(h))) ||
            result.Count < 1 || result.Pairs is not { Length: > 0 })
            throw new InvalidDataException("交点验算缺少有效的参考结果、磁通道或批次信息。");
        // Source paths inside JSON are provenance labels, never input paths for this reader.
        AddFile(path, Result, project, area, result);
        if (before != files.Single(f => f.Role == Result).Sha256)
            throw new IOException("读取期间交点验算已更改，请重新引用。");
        return result;
    }

    private void AddFile(string path, string role, string project, string area, ArchiveResult? archive)
    {
        if (!File.Exists(path)) throw new InvalidDataException("联络线资料不全，缺少 " + Path.GetFileName(path));
        string hash = ReportSnapshotBuilder.Hash(path);
        string sidecar = path + GeneratedArtifactIdentity.Suffix;
        string sidecarHash = File.Exists(sidecar) ? ReportSnapshotBuilder.Hash(sidecar) : "";
        var identity = GeneratedArtifactIdentity.Inspect(path);
        if (archive == null && identity.Status == "UNTAGGED" && sidecarHash.Length == 0)
        {
            files.Add(new() { Role = role, Path = path, Sha256 = hash });
            return;
        }
        if (identity.Status != "VERIFIED" || identity.IsProductionStale || identity.IsProjectSpatialReferenceStale ||
            identity.Metadata is not { } m || sidecarHash.Length == 0 || m.ProjectId != project || m.WorkareaId != area ||
            !string.Equals(m.FileName, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(m.ContentSha256, hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("交点来源或身份文件与当前项目、工区或内容不一致，或资料已失效。");
        if (archive == null)
            throw new InvalidDataException("带有 MagOps 身份的成果请通过原检查线验算目录引用。独立交点 CSV 用于已整理的项目明细。");
        if (m.Role != "quality_report" || m.ProcessingStage != "check_line_accuracy" || m.QualityStatus != "REFERENCE" ||
            m.SourceFingerprint != archive.SourceFingerprint || !m.SourceFiles.SequenceEqual(archive.SourceFiles, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("验算汇总、交点明细和配套身份文件的用途、批次或来源不一致。");
        files.Add(new() { Role = role, Path = path, Sha256 = hash });
        files.Add(new() { Role = role + Identity, Path = sidecar, Sha256 = sidecarHash });
    }

    private static void VerifyArchive(ArchiveResult result, IReadOnlyList<ReportCrossingPoint> points, CrossingStats total)
    {
        if (total.Total != result.Count || !Equal(result.RmsDifferenceNt, total.RmsNt) ||
            !Equal(result.PrecisionNt, total.RmsNt / Math.Sqrt(2)))
            throw new InvalidDataException("已配对交点数或复算值与原验算汇总不一致。");
        var groups = points.GroupBy(p => (p.Main, p.Tie)).ToDictionary(g => g.Key, CrossingStats.From);
        var seen = new HashSet<(string, string)>();
        foreach (var pair in result.Pairs)
        {
            if (pair == null || string.IsNullOrWhiteSpace(pair.Original) || string.IsNullOrWhiteSpace(pair.Check) ||
                pair.RepeatLengthM != null || pair.Count is null or < 0 || !seen.Add((pair.Original, pair.Check)))
                throw new InvalidDataException("原验算的测线身份、线对数量或类别不完整，或线对重复。");
            groups.Remove((pair.Original, pair.Check), out var matched);
            if (pair.Count != (matched?.Total ?? 0) || !Equal(pair.RmsNt, matched?.RmsNt) ||
                !Equal(pair.PrecisionNt, matched?.RmsNt / Math.Sqrt(2)))
                throw new InvalidDataException("交点明细与原验算逐对统计不符，请核对两条测线及交点值。");
        }
        if (groups.Count > 0) throw new InvalidDataException("明细中的线对未在验算汇总中登记。");
    }
}
