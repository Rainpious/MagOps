using System.Text.Json;

namespace MagOps.Reporting;

internal sealed partial class QualityLineTrace
{
    private const string Observations = "quality-table";
    private const string Design = "quality-design-kml";
    private const string Original = QualityOffsetImport.OriginalObservedRole;
    private const string Zip = "quality-original-design-zip";
    private const string Confirmation = "quality-import-confirmation";

    internal sealed record Reference(ReportSource Primary, IReadOnlyList<ReportSource> Sources, string InputHash,
        string Columns, IReadOnlyList<ReportSource> Companions);

    internal Reference Verify(string metric, bool fromTable, string? selectedHash)
    {
        var batch = BatchFiles(metric);
        if (fromTable && selectedHash != batch[0].Sha256)
            throw new IOException("引用过程中逐线统计表发生变化。");
        var json = new ReportSource("quality-reference", Path.Combine(directory, ResultName), ResultHash);
        var sources = new List<ReportSource>(batch) { json };
        var observed = Single(Observations);
        if (observed.Sha256 != Result.Request.SourceSha256 ||
            !SamePath(observed.Path, Result.Request.SourcePath))
            throw new InvalidDataException("原始实飞表与验算请求不匹配。");
        sources.Add(VerifyFile(observed));

        string mapping = Columns(metric);
        if (metric == Offset)
        {
            if (Result.Request.OffsetReferenceMode == "DESIGN_KML")
            {
                sources.AddRange(VerifyDesign());
                if (Result.Sources.Any(s => s.Role is Original or Zip or Confirmation))
                {
                    var raw = Single(Original);
                    var archive = Single(Zip);
                    var confirmation = Single(Confirmation);
                    sources.Add(VerifyFile(raw));
                    sources.Add(VerifyFile(archive));
                    sources.Add(VerifyFile(confirmation));
                    mapping = OriginalColumns(raw, archive, confirmation) + "\n" + mapping;
                }
            }
            else if (Result.Request.OffsetReferenceMode != "SEGMENTATION_REFERENCE")
                throw new InvalidDataException("实测拟合或不明参考几何不能用于设计偏航距。");
        }
        if (QualityCheckService.Hash(json.Path) != json.Sha256)
            throw new IOException("核对逐线来源时验算结果发生变化。");
        return new(fromTable ? batch[0] : json, sources, Input(Result, metric), mapping, batch);
    }

    // The older full-report reference already adds and hashes its JSON sources.
    // Include the per-line files as well, without converting a report rendering
    // into another original calculation or attaching one metric to another.
    internal ReportSource[] SnapshotSources()
    {
        foreach (var source in Result.Sources) ValidatePath(source);
        if (Result.DesignCatalogFingerprint.Length != 0) CheckDesignRoot();
        var extra = new List<ReportSource>();
        foreach (string metric in new[] { Dynamic, Offset }.Where(m => Included(Result, m)))
        {
            var files = Verify(metric, false, null).Companions;
            extra.AddRange(files.Select(s => s with { Role = "quality-" + metric + ":" + s.Role }));
        }
        return extra.DistinctBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private ReportSource Single(string role)
    {
        var matches = Result.Sources.Where(f => f.Role == role).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("逐线验算缺少唯一的原始来源或对应记录。");
        return matches[0];
    }

    private static void ValidatePath(ReportSource source)
    {
        switch (source.Role)
        {
            case Observations: Local(source.Path, ".csv", ".tsv", ".txt"); break;
            case Design: Local(source.Path, ".kml"); break;
            case Original: Local(source.Path, ".csv"); break;
            case Zip: Local(source.Path, ".zip"); break;
            case Confirmation: Local(source.Path, ".json"); break;
            default: throw new InvalidDataException("原生逐线验算含未知类型的来源。");
        }
    }

    private static ReportSource VerifyFile(ReportSource source)
    {
        ValidatePath(source);
        if (QualityCheckService.Hash(source.Path) != source.Sha256)
            throw new IOException("原生逐线统计所用实测、设计或确认资料已变化，请重新验算。");
        return source with { Role = "quality-reference-source:" + source.Role };
    }

    private ReportSource[] VerifyDesign()
    {
        var declared = CheckDesignRoot();
        var files = declared.Select(VerifyFile).ToArray();
        QualityCheckService.CheckLineCatalog(Result, declared);
        return files;
    }

    private ReportSource[] CheckDesignRoot()
    {
        string path = Result.Request.KmlPath;
        var files = Result.Sources.Where(s => s.Role == Design).ToArray();
        if (files.Length == 0 || !IsHash(Result.DesignCatalogFingerprint))
            throw new InvalidDataException("偏航距验算缺少已绑定的设计文件。");
        Local(path);
        path = Path.GetFullPath(path);
        bool folder = Directory.Exists(path);
        string prefix = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
        foreach (var source in files)
        {
            ValidatePath(source);
            if (folder ? !source.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) : !SamePath(source.Path, path))
                throw new InvalidDataException("设计 KML 超出所选设计来源的范围。");
        }
        return files;
    }

    private static string OriginalColumns(ReportSource measured, ReportSource zip, ReportSource evidence)
    {
        using var stream = File.OpenRead(evidence.Path);
        var preview = JsonSerializer.Deserialize<OffsetImportPreview>(stream,
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false });
        if (preview is not { Status: "CONFIRMED", Observed: not null, Design: not null, Epsg: not null } ||
            string.IsNullOrWhiteSpace(preview.ConfirmationId) || preview.Observed.Sha256 != measured.Sha256 ||
            preview.Design.Sha256 != zip.Sha256 || !SamePath(preview.Observed.Path, measured.Path) ||
            !SamePath(preview.Design.Path, zip.Path))
            throw new InvalidDataException("偏航距的实测原表、设计 ZIP 与测线对应确认不一致。");
        return $"实飞原表（EPSG {preview.Epsg}）　测线 {preview.LineColumn}，X {preview.XColumn}，Y {preview.YColumn}";
    }

    private string Columns(string metric)
    {
        var c = Result.Request.Columns;
        var pairs = new List<(string Name, int? Column)> { ("测线", c.Mother), ("采集段", c.Segment) };
        if (metric == Dynamic)
        {
            pairs.AddRange([("磁场", c.Magnetic), ("任务", c.Task), ("来源", c.Source), ("原记录号", c.SourceRecord),
                ("日期", c.Date), ("时间", c.Timestamp), ("相对秒", c.RelativeSeconds)]);
        }
        if (metric == Offset || Result.Request.FilterGradient)
            pairs.AddRange([("经度", c.Longitude), ("纬度", c.Latitude), ("东坐标", c.Easting), ("北坐标", c.Northing)]);
        return "验算输入表　" + string.Join("，", pairs.Where(p => p.Column >= 0)
            .Select(p => $"{p.Name} 第 {p.Column + 1} 列"));
    }

    private static bool IsHash(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);

    private static bool SamePath(string a, string b) => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && Path.GetFullPath(a).Equals(Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    // Validate the declared type and each directory before reading externally
    // bound inputs. No lookup by basename and no network or link traversal.
    private static void Local(string path, params string[] suffixes)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("逐线验算缺少已绑定的本地文件路径。");
        path = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal) || path != Path.GetFullPath(path) ||
            suffixes.Length > 0 && !suffixes.Any(s => path.EndsWith(s, StringComparison.OrdinalIgnoreCase)) ||
            OperatingSystem.IsWindows() && (path.AsSpan(2).Contains(':') ||
                new DriveInfo(path).DriveType is not (DriveType.Fixed or DriveType.Removable)))
            throw new InvalidDataException("逐线验算来源必须是已绑定的本地文件，不能更换路径或文件类型。");
        string current = Path.GetPathRoot(path)!;
        if (path == current) throw new InvalidDataException("不能将磁盘根目录作为设计来源。");
        foreach (string part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new InvalidDataException("逐线验算不能通过链接、联接目录或离线占位文件读取。");
        }
    }
}

public sealed partial class QualityCheckService
{
    internal static void CheckLineCatalog(QualityCheckResult result, ReportSource[] declared)
    {
        if (CatalogFingerprint(new QualityRouteCatalogResult([], declared, [])) != result.DesignCatalogFingerprint)
            throw new InvalidDataException("偏航距所登记的 KML 文件集合与原设计指纹不一致。");
        ValidateCatalog(result);
    }
}
