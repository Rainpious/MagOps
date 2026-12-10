using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed partial class TieWebSession
{
    private sealed record KmlFlightSettings(bool IncludeElevation, double AglM);
    private sealed record KmlExportProfile(bool IncludeElevation, double AglM, bool HasTerrain, string TerrainSource);

    private static string SettingsPath(State state) => ProjectPaths.Json(state.Root!, "workarea_kml_settings.json");

    private KmlFlightSettings? ReadKmlFlightSettings(State state)
    {
        if (state.Root is null || state.Area is null) return null;
        return new JsonStore().Read(SettingsPath(state), new Dictionary<string, KmlFlightSettings>())
            .GetValueOrDefault(state.Area.WorkareaId);
    }

    private KmlExportProfile DescribeKmlProfile(State state)
    {
        string? terrain = TryResolveTerrain(state);
        var preferences = ReadKmlFlightSettings(state);
        return new(preferences?.IncludeElevation ?? terrain is not null, preferences?.AglM ?? state.Snapshot.Project.KmzAglM,
            terrain is not null, TerrainLabel(terrain));
    }

    private string? TryResolveTerrain(State state)
    {
        try
        {
            string? path = ResolveTerrain(state);
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException) { return null; }
    }

    private static string TerrainLabel(string? terrain)
    {
        if (terrain is null) return "";
        if (!terrain.EndsWith(".terrain.json", StringComparison.OrdinalIgnoreCase)) return Path.GetFileName(terrain);
        return string.Join("、", TerrainLibraryService.ReadSelection(terrain).Tiles.Select(tile => tile.OriginalName));
    }

    private object CompleteKmlExport(State state, string id, string directory, IEnumerable<string> paths,
        bool elevation, double height, string? terrain)
    {
        var prior = ReadKmlFlightSettings(state);
        var preferences = new KmlFlightSettings(elevation, elevation ? height : prior?.AglM ?? state.Snapshot.Project.KmzAglM);
        var profile = new KmlExportProfile(elevation, preferences.AglM, terrain is not null || HasTerrain(state),
            TerrainLabel(terrain ?? TryResolveTerrain(state)));
        string[] files = paths.ToArray();
        new JsonStore().Write(Path.Combine(directory, "KML导出说明.json"), new
        {
            WorkareaId = state.Area?.WorkareaId,
            DesignSha256 = state.Snapshot.Revision,
            ExportRevision = state.Revision,
            HeightMode = elevation ? "absolute" : "no_elevation",
            AglM = elevation ? (double?)height : null,
            TerrainSource = elevation ? profile.TerrainSource : "",
            TerrainSha256 = terrain is null ? [] : terrain.EndsWith(".terrain.json", StringComparison.OrdinalIgnoreCase)
                ? TerrainLibraryService.ReadSelection(terrain).Tiles.Select(tile => tile.Sha256).ToArray()
                : new[] { GeneratedArtifactIdentity.Hash(terrain) },
            Sorties = files.Select(Path.GetFileNameWithoutExtension).ToArray()
        });
        if (state.Root is not null && state.Area is not null && preferences != prior)
        {
            var store = new JsonStore();
            string path = SettingsPath(state);
            var rows = store.Read(path, new Dictionary<string, KmlFlightSettings>());
            rows[state.Area.WorkareaId] = preferences;
            store.Write(path, rows);
        }
        return AddExport(id, directory, files, profile);
    }
}
