using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;
using MagOps.Reporting;

internal sealed record WebOffsetInput(string Context, string Csv, string DesignZip, int? Epsg = null, string? ConfirmationId = null);

internal sealed partial class WebWorkspaceSession
{
    public OffsetImportPreview InspectOffset(WebOffsetInput input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            return new QualityOffsetImport().Inspect(QualitySourcePath(scope, input.Csv, "实飞表"), QualitySourcePath(scope, input.DesignZip, "设计航线包"), input.Epsg);
        }
    }

    public OffsetImportExport RunOffset(WebOffsetInput input)
    {
        lock (_gate)
        {
            var scope = FieldRegion(input.Context);
            if (input.Epsg is not { } epsg) throw new InvalidDataException("请先确认实飞坐标系。");
            using var guard = WorkspaceFileLock.AcquireForRoot(scope.Root);
            string output = ResolveArchivePath(scope.Root, Path.Combine(ProcessingDirectory(scope), "偏航距"));
            var result = new QualityOffsetImport().Run(QualitySourcePath(scope, input.Csv, "实飞表"), QualitySourcePath(scope, input.DesignZip, "设计航线包"),
                epsg, input.ConfirmationId ?? "", output);
            return result with
            {
                Directory = Path.GetRelativePath(scope.Root, result.Directory),
                InputEvidence = Path.GetRelativePath(scope.Root, result.InputEvidence)
            };
        }
    }

    private static string QualitySourcePath(FieldScope scope, string input, string role)
    {
        if (string.IsNullOrWhiteSpace(input)) throw new InvalidDataException($"请选择当前工区的{role}。");
        string path = ResolveArchivePath(scope.Root, input);
        if (!RouteProjectLocation.ContainsFile(Path.Combine(scope.Root, scope.Area.Path), path))
            throw new InvalidDataException($"请选择当前工区内的{role}。");
        return path;
    }
}
