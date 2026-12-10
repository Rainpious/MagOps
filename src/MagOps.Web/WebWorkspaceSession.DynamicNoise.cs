using MagOps.Infrastructure.Storage;
using MagOps.Reporting;

internal sealed record WebDynamicNoiseInput(string Context, string Csv, string? MagneticColumn = null,
    string? LineColumn = null, bool ConfirmNt = false, int? Epsg = null, double? GradientLimitNtKm = null);

internal sealed partial class WebWorkspaceSession
{
    public DynamicNoiseImportExport RunDynamicNoise(WebDynamicNoiseInput input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            string output = ResolveArchivePath(scope.Root, Path.Combine(ProcessingDirectory(scope), "动态噪声"));
            var result = new QualityDynamicNoiseImport().Run(QualitySourcePath(scope, input.Csv, "实飞表"), output,
                new(input.MagneticColumn, input.LineColumn, input.ConfirmNt, input.Epsg, input.GradientLimitNtKm));
            return result with
            {
                Directory = Path.GetRelativePath(scope.Root, result.Directory),
                SourcePath = Path.GetRelativePath(scope.Root, result.SourcePath)
            };
        }
    }
}
