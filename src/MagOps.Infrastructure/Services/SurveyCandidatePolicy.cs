using MagOps.Core.Domain;

namespace MagOps.Infrastructure.Services;

/// <summary>Shared default/batch suggestion boundary. Explicit human inclusions remain separate.</summary>
public static class SurveyCandidatePolicy
{
    public static bool CanSuggest(FlightLeg leg, SurveyLinePass? pass, bool axisOnlyDirection) => pass is not null &&
        leg.MotionKind.Length == 0 && (pass.ExecutionDirection != "REVERSE" || axisOnlyDirection) &&
        leg.RouteRole is not ("TRANSIT" or "CONNECTOR") && leg.TransitEvidence.Count == 0 &&
        !leg.ReviewReason.Contains("REVIEW", StringComparison.Ordinal);

    // Strong reverse traversals can be split by real gaps. Require a single
    // source and mission, no competing forward traversal, and no repeated pass.
    public static HashSet<string> ReverseWork(SurveyExecutionResult execution)
    {
        var legs=execution.Legs.ToDictionary(l=>l.FlightLegId);
        var selected=new HashSet<string>();
        foreach(var group in execution.Passes.GroupBy(p=>p.SurveyTaskStableId))
        {
            if(group.Any(p=>p.IsQualityRepeat || (p.ExecutionDirection!="REVERSE" && p.PlannedCoverage>=.1)))continue;
            var parts=group.Where(p=>p.ExecutionDirection=="REVERSE" && p.P95CrossTrackM<=5 &&
                p.AlongTrackMonotonicity>=.9 && p.PlannedCoverage>=.02 &&
                CanSuggest(legs[p.FlightLegId],p,true)).ToArray();
            if(parts.Length==0 || parts.Select(p=>p.MissionExecutionId).Distinct().Count()!=1 ||
                parts.SelectMany(p=>p.SourceFiles).Distinct().Count()!=1)continue;
            double coverage=SurveyCoverage.Union(parts.SelectMany(p=>p.Coverage)).Sum(c=>c.End-c.Start);
            if(coverage<.8 || parts.Sum(p=>p.PlannedCoverage)>coverage+.05)continue;
            selected.UnionWith(parts.Select(p=>p.FlightLegId));
        }
        return selected;
    }

    public static IReadOnlyList<string> SuggestedLegIds(AuditProductionResult audit)
    {
        var passes = audit.Execution.Passes.ToDictionary(p => p.FlightLegId);
        var reverse= (audit.EffectiveTasks ?? []).Any(t=>t.GeometryOrigin is "ACTUAL_TRACK" or "IMPORTED_REFERENCE") ? new HashSet<string>() : ReverseWork(audit.Execution);
        var reverseTasks=passes.Values.Where(p=>reverse.Contains(p.FlightLegId)).Select(p=>p.SurveyTaskStableId).ToHashSet();
        var actualIds = (audit.EffectiveTasks ?? []).Where(t => t.GeometryOrigin == "ACTUAL_TRACK")
            .Select(t => t.SurveyTaskStableId).ToHashSet();
        return audit.Execution.Legs.Where(l =>
        {
            passes.TryGetValue(l.FlightLegId, out var pass);
            if(pass is not null && reverseTasks.Contains(pass.SurveyTaskStableId))return reverse.Contains(l.FlightLegId);
            return CanSuggest(l, pass, pass is not null && actualIds.Contains(pass.SurveyTaskStableId));
        }).Select(l => l.FlightLegId).ToArray();
    }
}
