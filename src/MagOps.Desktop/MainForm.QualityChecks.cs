namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private QualityCheckWorkspaceControl? trialWorkspace;
    private string? TrialFolder()
    {
        var c = _projectWorkareaContext.Current;
        return c.HasProject && c.HasWorkarea
            ? MagOps.Reporting.StaticBatch.Folder(c.ProjectRoot,c.WorkareaRelativePath) : null;
    }
    private void BuildQualityCheckTab()
    {
        var page = new TabPage { Padding = Padding.Empty };
        RegisterFeaturePage(FeatureIds.QualityChecks, page, activated: () =>
        {
            if (page.Controls.Count > 0)
                return;

            var workspace = trialWorkspace = new QualityCheckWorkspaceControl(TrialFolder)
            {
                ResolveNativeOwner = () => NativeOwner,
                ResolveFlightHeightDefaults = ResolveFlightHeightInputs
            };
            workspace.ResolveOffsetReview = () => ProcessingReviewIsCurrent() && _processingReview is { IsDisposed: false } review
                ? review.CaptureOffsetReferences() : null;
            _projectWorkareaContext.Changed += (_,_) => workspace.TrialContextChanged();
            page.Controls.Add(workspace);
        });
    }

    private FlightHeightDefaults ResolveFlightHeightInputs()
    {
        var area = _projectWorkareaContext.Current;
        if (!area.HasWorkarea || !area.HasProject) return new("", "", "");
        string csv = "", dem = "";
        try { csv = FindOasisProcessingFile(area, "", CancellationToken.None); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { SetStatus("未找到可带入的实飞 CSV：" + ex.Message); }
        try
        {
            dem = new MagOps.Infrastructure.Services.WorkareaTerrainService()
                .Resolve(area.ProjectRoot, area.WorkareaRelativePath, out _) ?? "";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { SetStatus("工区 DEM 需要重新选择：" + ex.Message); }
        return new(csv, dem, Path.Combine(area.ProjectRoot, area.WorkareaRelativePath));
    }
}
