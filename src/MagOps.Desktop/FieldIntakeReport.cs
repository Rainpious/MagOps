using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed record FieldIntakeReport(int Uav, int Station, int Unknown, string Details)
{
    internal static FieldIntakeReport Create(FieldDataImportBatchResult imported, FieldMagFolderAnalysis scan, string sourceRoot)
    {
        var paths = StringComparer.OrdinalIgnoreCase;
        var known = scan.Files.Where(f => f.RecordCount > 0 &&
                f.SensorFamily is FieldMagSensorFamily.UavOpticalPump or FieldMagSensorFamily.Gsm19T)
            .ToLookup(f => f.Path, f => f.SensorFamily, paths);
        int uav = 0, station = 0, unknown = 0;
        var lines = new List<string>();
        foreach (var group in imported.Items.Where(x => !string.IsNullOrWhiteSpace(x.DestinationPath))
                     .GroupBy(x => x.DestinationPath, paths))
        {
            var sensors = known[group.Key];
            if (sensors.Contains(FieldMagSensorFamily.UavOpticalPump)) { uav++; continue; }
            if (sensors.Contains(FieldMagSensorFamily.Gsm19T)) { station++; continue; }
            lines.Add($"{++unknown}. {Path.GetFileName(group.First().SourcePath)}");
            foreach (var item in group.DistinctBy(x => x.SourcePath, paths))
            {
                string relative = Path.GetRelativePath(sourceRoot, item.SourcePath);
                lines.Add($"    {relative}" + (item.Duplicate ? "  （重复）" : ""));
            }
            lines.Add("");
        }
        return new(uav, station, unknown, string.Join(Environment.NewLine, lines));
    }
}
