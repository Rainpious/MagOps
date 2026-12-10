using MagOps.Reporting;

namespace MagOps.Desktop;

internal interface IReportWorkspaceState
{
    bool HasChanges { get; }
    ReportInputs ReadInputs();
    void LoadInputs(ReportInputs inputs, string context, bool changed = false);
    void MarkSaved();
    void ShowChecks(string text);
    void ShowFreshness(string text);
    void AddDesignTasks(IEnumerable<ReportSurveyTask> tasks);
}
