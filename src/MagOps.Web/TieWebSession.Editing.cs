using MagOps.Core.Routes;
using MagOps.Core.SurveyPlanning;
using MagOps.Infrastructure.Services;
using MagOps.Infrastructure.Storage;

internal sealed record TieDraftTarget(string Revision, string? Draft);
internal sealed record TieGeometrySettings(double Bearing, double Spacing, double Before, double After, string Standard, string? Note);
internal sealed record TieCutsRequest(TieDraftTarget Target, string LineId, double[] Fractions);
internal sealed record TiePairingRequest(string LineId, string? FirstMotherId, bool? FirstLegReverse);
internal sealed record TieFlightSettingsRequest(TieDraftTarget Target, TieFlightBudget? Budget, TiePairingRequest? Pairing);
internal sealed record TieLineEditRequest(TieDraftTarget Target, string Operation, string? LineId, string? Name,
    SurveyBoundaryPoint? Point, double? SignedGap, TieGeometrySettings? Settings);
internal sealed record TieReferenceExportRequest(TieDraftTarget Target);

internal sealed partial class TieWebSession
{
    public object EditCuts(TieCutsRequest request) => Edit(request.Target, (context, lines) =>
    {
        var line = RequireLine(context, lines, request.LineId);
        var design = line.Design!;
        double length = new SurveyLineSegment(design.Approach.Start, design.Departure.End).Length;
        ArgumentNullException.ThrowIfNull(request.Fractions);
        var fractions = request.Fractions.Order().ToArray();
        double previous = 0;
        foreach (double cut in fractions.Append(1))
        {
            if (!double.IsFinite(cut) || (cut - previous) * length < RouteExecutionSegmentPlanner.MinimumSegmentLengthM - 1e-8)
                throw new InvalidDataException("切点距端点和相邻切点至少 1 m。");
            previous = cut;
        }
        lines[lines.IndexOf(line)] = line with { Design = design with { CutFractions = fractions } };
        return lines;
    });

    public object EditFlightSettings(TieFlightSettingsRequest request) => Edit(request.Target, (context, lines) =>
    {
        if (request.Budget is { } budget)
        {
            _ = budget.Limit(context.MaxSortieM);
            lines = lines.Select(line => line.Design is { } design && design.Version == context.Version
                ? line with { Design = design with { FlightBudget = budget } } : line).ToList();
        }
        if (request.Pairing is { } pairing)
        {
            var pair = RequirePair(context, lines, pairing.LineId);
            if (pairing.FirstMotherId is not null && !pair.Any(line => line.Id == pairing.FirstMotherId))
                throw new InvalidDataException("先飞母线须属于当前线组。");
            if (pairing.FirstMotherId is null && pairing.FirstLegReverse is not null)
                throw new InvalidDataException("指定连接端时须选择先飞母线。");
            foreach (var member in pair)
            {
                var design = member.Design!;
                lines[lines.IndexOf(member)] = member with
                {
                    Design = design with { Layout = design.Layout! with
                    {
                        FirstMotherId = pairing.FirstMotherId, FirstLegReverse = pairing.FirstLegReverse
                    }}
                };
            }
        }
        return lines;
    });

    public object EditLine(TieLineEditRequest request) => Edit(request.Target, (context, lines) =>
    {
        switch (request.Operation)
        {
            case "move-pair":
                var anchor = RequireLine(context, lines, request.LineId);
                _ = RequirePair(context, lines, request.LineId);
                return context.PositionPair(lines, anchor, request.Point ?? anchor.Design!.Approach.End,
                    request.SignedGap ?? throw new ArgumentException("请填写有方向的组内距。"));
            case "remove":
                var line = RequireLine(context, lines, request.LineId);
                var pair = context.PairMembers(lines, line);
                return lines.Except(pair.Length == 2 ? pair : [line]).ToList();
            case "control":
                var settings = ValidateSettings(request.Settings);
                var control = context.RegisterControl(request.LineId ?? "", settings.Spacing);
                AddLine(lines, control with
                {
                    Design = control.Design! with { Standard = settings.Standard, DesignNote = settings.Note?.Trim() ?? "" }
                });
                return lines;
            case "draw":
                var parameters = ValidateSettings(request.Settings);
                RouteCheckLine? existing = request.LineId is null ? null : RequireLine(context, lines, request.LineId);
                if (existing is not null && (existing.Design?.ExistingControlLineId is not null ||
                    context.PairMembers(lines, existing).Length == 2))
                    throw new InvalidDataException("成组切割线可用整组定位，控制线可移除后重新登记。");
                var drawn = context.Draw(request.Name ?? "", request.Point ?? throw new ArgumentException("请指定通过点。"),
                    parameters.Bearing, parameters.Spacing, parameters.Before, parameters.After, existing?.Id);
                var previous = existing?.Design;
                AddLine(lines, drawn with { Design = drawn.Design! with
                {
                    Layout = previous?.Layout is { } layout ? layout with { Edited = true } : null,
                    CutFractions = previous?.CutFractions ?? [],
                    FlightBudget = previous?.FlightBudget ?? new(),
                    Standard = parameters.Standard,
                    DesignNote = parameters.Note?.Trim() ?? ""
                }}, existing);
                return lines;
            default:
                throw new ArgumentException("请选择有效的切割线编辑操作。");
        }
    });

    public object ExportReference(TieReferenceExportRequest request)
    {
        lock (_gate)
        {
            var (state, lines) = EditSource(request.Target);
            if (!lines.Any(line => line.Design?.Version == state.Context.Version))
                throw new InvalidDataException("请先生成当前工区的切割线。");
            string id = Guid.NewGuid().ToString("N");
            string directory = Path.Combine(state.OutputPath, $"检查线_{DateTime.Now:yyyyMMdd_HHmmss}_{id[..8]}");
            GeneratedArtifactContext? identity = state.Root is not null && state.Area is not null
                ? new(_workspace.GetWorkspaceReadOnly(state.Root).ProjectId, state.Area.WorkareaId) : null;
            var sources = new[] { state.Context.BoundaryPath, state.Snapshot.Project.CsvPath }.Where(File.Exists).ToArray();
            AtomicDirectoryBundle.Execute(directory, staging =>
            {
                TieLineExport.Write(staging, state.Context, lines, request.Target.Draft is null ? "已保存设计" : "草稿");
                string fingerprint = GeneratedArtifactIdentity.Hash(Path.Combine(staging, TieLineExport.Files[0]));
                foreach (string file in TieLineExport.Files)
                    GeneratedArtifactIdentity.Write(Path.Combine(staging, file), "design", "check_line_design", fingerprint,
                        sources, qualityStatus: "REQUIRES_REVIEW", context: identity);
                return true;
            }, (staging, _) =>
            {
                if (TieLineExport.Files.Any(file => new FileInfo(Path.Combine(staging, file)).Length == 0))
                    throw new InvalidDataException("检查线参考资料生成不完整。");
            });
            var files = TieLineExport.Files.Select(file => Path.Combine(directory, file)).ToArray();
            if (identity is not null)
                foreach (string file in files) _artifacts.RegisterGeneratedFile(state.Root!, file, "check_line_design");
            return AddExport(id, directory, files);
        }
    }

    private object Edit(TieDraftTarget target, Func<TieLineWorkspace,List<RouteCheckLine>,List<RouteCheckLine>> change)
    {
        lock (_gate)
        {
            var (state, lines) = EditSource(target);
            return StoreDraft(state, change(state.Context, [.. lines]), target.Draft);
        }
    }

    private (State State, List<RouteCheckLine> Lines) EditSource(TieDraftTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Revision);
        var state = Open(target.Revision);
        if (target.Draft is null) return (state, state.Lines);
        if (!_drafts.TryGetValue(target.Draft, out var draft) || draft.Revision != state.Revision)
            throw new TieWebConflictException("当前预览已失效，请重新读取工程。");
        return (state, draft.Lines);
    }

    private object StoreDraft(State state, List<RouteCheckLine> lines, string? previous = null, int? groups = null, double? interval = null)
    {
        RouteCheckLines.Validate(lines);
        string id = Guid.NewGuid().ToString("N");
        var view = Describe(state, lines, id, groups, interval);
        if (previous is not null) _drafts.Remove(previous);
        if (_drafts.Count >= 24) _drafts.Remove(_drafts.Keys.First());
        _drafts.Add(id, new(state.Revision, lines));
        return view;
    }

    private static RouteCheckLine RequireLine(TieLineWorkspace context, List<RouteCheckLine> lines, string? id) =>
        lines.FirstOrDefault(line => line.Id == id && line.Design?.Version == context.Version)
            ?? throw new InvalidDataException("请选择当前工区的切割线。");

    private static RouteCheckLine[] RequirePair(TieLineWorkspace context, List<RouteCheckLine> lines, string? id)
    {
        var pair = context.PairMembers(lines, RequireLine(context, lines, id));
        if (pair.Length != 2) throw new InvalidDataException("当前切割线没有有效的配对母线。");
        return pair;
    }

    private static void AddLine(List<RouteCheckLine> lines, RouteCheckLine line, RouteCheckLine? existing = null)
    {
        if (string.IsNullOrWhiteSpace(line.Name) || lines.Any(item => item != existing && item.Name == line.Name))
            throw new InvalidDataException("请输入唯一线号。");
        if (line.Design!.Crossings.Length == 0)
            throw new InvalidDataException("切割线必须与工区内的正式测线交会。");
        if (existing is null) lines.Add(line);
        else lines[lines.IndexOf(existing)] = line;
    }

    private static TieGeometrySettings ValidateSettings(TieGeometrySettings? value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrWhiteSpace(value.Standard) || value.Standard.Length > 160)
            throw new ArgumentException("请核对布设依据。");
        if (!double.IsFinite(value.Bearing) || value.Bearing is < 0 or > 360 ||
            !double.IsFinite(value.Spacing) || value.Spacing <= 0 ||
            !double.IsFinite(value.Before) || value.Before < 0 || !double.IsFinite(value.After) || value.After < 0)
            throw new ArgumentException("请核对方位、主线距和两端外延。");
        return value;
    }
}
