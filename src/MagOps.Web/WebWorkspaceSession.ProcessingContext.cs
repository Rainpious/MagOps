using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;

internal sealed partial class WebWorkspaceSession
{
    private sealed record ProcessingFlight(string Id, string Label, string? Route, string? RouteHash, bool VersionAvailable);
    private sealed record ProcessingHandoff(string Date, string? Route, string? Batch, bool NeedsBatch,
        string Message, IReadOnlyList<ProcessingFlight> Flights);

    private ProcessingHandoff FieldProcessingHandoff(FieldScope scope, string date, string? requestedBatch = null)
    {
        FieldDate(date);
        var routes = Routes(scope.Root, scope.Area);
        var areas = _workspaces.GetWorkareas(scope.Root);
        var worker = Fieldwork();
        var flights = worker.ListFlights(scope.Root)
            .Where(row => row.Date == date && row.Status != "PLANNED" && OwnFlight(row, scope.Area, areas))
            .Select(row =>
            {
                var route = ManagedFlightRoute(scope, routes, row.RouteVersion);
                string? hash = row.DesignLink?.RouteSha256;
                bool valid = route is not null && (string.IsNullOrWhiteSpace(hash) ||
                    GeneratedArtifactIdentity.Hash(route.Path).Equals(hash, StringComparison.OrdinalIgnoreCase));
                return new ProcessingFlight(row.BatchId, row.BatchId + (row.DesignLink?.SortieId is { Length: > 0 } sortie ? " · " + sortie : ""),
                    route?.Id, hash, valid);
            }).ToArray();
        ProcessingFlight? chosen = requestedBatch == "*" ? null : string.IsNullOrWhiteSpace(requestedBatch)
            ? flights.Length == 1 ? flights[0] : null
            : flights.SingleOrDefault(row => row.Id == requestedBatch)
                ?? throw new InvalidDataException("请选择当前工区和作业日内的实飞批次。");
        if (chosen is not null)
            return new(date, chosen.VersionAvailable ? chosen.Route : null, chosen.Id, false,
                chosen.VersionAvailable ? "沿用实飞登记的设计版本及关联原始资料。"
                    : "实飞登记所用的设计版本缺失或已变化，请在外业核对原航线。", flights);
        if (flights.Length > 0)
        {
            if (flights.All(row => row.VersionAvailable) && flights.Select(row => row.Route).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
                return new(date, flights[0].Route, null, false, "当日架次使用同一设计，可按整个作业日核验。", flights);
            return new(date, null, null, true, "同日架次使用多个或未确认的设计版本，请选择实飞批次。", flights);
        }
        var saved = worker.ListFieldDailyProgress(scope.Root).FirstOrDefault(row => row.Date == date &&
            WorkareaIdentityResolver.Resolve(areas, row.Workarea).Workarea?.WorkareaId == scope.Area.WorkareaId);
        var recorded = saved is null ? null : ManagedFlightRoute(scope, routes, saved.RouteSource);
        if (recorded is not null)
        {
            var stored = _fieldProgress.ReadRouteProjectSnapshot(recorded.Path);
            if (stored?.Fingerprint == saved!.RouteFingerprint)
                return new(date, recorded.Id, null, false, "沿用该作业日已保存的进度设计。", flights);
        }
        return new(date, null, null, false, "请确认当日实飞使用的设计版本。", flights);
    }

    private static RouteEntry? ManagedFlightRoute(FieldScope scope, RouteEntry[] routes, string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        try
        {
            string path = Path.GetFullPath(Path.Combine(scope.Root, stored.Replace('/', Path.DirectorySeparatorChar)));
            return routes.FirstOrDefault(entry => SameProject(entry.Path, path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
    }

    private bool SameDatedDesign(FieldScope scope, string expectedId, SelectedFieldRoute requested)
    {
        var expected = RequireFieldRoute(scope, expectedId);
        if (expected.RelativePath == requested.RelativePath) return true;
        string name = Path.GetFileNameWithoutExtension(expected.Name) + "_测线身份";
        if (!Path.GetFileNameWithoutExtension(requested.Name).StartsWith(name, StringComparison.OrdinalIgnoreCase)) return false;
        return expected.Snapshot.Fingerprint == requested.Snapshot.Fingerprint &&
            expected.Snapshot.SurveyLines.Count == requested.Snapshot.SurveyLines.Count &&
            expected.Snapshot.SurveyLines.Zip(requested.Snapshot.SurveyLines)
                .All(pair => pair.First.TaskId == pair.Second.TaskId && pair.First.Start == pair.Second.Start &&
                    pair.First.End == pair.Second.End && pair.Second.SurveyTaskStableId.Length > 0);
    }

    private FlightBatchRecord RequireObservationFlight(FieldScope scope, string id, string day)
    {
        var areas = _workspaces.GetWorkareas(scope.Root);
        return Fieldwork().ListFlights(scope.Root).SingleOrDefault(row => row.BatchId == id && row.Date == day &&
            row.Status != "PLANNED" && OwnFlight(row, scope.Area, areas))
            ?? throw new TieWebConflictException("实飞批次已变化，请从外业台账重新选择。");
    }
}
