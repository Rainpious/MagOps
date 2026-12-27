using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MagOps.Core.Routes;
using MagOps.Infrastructure.Storage;

using System.Text.Json.Serialization;

namespace MagOps.Infrastructure.Services;

public sealed class RouteProjectService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public string Save(
        string path,
        RoutePlanResult plan,
        string outputDirectory,
        string headerlessOrder,
        string coordModeText,
        string startDirectionText,
        string partitionStartSideText,
        RouteSubdivisionWorkspace? subdivisionWorkspace = null,
        string? expectedRevision = null)
    {
        string full = Path.GetFullPath(path);
        using var writeLock = WorkspaceFileLock.AcquireDirectory(Path.GetDirectoryName(full)!);
        var previousSnapshot = File.Exists(full) ? ReadSnapshot(full) : null;
        if (expectedRevision is not null && previousSnapshot?.Revision != expectedRevision)
            throw new InvalidOperationException("航线工程已被其他窗口修改，请重新打开后再保存。");
        RouteProjectFile? previous = previousSnapshot?.Project;
        RouteIdentityService.EnsureReferences(plan.Sorties, previous?.Sorties);
        var project = new RouteProjectFile
        {
            AccessPlanning = plan.AccessPlanning,
            ExtensionData = previous?.ExtensionData,
            CheckLines = plan.CheckLines.ToList(),
            DesignBasis = plan.DesignBasis,
            Margins = plan.Margins,
            SchemaVersion = subdivisionWorkspace is null ? "magops-route-project-2" : "magops-route-project-3",
            SubdivisionWorkspace = subdivisionWorkspace,
            CsvPath = plan.SourcePath,
            CsvLastWriteUtc = File.Exists(plan.SourcePath)
                ? File.GetLastWriteTimeUtc(plan.SourcePath).ToString("O")
                : "",
            CoordMode = coordModeText,
            HeaderlessOrder = headerlessOrder,
            AxisOrderText = headerlessOrder,
            CentralMeridian = plan.CentralMeridian,
            MaxSortieKm = plan.Options.MaxSortieKm,
            OutputDirectory = outputDirectory,
            PartitionCode = plan.PartitionCode,
            PartitionManifestPath = plan.PartitionManifestPath,
            StartDirection = startDirectionText,
            PartitionStartSide = partitionStartSideText,
            TakeoffAnchorMode = plan.Options.TakeoffAnchorMode.ToString(),
            FlightDirection = plan.Options.FlightDirection.ToString(),
            TakeoffAnchorRef = plan.Options.TakeoffAnchorRef,
            CustomTakeoffX = plan.Options.CustomTakeoffX,
            CustomTakeoffY = plan.Options.CustomTakeoffY,
            SelectedStartPid = plan.StartPoint.Pid,
            TakeoffX = plan.Options.TakeoffX,
            TakeoffY = plan.Options.TakeoffY,
            ActiveStartEndpoint = plan.ActiveStartEndpoint,
            KmzAglM = plan.Options.KmzAglM,
            KmzSpeedMps = plan.Options.KmzSpeedMps,
            Sorties = plan.Sorties.Select(CloneSortie).ToList(),
            ExecutionSegments = plan.ExecutionSegments.ToList()
        };

        if (project.AccessPlanning is { } access) RouteAccessPlanner.Validate(access);
        RouteCheckLines.Validate(project.CheckLines);
        ValidateSubdivisionWorkspace(project);
        byte[] content = JsonSerializer.SerializeToUtf8Bytes(project, JsonOptions);
        AtomicFileWriter.Write(full, stream => stream.Write(content));
        return Convert.ToHexString(SHA256.HashData(content));
    }

    public RouteProjectFile Load(string path) => ReadSnapshot(path).Project;

    public void SaveIdentifiedLegacyCopy(string source, string target)
    {
        string path = Path.GetFullPath(target);
        using var writeLock = WorkspaceFileLock.AcquireDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) throw new IOException("生成的航线版本已经存在。");
        var project = Load(source);
        if (project.SubdivisionWorkspace is not null)
            throw new InvalidDataException("请在绘制航线中重存分区工程以核对测线身份。");
        RouteIdentityService.EnsureReferences(project.Sorties);
        if (project.AccessPlanning is { } access) RouteAccessPlanner.Validate(access);
        RouteCheckLines.Validate(project.CheckLines);
        AtomicFileWriter.Write(path, stream => JsonSerializer.Serialize(stream, project, JsonOptions));
    }

    public RouteProjectSnapshot ReadSnapshot(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return ReadSnapshot(stream);
    }

    private static RouteProjectSnapshot ReadSnapshot(Stream stream)
    {
        string revision = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        using var reader = new StreamReader(stream);
        string json = reader.ReadToEnd();
        return new(Parse(json), revision);
    }

    public RouteProjectSnapshot UpdateCheckLines(string path, string expectedRevision, IReadOnlyList<RouteCheckLine> lines)
    {
        string full = Path.GetFullPath(path);
        using var writeLock = WorkspaceFileLock.AcquireDirectory(Path.GetDirectoryName(full)!);
        string json;
        using (var stream = File.OpenRead(full))
        {
            string revision = Convert.ToHexString(SHA256.HashData(stream));
            if (revision != expectedRevision)
                throw new InvalidOperationException("航线工程已被其他窗口修改，请重新读取后再保存。");
            stream.Position = 0;
            using var reader = new StreamReader(stream);
            json = reader.ReadToEnd();
        }
        var document = JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();

        void Update(JsonObject plan)
        {
            var existing = plan["CheckLines"]?.Deserialize<List<RouteCheckLine>>(JsonOptions) ?? [];
            var localIds = existing.Select(line => line.Id).ToHashSet();
            string key = plan.Select(property => property.Key)
                .FirstOrDefault(name => name.Equals("CheckLines", StringComparison.OrdinalIgnoreCase)) ?? "CheckLines";
            plan[key] = JsonSerializer.SerializeToNode(lines.Where(line => line.Design is not null || localIds.Contains(line.Id)), JsonOptions);
        }

        Update(document);
        if (document["subdivision_workspace"]?["Partitions"] is JsonArray partitions)
        {
            foreach (var partition in partitions)
                if (partition?["Plan"] is JsonObject plan) Update(plan);
        }
        string updatedJson = document.ToJsonString(JsonOptions);
        var project = Parse(updatedJson);
        byte[] updatedBytes = System.Text.Encoding.UTF8.GetBytes(updatedJson);
        AtomicFileWriter.Write(full, output => output.Write(updatedBytes));
        return new(project, Convert.ToHexString(SHA256.HashData(updatedBytes)));
    }

    private static RouteProjectFile Parse(string json)
    {
        RouteProjectFile project = JsonSerializer.Deserialize<RouteProjectFile>(json, JsonOptions)
            ?? throw new InvalidDataException("航线工程 JSON 无效。");
        if (project.SchemaVersion is not "magops-route-project-1" and not "magops-route-project-2" and not "magops-route-project-3")
            throw new InvalidDataException($"不支持的航线工程版本：{project.SchemaVersion}");
        if (project.Sorties.Count == 0 && project.SubdivisionWorkspace is null)
            throw new InvalidDataException("航线工程中没有架次。");
        if (project.SchemaVersion == "magops-route-project-1")
            RouteProjectMigration.MigrateV1ExecutionSegmentIdentity(project);
        if (project.AccessPlanning is { } access) RouteAccessPlanner.Validate(access);
        RouteProjectMigration.ValidateExecutionSegmentIdentity(project);
        RouteCheckLines.Validate(project.CheckLines);
        ValidateSubdivisionWorkspace(project);
        return project;
    }

    private static void ValidateSubdivisionWorkspace(RouteProjectFile project)
    {
        var workspace = project.SubdivisionWorkspace;
        if (workspace is null)
        {
            if (project.SchemaVersion == "magops-route-project-3")
                throw new InvalidDataException("分区工程缺少完整工作区快照。");
            return;
        }
        if (workspace.SchemaVersion != "magops-route-subdivision-workspace-1" || workspace.Partitions.Count == 0 ||
            string.IsNullOrWhiteSpace(workspace.MotherKmlContent) ||
            workspace.Partitions.Select(p => p.Index).Distinct().Count() != workspace.Partitions.Count ||
            workspace.Partitions.Any(p => string.IsNullOrWhiteSpace(p.PartitionCode)) ||
            workspace.Partitions.Select(p => p.PartitionCode).Distinct(StringComparer.OrdinalIgnoreCase).Count() != workspace.Partitions.Count ||
            (!string.IsNullOrEmpty(workspace.ActivePartitionCode) && !workspace.Partitions.Any(p => p.PartitionCode == workspace.ActivePartitionCode)))
            throw new InvalidDataException("分区工作区版本、身份或活动分区无效。");
        using var manifest = JsonDocument.Parse(workspace.ManifestJson);
        if (!manifest.RootElement.TryGetProperty("subarea_count", out var count) || count.GetInt32() != workspace.Partitions.Count)
            throw new InvalidDataException("分区清单与工作区子区数量不一致。");
        if (!manifest.RootElement.TryGetProperty("children", out var children) ||
            !children.EnumerateArray().Select(c => c.GetProperty("partition_code").GetString() ?? "")
                .ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(workspace.Partitions.Select(p => p.PartitionCode)))
            throw new InvalidDataException("分区清单与工作区子区身份不一致。");
        foreach (var partition in workspace.Partitions)
        {
            if (manifest.RootElement.TryGetProperty("mother_line_identity", out _) &&
                (!manifest.RootElement.TryGetProperty("datum", out var datum) || datum.ValueKind != JsonValueKind.String ||
                    datum.GetString() != partition.Datum))
                throw new InvalidDataException($"{partition.PartitionCode} 与母区的投影基准不一致。");
            if (!double.IsFinite(partition.CentralMeridian) || partition.CentralMeridian != project.CentralMeridian ||
                !double.IsFinite(partition.MaxSortieKm) || partition.MaxSortieKm <= 0 || !double.IsFinite(partition.AglM) ||
                partition.Boundary.Count < 3 || partition.Boundary.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
                throw new InvalidDataException($"{partition.PartitionCode} 的边界或投影无效。");
            if (partition.Plan is not { } plan) continue;
            RouteCheckLines.Validate(plan.CheckLines);
            if (plan.AccessPlanning is { } access) RouteAccessPlanner.Validate(access);
            if (plan.PartitionCode != partition.PartitionCode || plan.CentralMeridian != partition.CentralMeridian ||
                !plan.SourcePath.Equals(partition.RouteSourcePath, StringComparison.OrdinalIgnoreCase) ||
                plan.Sorties.Any(s => s.Points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))))
                throw new InvalidDataException($"{partition.PartitionCode} 的航线身份或坐标无效。");
            RouteProjectMigration.ValidateExecutionSegmentIdentity(new() { Sorties = plan.Sorties, ExecutionSegments = plan.ExecutionSegments });
            if (partition.EditedSorties.Concat(partition.ReversedSorties).Concat(partition.BoundaryAdjustedSorties)
                .Any(i => i < 0 || i >= plan.Sorties.Count))
                throw new InvalidDataException($"{partition.PartitionCode} 的编辑架次索引无效。");
        }
        PartitionMotherLineIdentityService.ValidateSavedReferences(manifest.RootElement,
            workspace.Partitions.Where(p => p.Plan is not null)
                .Select(p => (p.PartitionCode, (IReadOnlyList<RouteSortie>)p.Plan!.Sorties))
                .Append((project.PartitionCode, project.Sorties)), project.CentralMeridian);
    }

    private static RouteSortie CloneSortie(RouteSortie source) => new()
    {
        Name = source.Name,
        SourceLines = source.SourceLines.ToList(),
        TaskReferences = source.TaskReferences.Select(r => new RouteTaskReference
        {
            LineName = r.LineName,
            SurveyTaskStableId = r.SurveyTaskStableId,
            SurveyLineStableId = r.SurveyLineStableId,
            MotherLineStableId = r.MotherLineStableId,
            SurveyPurpose = r.SurveyPurpose,
            SegmentIndex = r.SegmentIndex,
            RepeatIndex = r.RepeatIndex,
            GeometryFingerprint = r.GeometryFingerprint,
            ExecutionSegmentId = r.ExecutionSegmentId,
            ExecutionSegmentStableId = r.ExecutionSegmentStableId,
            ProtectedExecutionSegment = r.ProtectedExecutionSegment
        }).ToList(),
        Points = source.Points.Select(p => p.Clone()).ToList()
    };
}

public sealed record RouteProjectSnapshot(RouteProjectFile Project, string Revision);
