using System.Security.Cryptography;
using MagOps.Core.Domain;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

namespace MagOps.Desktop;

internal sealed record FieldClockEvaluation(FieldMagClockApplication Projection,
    IReadOnlyList<FieldClockCoverageChange> Selected, IReadOnlyList<FieldClockCoverageChange> Entire,
    Action Apply, Action<CancellationToken> Verify);

public sealed partial class MainForm
{
    private sealed record ClockBinding(string Path, FieldMagClockPolicy Policy);
    private sealed record ClockState(ClockBinding Binding, FieldMagFolderAnalysis Original,
        FieldMagFolderAnalysis Preview, FieldMagClockApplication Effective);
    private ClockState? _fieldClock;

    private ClockBinding ReadFieldClock()
    {
        if (string.IsNullOrEmpty(CurrentWorkareaId) || !IsProjectInitialized())
            return new("",FieldMagClockPolicy.Empty("preview","preview"));
        string project = _workspace.GetWorkspace(Root).ProjectId;
        string area = CurrentWorkareaId;
        string path = ProjectPaths.Json(Root,"gsm19t_clock_" + WorkareaSpatialService.Hash(area) + ".json");
        return new(path,FieldMagClockPolicy.Load(path,project,area));
    }

    private static bool SameBinding(ClockBinding a, ClockBinding b) =>
        string.Equals(a.Path,b.Path,StringComparison.OrdinalIgnoreCase) && a.Policy.Version==b.Policy.Version &&
        a.Policy.ProjectKey==b.Policy.ProjectKey && a.Policy.WorkareaKey==b.Policy.WorkareaKey;

    private void RequireCurrentFieldClock()
    {
        if (_fieldClock is { } existing && !SameBinding(existing.Binding,ReadFieldClock()))
            throw new InvalidOperationException("工区或 19T 时区决定已变化，请重新「扫描 / 核对」后再操作。");
    }

    // Spatial decisions concern UAV positions. Keep the identity on disk tied to the
    // original scan. Rebind in-memory screening to the effective base timeline for
    // downstream production, which must also change when a clock decision changes.
    private WorkareaScreeningInput? StoredSpatialScreening() =>
        _fieldClock is { } state && _fieldSpatialScreening is { } spatial &&
        spatial.SourceFingerprint == state.Effective.Analysis.Fingerprint
            ? spatial with { SourceFingerprint = state.Original.Fingerprint } : _fieldSpatialScreening;

    private static void CheckClockInputs(FieldMagFolderAnalysis scan,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var paths = FieldMagDataService.SourcePaths(scan.SourceDirectory);
        if (!paths.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(scan.Files.Select(f=>f.Path)))
            throw new InvalidDataException("外业目录内文件已变化。请重新扫描后核实时区。");
        foreach (var source in scan.Files.Where(f => f.GsmAcquisitionSessions.Count>0 || f.UavAcquisitionSession!=null))
        {
            token.ThrowIfCancellationRequested();
            using var file = File.OpenRead(source.Path);
            string digest = Convert.ToHexString(SHA256.HashDataAsync(file,token).AsTask().GetAwaiter().GetResult());
            if (!string.Equals(digest,source.SourceContentSha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{Path.GetFileName(source.Path)} 与扫描内容不符，请重新核对。");
        }
    }

    private void ShowFieldTimeReview()
    {
        if (_fieldMagDataAnalysis is not { } analysis || analysis.GsmAcquisitionSessions.Count == 0)
            throw new InvalidDataException("请先「扫描 / 核对」含 19T 原文件的目录。旧缓存需要重新核对后才能查看采集会话。");
        RequireCurrentFieldClock();
        var state = _fieldClock;
        using var dialog = new FieldTimeReviewDialog(state?.Preview ?? analysis,state?.Effective,
            state != null && state.Binding.Path.Length > 0 ? ManageFieldClock : null);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        RefreshFieldBaseStationContext();
        RefreshArtifactFreshnessStatus();
        AnalyzeProjectFieldTimeline(force:true, quietNoRoute:true);
        SetStatus("19T 时区决定已保存并重算。原先导出的成果保留，使用新时间轴前请复核分线并重新生成日变。");
    }

    private bool ManageFieldClock(Form owner,GsmAcquisitionSession selected)
    {
        RequireCurrentFieldClock();
        if (_fieldClock is not { } state || state.Binding.Path.Length==0 ||
            _fieldMagDataAnalysis is not { } screened || _fieldSpatialScreening is not { } spatial)
            throw new InvalidOperationException("请在已选工区重新扫描数据后确认时区。");
        var original=state.Original;
        var settings=state.Binding;
        var zone=_projectTimeZone;
        var dem=_demHeightOptions;
        var revision=_projectWorkareaContext.Current.Revision;
        var screening=spatial with { SourceFingerprint=original.Fingerprint };
        FieldClockEvaluation Prepare(FieldMagClockPolicy proposed,CancellationToken token)
        {
            CheckClockInputs(original,token);
            var prepared=PrepareFieldData(original,screening,dem,settings with { Policy=proposed },token);
            var projected=prepared.Clock.Effective;
            var oldBase=screened.BaseSamples;
            var newBase=prepared.Analysis.BaseSamples;
            if (!screened.UavSamples.SequenceEqual(prepared.Analysis.UavSamples))
                throw new InvalidDataException("待核的工区样点范围已变化。请先重扫并确认空间筛选。");
            var change=FieldMagCoverageService.CompareBaseTimelines(screened.UavSamples,oldBase,newBase,zone,token);
            var all=screened.UavSamples.Count==original.UavSamples.Count ? change :
                FieldMagCoverageService.CompareBaseTimelines(original.UavSamples,oldBase,newBase,zone,token);
            void Apply()
            {
                if (_processingReview?.HasUnsavedWorkspaceReview == true)
                    throw new InvalidOperationException("分线核验有未保存内容。请先保存分线复核后再变更时区。");
                if (!ReferenceEquals(state,_fieldClock) || !ReferenceEquals(spatial,_fieldSpatialScreening) ||
                    _projectWorkareaContext.Current.Revision!=revision || zone.Id!=_projectTimeZone.Id ||
                    dem!=_demHeightOptions || ResolveWorkareaScreeningInput(original).ContextFingerprint!=screening.ContextFingerprint)
                    throw new InvalidOperationException("工区、筛选或扫描已变化，请重新核对。");
                RequireCurrentFieldClock();
                var persisted=proposed.Save(settings.Path);
                CancelFieldCacheRestore();
                _fieldExportAnalysisDependencies=null;
                _fieldExportAnalysisContext="";
                _fieldDailyAnalysis=null;
                _fieldDailyProgressRecord=null;
                try
                {
                    ApplyFieldDataAnalysis(prepared with { Clock=prepared.Clock with
                        { Binding=settings with { Policy=persisted } } });
                }
                catch(Exception ex)
                {
                    ClearFieldDataResults();
                    throw new InvalidOperationException("时区已保存，刷新数据失败。请关闭窗口并重新扫描。"+ex.Message,ex);
                }
            }
            return new(projected,change,all,Apply,ct=>CheckClockInputs(original,ct));
        }
        using var choice=new FieldClockDecisionDialog(selected,settings.Policy,state.Effective,Prepare);
        return choice.ShowDialog(owner)==DialogResult.OK;
    }
}
