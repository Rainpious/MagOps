using System.Security.Cryptography;
using System.Text.Json;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Storage;

namespace MagOps.Infrastructure.Services;

/// <summary>One read of the ledger and one inspection per package, including transitive external sources.</summary>
internal sealed class ExternalPackageEvaluator
{
    private readonly string _root;
    private readonly WorkspaceRecord _project;
    private readonly List<WorkareaRecord> _areas;
    private readonly ILookup<string, ArtifactRecord> _ids;
    private readonly ILookup<string, ArtifactRecord> _families;
    private readonly Dictionary<string, ExternalPackageInspection> _cache = new();
    private readonly HashSet<string> _active = [];
    private readonly CancellationToken _token;
    internal readonly HashSet<string> ChangedPaths = new(StringComparer.OrdinalIgnoreCase);

    internal ExternalPackageEvaluator(string root, List<ArtifactRecord> rows, CancellationToken token = default)
    {
        _root = Path.GetFullPath(root);
        var workspace = new WorkspaceService(new JsonStore());
        _project = workspace.GetWorkspaceReadOnly(_root);
        _areas = workspace.GetWorkareas(_root);
        _ids = rows.ToLookup(r => r.ArtifactId);
        _families = rows.Where(r => r.SourceKind == "external_package").ToLookup(r => r.VersionFamily ?? "");
        _token = token;
    }

    internal ExternalPackageInspection[] All() => _families.Select(group => Evaluate(group.Key))
        .OrderBy(i => i.WorkareaName).ThenByDescending(i => i.Declaration?.WorkDate)
        .ThenBy(i => i.ManifestPath, StringComparer.OrdinalIgnoreCase).ToArray();

    internal ExternalPackageInspection Evaluate(string id)
    {
        _token.ThrowIfCancellationRequested();
        if (_cache.TryGetValue(id, out var found)) return found;
        if (_active.Count >= 128 || !_active.Add(id)) throw new InvalidDataException("外部成果来源存在循环或层级过深。");
        var family = _families[id].ToArray();
        var row = family.FirstOrDefault(x => x.ArtifactId == id);
        var path = row?.Path ?? family.FirstOrDefault()?.SourceRef ?? "";
        var area = row?.WorkareaRef ?? family.FirstOrDefault()?.WorkareaRef ?? "";
        var view = new ExternalPackageInspection(id, "STALE", [])
        {
            ProjectId = _project.ProjectId, WorkareaId = area,
            WorkareaName = _areas.FirstOrDefault(a => a.WorkareaId == area)?.DisplayName ?? area,
            ManifestPath = path, ManifestSha256 = row?.Sha256 ?? "",
            FileCount = family.Length - (row is null ? 0 : 1),
            History = row?.ExternalPackageReviews?.ToArray() ?? []
        };
        try
        {
            if (row is null || string.IsNullOrWhiteSpace(id) || _ids[id].Count() != 1 ||
                string.IsNullOrWhiteSpace(row.Sha256) || row.Sha256.Length != 64 ||
                !Path.GetFileName(path).Equals("external-package.json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("清单登记身份、路径或原始指纹不完整。");
            string fullPath = ProjectChangePreview.Within(_root, path);
            if (!File.Exists(fullPath))
                return _cache[id] = Failure(view, "MISSING", "找不到登记清单。");
            byte[] bytes = File.ReadAllBytes(fullPath);
            if (Convert.ToHexString(SHA256.HashData(bytes)) != row.Sha256)
            {
                ChangedPaths.Add(path);
                throw new InvalidDataException("清单内容与登记指纹不符。请核对登记时的原件。");
            }
            ExternalPackageManifest manifest = ExternalPackageService.ParseManifest(bytes);
            ValidateRegistration(manifest, view, family);
            return _cache[id] = InspectFiles(view, manifest, fullPath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
            ArgumentException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return _cache[id] = Failure(view, "STALE", "无法核验登记信息。" + ex.Message);
        }
        finally { _active.Remove(id); }
    }

    private static ExternalPackageInspection Failure(ExternalPackageInspection view, string status, string issue) =>
        view with
        {
            Status = status, FileStatus = status,
            ReviewStatus = view.History.LastOrDefault()?.Decision == "RETIRED" ? "RETIRED" : "REVIEW_REQUIRED",
            Issues = [issue, ExternalPackageService.ReviewBoundary]
        };

    private void ValidateRegistration(ExternalPackageManifest manifest, ExternalPackageInspection view, ArtifactRecord[] rows)
    {
        var d = manifest.Declaration;
        if (manifest.Schema != "magops-external-package-1" || manifest.ProjectId != _project.ProjectId ||
            manifest.PackageId != view.PackageId || manifest.ProjectTimeZone != _project.TimeZoneId ||
            manifest.Files is not { Count: > 0 } || manifest.Sources is null ||
            d is null || d.Scope is not ("day" or "workarea" or "project") || d.WorkareaId != view.WorkareaId ||
            (d.Scope == "project" ? !string.IsNullOrWhiteSpace(d.WorkareaId) || manifest.Sources.Count == 0 :
                _areas.Count(a => a.WorkareaId == d.WorkareaId) != 1))
            throw new InvalidDataException("清单与项目、时区、工区、范围或登记身份不符。");
        if (rows.Length != manifest.Files.Count + 1 ||
            rows.Any(r => r.SourceRef != view.ManifestPath || r.WorkareaRef != d.WorkareaId ||
                r.WorkareaAssignmentStatus != (d.Scope == "project" ? "PROJECT" : "ASSIGNED") ||
                r.ProcessingStage != d.ProcessingStage || _ids[r.ArtifactId].Count() != 1 ||
                r.DerivedFrom is null || !r.DerivedFrom.SequenceEqual((d.SourceArtifactIds ?? []).Distinct())) ||
            manifest.Sources.Any(s => s is null) ||
            !(d.SourceArtifactIds ?? []).Distinct().SequenceEqual(manifest.Sources.Select(s => s.ArtifactId)))
            throw new InvalidDataException("文件族登记不齐或范围、阶段、来源不一致。");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string> { view.PackageId };
        foreach (var f in manifest.Files)
        {
            if (f is null || !ids.Add(f.ArtifactId) || !paths.Add(f.RelativePath))
                throw new InvalidDataException("清单中的成员重复或不完整。");
            var row = _ids[f.ArtifactId].SingleOrDefault();
            string expected = Path.Combine(Path.GetDirectoryName(view.ManifestPath)!, "files", f.RelativePath).Replace('\\', '/');
            if (row is null || row.SourceKind != "external_package" || row.VersionFamily != view.PackageId ||
                row.Path != expected || row.Sha256 != f.Sha256 || row.SizeBytes != f.Length)
                throw new InvalidDataException("成员与登记指纹或身份不符。" + f.RelativePath);
        }
        if (view.History.Any(h => h is null || h.PackageId != view.PackageId ||
            h.ManifestSha256 != view.ManifestSha256 || h.Decision is not ("VERIFIED" or "RETIRED" or "REVIEW_REQUIRED" or "INVALIDATED") ||
            string.IsNullOrWhiteSpace(h.ReviewId) || string.IsNullOrWhiteSpace(h.Evidence) || h.SourceReviews is null ||
            h.ReviewedAt == default || h.Decision != "INVALIDATED" && string.IsNullOrWhiteSpace(h.Reviewer)) ||
            view.History.Select(h => h.ReviewId).Distinct().Count() != view.History.Count)
            throw new InvalidDataException("复核记录与本清单不匹配或记录不完整。");
    }

    private ExternalPackageInspection InspectFiles(ExternalPackageInspection view, ExternalPackageManifest manifest, string path)
    {
        bool missing = false, changed = false, sourcesReady = true;
        var issues = new List<string>();
        var sourceReviews = new Dictionary<string, string>();
        string folder = Path.Combine(Path.GetDirectoryName(path)!, "files");
        void CheckFile(string parent, string relative, string hash)
        {
            _token.ThrowIfCancellationRequested();
            string full = ProjectChangePreview.Within(parent, relative);
            string label = Path.GetRelativePath(_root, full).Replace('\\', '/');
            if (!File.Exists(full)) { missing = true; issues.Add("文件缺失：" + label); }
            else if (GeneratedArtifactIdentity.Hash(full) != hash)
            {
                changed = true;
                ChangedPaths.Add(label);
                issues.Add("文件变化：" + label);
            }
        }
        foreach (var file in manifest.Files) CheckFile(folder, file.RelativePath, file.Sha256);
        if (Directory.Exists(folder))
        {
            var names = manifest.Files.Select(f => f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string file in ProjectChangePreview.EnumerateSafeFiles(folder, _token))
            {
                string relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
                if (names.Contains(relative)) continue;
                changed = true;
                issues.Add("文件族新增未登记文件：" + relative);
            }
        }

        foreach (var source in manifest.Sources)
        {
            CheckFile(_root, source.RelativePath, source.Sha256);
            var row = _ids[source.ArtifactId].SingleOrDefault();
            if (row is null || row.Path != source.RelativePath ||
                (manifest.Declaration.Scope == "project"
                    ? row.WorkareaAssignmentStatus != "ASSIGNED" || string.IsNullOrWhiteSpace(row.WorkareaRef) ||
                        !_areas.Any(a => a.WorkareaId == row.WorkareaRef)
                    : !string.IsNullOrEmpty(row.WorkareaRef) && row.WorkareaRef != view.WorkareaId))
            {
                changed = true;
                issues.Add("来源身份、路径或工区已变化：" + source.RelativePath);
                continue;
            }
            if (row.SourceKind != "external_package" || sourceReviews.ContainsKey(row.VersionFamily)) continue;
            var upstream = Evaluate(row.VersionFamily);
            sourceReviews[row.VersionFamily] = upstream.History.LastOrDefault()?.ReviewId ?? "";
            if (upstream.Status == "VERIFIED") continue;
            sourcesReady = false;
            missing |= upstream.Status == "MISSING";
            changed |= upstream.Status is "STALE" or "RETIRED";
            string reason = upstream.Status switch
            {
                "MISSING" => "缺少文件", "STALE" => "来源已过期", "RETIRED" => "已停用", _ => "尚待复核"
            };
            issues.Add($"上游外部包{reason}：{upstream.ManifestPath}");
        }

        string files = missing ? "MISSING" : changed ? "STALE" : "INTACT";
        var last = view.History.LastOrDefault();
        bool ready = files == "INTACT" && sourcesReady;
        bool verified = last?.Decision == "VERIFIED" && ready &&
            last.SourceReviews.Count == sourceReviews.Count &&
            sourceReviews.All(s => last.SourceReviews.GetValueOrDefault(s.Key) == s.Value);
        if (last?.Decision == "VERIFIED" && !verified && ready) issues.Add("来源复核版本已变更，请重新复核本包。");
        string review = last?.Decision == "RETIRED" ? "RETIRED" : verified ? "VERIFIED" : "REVIEW_REQUIRED";
        issues.Add(ExternalPackageService.ReviewBoundary);
        return view with
        {
            Manifest = manifest, Declaration = manifest.Declaration, SourceCount = manifest.Sources.Count,
            Status = files == "INTACT" ? review : files, ReviewStatus = review, FileStatus = files,
            Issues = issues, SourceReviews = sourceReviews, CanVerify = ready && review == "REVIEW_REQUIRED",
            CanRetire = review != "RETIRED", CanReopen = review is "RETIRED" or "VERIFIED"
        };
    }
}
