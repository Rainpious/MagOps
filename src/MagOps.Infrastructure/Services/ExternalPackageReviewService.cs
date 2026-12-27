using System.Text.Json;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Storage;

namespace MagOps.Infrastructure.Services;

public static partial class ExternalPackageService
{
    internal const string ReviewBoundary = "内部引用未验证。文件完整性与人工复核均不自动授予生产资格。";

    internal static ExternalPackageManifest ParseManifest(byte[] bytes) =>
        JsonSerializer.Deserialize<ExternalPackageManifest>(bytes, Json)
        ?? throw new InvalidDataException("成果包清单为空。");

    public static IReadOnlyList<ExternalPackageInspection> Summarize(string root, CancellationToken token = default)
    {
        var rows = new JsonStore().Read(ProjectPaths.Json(root, "artifacts.json"), new List<ArtifactRecord>());
        return new ExternalPackageEvaluator(root, rows, token).All();
    }

    /// <summary>Resolve only packages containing these files. Other workareas and unrelated packages stay unread.</summary>
    public static IReadOnlyList<ExternalPackageInspection> InspectSources(string root, IEnumerable<string> fullPaths,
        CancellationToken token = default)
    {
        root = Path.GetFullPath(root);
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in fullPaths)
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(path)) continue;
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative)) continue;
            if (Path.GetFileName(relative).Equals("external-package.json", StringComparison.OrdinalIgnoreCase)) candidates.Add(relative);
            int i = 0;
            while ((i = relative.IndexOf("/files/", i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                candidates.Add(relative[..i] + "/external-package.json");
                i += "/files".Length;
            }
        }
        if (candidates.Count == 0) return [];
        var rows = new JsonStore().Read(ProjectPaths.Json(root, "artifacts.json"), new List<ArtifactRecord>());
        var families = rows.Where(a => a.SourceKind == "external_package" && candidates.Contains(a.SourceRef))
            .ToLookup(a => a.SourceRef, StringComparer.OrdinalIgnoreCase);
        ExternalPackageEvaluator? evaluator = null;
        var result = new List<ExternalPackageInspection>();
        foreach (string relative in candidates.Order(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (families.Contains(relative))
            {
                evaluator ??= new ExternalPackageEvaluator(root, rows, token);
                foreach (string family in families[relative].Select(r => r.VersionFamily).Distinct())
                    result.Add(evaluator.Evaluate(family));
            }
            else if (File.Exists(ProjectChangePreview.Within(root, relative)))
            {
                // A package copy without its registry cannot supply evidence of an actual review.
                result.Add(new("", "UNREGISTERED", ["已有外部包清单，但未找到本项目的文件族登记。"]) { ManifestPath = relative });
            }
        }
        return result;
    }

    /// <summary>Refresh the materialized status and persist invalidations in the same write as the family.</summary>
    public static IReadOnlyList<ExternalPackageInspection> RefreshReviews(string root, CancellationToken token = default)
    {
        using var guard = WorkspaceFileLock.AcquireForRoot(root);
        var store = new JsonStore();
        var path = ProjectPaths.Json(root, "artifacts.json");
        var rows = store.Read(path, new List<ArtifactRecord>());
        var changes = new List<ArtifactRecord>();
        var result = ApplyInspection(root, rows, changes, token);
        token.ThrowIfCancellationRequested();
        if (changes.Count > 0) store.Write(path, rows);
        return result;
    }

    /// <summary>Compare against exactly the package the operator saw; no mutable file or manifest is written.</summary>
    public static IReadOnlyList<ExternalPackageInspection> Review(string root, ExternalPackageInspection expected,
        string decision, string reviewer, string evidence, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (string.IsNullOrWhiteSpace(reviewer) || string.IsNullOrWhiteSpace(evidence))
            throw new ArgumentException("请填写复核人和本次复核依据或原因。");
        token.ThrowIfCancellationRequested();
        using var guard = WorkspaceFileLock.AcquireForRoot(root);
        var store = new JsonStore();
        var path = ProjectPaths.Json(root, "artifacts.json");
        var rows = store.Read(path, new List<ArtifactRecord>());
        var current = new ExternalPackageEvaluator(root, rows, token).Evaluate(expected.PackageId);
        EnsureSameReview(expected, current);
        bool allowed = decision switch
        {
            "VERIFIED" => current.CanVerify,
            "RETIRED" => current.CanRetire,
            "REVIEW_REQUIRED" => current.CanReopen,
            _ => false
        };
        if (!allowed) throw new InvalidOperationException("当前文件及复核状态不允许该操作。请刷新，核对资料和来源。");
        var row = rows.Single(r => r.ArtifactId == current.PackageId);
        (row.ExternalPackageReviews ??= []).Add(new(
            Guid.NewGuid().ToString("N"), current.PackageId, current.ManifestSha256, decision,
            reviewer.Trim(), evidence.Trim(), DateTimeOffset.UtcNow, new(current.SourceReviews)));
        // Propagate a withdrawal to every dependent package without a second, fallible ledger write.
        var result = ApplyInspection(root, rows, [], token);
        var updated = result.Single(i => i.PackageId == current.PackageId);
        if (updated.ReviewStatus != decision || current.FileStatus != updated.FileStatus ||
            updated.Manifest is null || !SameSources(current, updated))
            throw new InvalidOperationException("保存期间文件或来源发生变化，请刷新后再复核。");
        token.ThrowIfCancellationRequested();
        store.Write(path, rows);
        return result;
    }

    private static bool SameSources(ExternalPackageInspection left, ExternalPackageInspection right) =>
        left.SourceReviews.Count == right.SourceReviews.Count &&
        left.SourceReviews.All(s => right.SourceReviews.GetValueOrDefault(s.Key) == s.Value);

    private static void EnsureSameReview(ExternalPackageInspection expected, ExternalPackageInspection current)
    {
        if (current.ProjectId != expected.ProjectId || current.WorkareaId != expected.WorkareaId ||
            current.ManifestPath != expected.ManifestPath || current.ManifestSha256 != expected.ManifestSha256 ||
            current.Status != expected.Status || current.ReviewStatus != expected.ReviewStatus ||
            current.FileStatus != expected.FileStatus || !current.Issues.SequenceEqual(expected.Issues) ||
            !current.History.Select(r => r.ReviewId).SequenceEqual(expected.History.Select(r => r.ReviewId)) ||
            !SameSources(current, expected))
            throw new InvalidOperationException("项目、文件族、来源或复核记录已变化，请刷新核对后再提交。");
    }

    internal static IReadOnlyList<ExternalPackageInspection> ApplyInspection(string root, List<ArtifactRecord> rows,
        List<ArtifactRecord> changed, CancellationToken token = default)
    {
        var groups = rows.Where(r => r.SourceKind == "external_package").ToLookup(r => r.VersionFamily ?? "");
        if (groups.Count == 0) return [];
        var evaluator = new ExternalPackageEvaluator(root, rows, token);
        var results = evaluator.All();
        bool newInvalidations = false;
        for (int n = 0; n < results.Length; n++)
        {
            token.ThrowIfCancellationRequested();
            var item = results[n];
            string reason = string.Join("；", item.Issues);
            string freshness = item.FileStatus == "INTACT" ? "UNVERIFIED" : "STALE";
            foreach (var member in groups[item.PackageId])
            {
                bool invalidated = member.ArtifactId == item.PackageId &&
                    member.ExternalPackageReviews?.LastOrDefault() is { Decision: "VERIFIED" } && item.ReviewStatus != "VERIFIED";
                if (invalidated)
                {
                    // Keep the original review. Restoring the same bytes cannot silently restore that approval.
                    var history = member.ExternalPackageReviews!;
                    var previous = history[^1];
                    history.Add(new(Guid.NewGuid().ToString("N"), item.PackageId, previous.ManifestSha256,
                        "INVALIDATED", "", reason, DateTimeOffset.UtcNow, new(item.SourceReviews)));
                    newInvalidations = true;
                }
                string change = !File.Exists(Path.Combine(root, member.Path)) ? "MISSING" :
                    evaluator.ChangedPaths.Contains(member.Path) ? "CHANGED_SINCE_LAST_SCAN" : "UNCHANGED";
                if (!invalidated && member.SourceFreshnessStatus == freshness && member.QualityStatus == item.Status &&
                    member.FreshnessReason == reason && member.ChangeStatus == change && member.Selected == false) continue;
                member.SourceFreshnessStatus = freshness;
                member.QualityStatus = item.Status;
                member.Selected = false;
                member.FreshnessReason = reason;
                member.ChangeStatus = change;
                changed.Add(member);
            }
        }
        // Newly recorded invalidations also change the revision shown by downstream packages.
        return newInvalidations ? new ExternalPackageEvaluator(root, rows, token).All() : results;
    }
}
