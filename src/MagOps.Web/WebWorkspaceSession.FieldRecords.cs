using System.Globalization;
using MagOps.Core;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record WebFieldRecord(string Context, string Kind, string? Id, string? Revision,
    string Date, Dictionary<string, string> Values, string[]? Files = null, bool KeepDesign = false);
internal sealed record WebFieldImport(string Context, string[] Paths, bool Recursive = true);
internal sealed record WebFieldAnalysis(string Context, string? Date = null, string? Route = null,
    int DailySorties = 8, int Relocations = 1, bool Full = false);

internal sealed partial class WebWorkspaceSession
{
    private readonly FieldMagDataService _fieldData = new();
    private readonly FieldOperationsAnalysisService _fieldProgress = new();
    private readonly FieldDataImportService _fieldIntake = new(new JsonStore());
    private FieldScan? _fieldScan;

    private sealed record FieldScope(string Root, WorkareaRecord Area, string Folder, TimeZoneInfo Zone);
    private sealed record FieldScan(FieldScope Scope, FieldMagFolderAnalysis Analysis, FieldDataConsistencyReport Consistency,
        FieldMagIncrementalScanStatistics Statistics, IReadOnlyList<FieldMagDailyCoverageSummary> Coverage);

    private FieldScope FieldRegion(string context)
    {
        CheckContext(context);
        string root = RequireRoot();
        var area = RequireArea(root);
        return new(root, area, _layout.ResolveWorkareaFolder(root, area.Path, "workarea.field"),
            WorkspaceService.ResolveProjectTimeZone(_workspaces.GetWorkspaceReadOnly(root)));
    }

    public object ReadField(string context)
    {
        lock (_gate)
        {
            var scope = FieldRegion(context);
            var field = Fieldwork();
            var areas = _workspaces.GetWorkareas(scope.Root);
            var designs = Routes(scope.Root, scope.Area);
            var settings = field.GetFieldOperationsSettings(scope.Root, scope.Area.Path);
            var flights = field.ListFlights(scope.Root).Where(row => OwnFlight(row, scope.Area, areas)).ToArray();
            var stations = field.ListBaseStations(scope.Root).Where(row => SharedField(row.WorkareaRef, scope.Area)).ToArray();
            var logs = field.ListDailyLogs(scope.Root).Where(row => SharedField(row.WorkareaRef, scope.Area)).ToArray();
            var files = _fieldIntake.List(scope.Root).Where(row => SameFieldPath(row.WorkareaPath, scope.Area.Path)).ToArray();
            var linked = flights.SelectMany(row => row.RawArtifacts.Select(path => new { row.BatchId, path }))
                .GroupBy(row => row.path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Select(row => row.BatchId).ToArray(), StringComparer.OrdinalIgnoreCase);
            var progress = field.ListFieldDailyProgress(scope.Root)
                .Where(row => WorkareaIdentityResolver.Resolve(areas, row.Workarea).Workarea?.WorkareaId == scope.Area.WorkareaId ||
                    SameFieldPath(row.Workarea, scope.Area.Path))
                .OrderByDescending(row => row.Date, StringComparer.Ordinal).Take(40).ToArray();
            var equipment = field.ListEquipment(scope.Root).Where(VisibleEquipment).Select(row => new
            {
                id = EquipmentKey(row), row.Model, row.EquipmentId, row.Category
            }).ToArray();
            return new
            {
                area = scope.Area.DisplayName, areaId = scope.Area.WorkareaId, folder = scope.Folder, timeZone = scope.Zone.Id,
                today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, scope.Zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                flights, stations, logs, files, linked, progress, equipment,
                routes = designs.Select(route => new
                {
                    route.Id, route.Name, path = Path.GetRelativePath(scope.Root, route.Path).Replace('\\', '/')
                }).ToArray(),
                activeRoute = designs.FirstOrDefault(route => string.Equals(route.Path, _activeFile, StringComparison.OrdinalIgnoreCase))?.Id
                    ?? designs.FirstOrDefault()?.Id,
                dailySorties = settings?.ExpectedDailySorties ?? 8, relocations = settings?.AcceptedRelocations ?? 1,
                flightStatuses = AppConstants.FlightStatuses,
                analysis = _fieldScan is { } scan && SameScope(scan.Scope, scope) ? SummarizeField(scan) : null
            };
        }
    }

    public object ReadFieldRoute(string context, string id)
    {
        lock (_gate)
        {
            var scope = FieldRegion(context);
            var selected = RequireFieldRoute(scope, id);
            return new
            {
                selected.Name, selected.Sha256,
                sorties = selected.Snapshot.Sorties.Select(sortie => sortie.Name).ToArray(), selected.Snapshot.Fingerprint
            };
        }
    }

    private sealed record SelectedFieldRoute(string Name, string RelativePath, string Sha256, FieldRouteSnapshot Snapshot);

    private SelectedFieldRoute RequireFieldRoute(FieldScope scope, string id)
    {
        var entry = Routes(scope.Root, scope.Area).SingleOrDefault(route => route.Id == id)
            ?? throw new InvalidDataException("请选择当前工区已有的航线工程。");
        string hash = GeneratedArtifactIdentity.Hash(entry.Path);
        var snapshot = _fieldProgress.ReadRouteProjectSnapshot(entry.Path)
            ?? throw new InvalidDataException("所选航线工程没有正式架次。");
        if (GeneratedArtifactIdentity.Hash(entry.Path) != hash)
            throw new TieWebConflictException("航线工程已更新，请重新选择后再保存。");
        return new(entry.Name, Path.GetRelativePath(scope.Root, entry.Path).Replace('\\', '/'), hash, snapshot);
    }

    public object SaveFieldRecord(WebFieldRecord input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            DateTime date = FieldDate(input.Date);
            string day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string Value(string name) => (input.Values.GetValueOrDefault(name) ?? "").Trim();
            string[] paths = ResolveFieldFiles(scope, input.Files);
            var field = Fieldwork();
            switch (input.Kind)
            {
                case "flight":
                    var existing = input.Id is null ? null : field.ListFlights(scope.Root).FirstOrDefault(row => row.BatchId == input.Id
                        && OwnFlight(row, scope.Area, _workspaces.GetWorkareas(scope.Root)));
                    RequireFieldRevision(input, existing?.UpdatedAt);
                    if (existing is not null && existing.Date != day)
                        throw new InvalidDataException("更新架次时沿用原作业日期。");
                    bool keepDesign = input.KeepDesign && existing is not null;
                    var route = !keepDesign && Value("route") is { Length: > 0 } routeId ? RequireFieldRoute(scope, routeId) : null;
                    var aircraft = ResolveEquipment(Value("aircraft"));
                    var meter = ResolveEquipment(Value("magnetometer"));
                    var station = Value("station") is { Length: > 0 } stationId ?
                        field.ListBaseStations(scope.Root).SingleOrDefault(item => item.RecordId == stationId &&
                            SharedField(item.WorkareaRef, scope.Area) && item.Date == day)
                        ?? throw new InvalidDataException("请选择当前作业日及工区的日变站。") : null;
                    string sortie = keepDesign ? existing!.DesignLink?.SortieId ?? "" : Value("sortie");
                    if (!keepDesign && sortie.Length > 0 && (route is null || !route.Snapshot.Sorties.Any(item => item.Name == sortie)))
                        throw new InvalidDataException("设计架次须属于所选航线版本。");
                    if (route is not null && route.Sha256 != Value("routeHash"))
                        throw new TieWebConflictException("所选航线版本已变化，请重新选择确认。");
                    string hash = keepDesign ? existing!.DesignLink?.RouteSha256 ?? "" : route?.Sha256 ?? "";
                    var link = new FlightDesignLink(hash, sortie, aircraft?.Id ?? "", meter?.Id ?? "", station?.RecordId ?? "");
                    string status = Value("status") is { Length: > 0 } flightStatus ? flightStatus : "PLANNED";
                    string a = aircraft?.Name ?? Value("aircraftText");
                    string m = meter?.Name ?? Value("magnetometerText");
                    string b = station?.StationId ?? Value("stationText");
                    string version = keepDesign ? existing!.RouteVersion : route?.RelativePath ?? "";
                    var flightFiles = UpdatedFieldAttachments(scope, existing?.RawArtifacts, input.Files, paths);
                    return existing is null
                        ? field.AddFlight(scope.Root, day, scope.Area.DisplayName, a, m, b, version, Value("operator"),
                            Value("start"), Value("end"), flightFiles, Value("result"), null, status, Value("notes"), scope.Area.WorkareaId, link)
                        : field.UpdateFlight(scope.Root, existing.BatchId, status, Value("start"), Value("end"), version,
                            flightFiles, Value("result"), null, Value("notes"), link, a, m, b, Value("operator"));
                case "base":
                    var current = input.Id is null ? null : field.ListBaseStations(scope.Root)
                        .FirstOrDefault(item => item.RecordId == input.Id && item.WorkareaRef == scope.Area.WorkareaId);
                    RequireFieldRevision(input, current?.UpdatedAt);
                    if (current is not null && current.Date != day)
                        throw new InvalidDataException("更新日变站时沿用原作业日期。");
                    if (Value("latitude") is { Length: > 0 } lat &&
                        (!double.TryParse(lat, CultureInfo.InvariantCulture, out double latitude) || !double.IsFinite(latitude) || Math.Abs(latitude) > 90))
                        throw new InvalidDataException("纬度须采用有效十进制度。");
                    if (Value("longitude") is { Length: > 0 } lon &&
                        (!double.TryParse(lon, CultureInfo.InvariantCulture, out double longitude) || !double.IsFinite(longitude) || Math.Abs(longitude) > 180))
                        throw new InvalidDataException("经度须采用有效十进制度。");
                    string stationStatus = Value("status") is { Length: > 0 } selected ? selected : "RECORDED";
                    if (stationStatus is not ("RECORDED" or "REVIEW_REQUIRED" or "BLOCKED"))
                        throw new InvalidDataException("请选择有效的日变站状态。");
                    var attachments = UpdatedFieldAttachments(scope, current?.Artifacts, input.Files, paths);
                    return current is null
                        ? field.AddBaseStation(scope.Root, day, Value("station"), Value("site"), Value("longitude"), Value("latitude"),
                            Value("elevation"), Value("crs"), Value("timeBasis"), Value("interval"), Value("start"), Value("end"),
                            attachments, stationStatus, Value("notes"), scope.Area.WorkareaId)
                        : field.UpdateBaseStation(scope.Root, current.RecordId, day, Value("station"), Value("site"), Value("longitude"),
                            Value("latitude"), Value("elevation"), Value("crs"), Value("timeBasis"), Value("interval"),
                            Value("start"), Value("end"), attachments, stationStatus, Value("notes"));
                case "daily":
                    var log = field.ListDailyLogs(scope.Root).FirstOrDefault(item => item.Date == day && item.WorkareaRef == scope.Area.WorkareaId);
                    RequireFieldRevision(input, log?.UpdatedAt);
                    if (log is not null && input.Id != log.LogId)
                        throw new TieWebConflictException("该作业日已有日志，请重新打开。");
                    return field.SaveDailyLog(scope.Root, day, Value("weather"), Value("site"), Value("completed"),
                        Value("newFiles"), Value("anomalies"), Value("next"), Value("status"), Value("notes"), scope.Area.WorkareaId);
                default: throw new InvalidDataException("未知现场记录类型。");
            }

            (string Id, string Name)? ResolveEquipment(string id)
            {
                if (id.Length == 0) return null;
                var device = RequireEquipment(scope.Root, id);
                return (id, string.IsNullOrEmpty(device.EquipmentId) ? device.Model : device.Model + " " + device.EquipmentId);
            }
        }
    }

    private List<string>? UpdatedFieldAttachments(FieldScope scope, List<string>? existing, string[]? submitted, string[] paths)
    {
        if (submitted is null) return existing;
        if (existing is null || existing.Count == 0) return paths.ToList();
        var selectable = _fieldIntake.List(scope.Root).Where(row =>
                SameFieldPath(row.WorkareaPath, scope.Area.Path) && row.Status != "MISSING")
            .Select(row => row.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return paths.Concat(existing.Where(path => !selectable.Contains(path)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private string[] ResolveFieldFiles(FieldScope scope, string[]? ids)
    {
        if (ids is not { Length: > 0 }) return [];
        var catalog = _fieldIntake.List(scope.Root).Where(row => SameFieldPath(row.WorkareaPath, scope.Area.Path))
            .ToDictionary(row => row.FileId, StringComparer.OrdinalIgnoreCase);
        return ids.Distinct(StringComparer.OrdinalIgnoreCase).Select(id =>
        {
            if (!catalog.TryGetValue(id, out var record))
                throw new InvalidDataException("所选原始文件不在当前工区或文件缺失。");
            string storedPath = FieldDataImportService.ResolveCatalogPath(scope.Root, record.RelativePath);
            if (!File.Exists(ResolveArchivePath(scope.Root, storedPath)))
                throw new InvalidDataException("所选原始文件不在当前工区或文件缺失。");
            return record.RelativePath;
        }).ToArray();
    }

    private static void RequireFieldRevision(WebFieldRecord request, string? actual)
    {
        if (request.Id is not null && (actual is null || actual != request.Revision))
            throw new TieWebConflictException("现场记录已修改或属于其他工区，请重开后保存。");
    }

    private static bool OwnFlight(FlightBatchRecord row, WorkareaRecord area, List<WorkareaRecord> areas) =>
        row.WorkareaRef is { Length: > 0 } id ? id == area.WorkareaId :
            WorkareaIdentityResolver.Resolve(areas, row.Workarea).Workarea?.WorkareaId == area.WorkareaId ||
            SameFieldPath(row.Workarea, area.Path);

    private static bool SharedField(string? id, WorkareaRecord area) => string.IsNullOrEmpty(id) || id == area.WorkareaId;

    private static bool SameFieldPath(string left, string right) => left.Replace('\\', '/').Trim('/')
        .Equals(right.Replace('\\', '/').Trim('/'), StringComparison.OrdinalIgnoreCase);

    private static bool SameScope(FieldScope left, FieldScope right) =>
        SameProject(left.Root, right.Root) && left.Area.WorkareaId == right.Area.WorkareaId && left.Zone.Id == right.Zone.Id;

    private static DateTime FieldDate(string? text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw new InvalidDataException("请选择有效的项目作业日。");
}
