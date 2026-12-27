using System.Text;
using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    private CleaningPoint[] _sourcePoints = [];
    private string? _shownKey;
    private CancellationTokenSource? _previewOperation;

    private void CancelOperation()
    {
        if (_operation is null) return;
        _operation.Cancel();
        _buttons["cancel"].Enabled = false;
        Say("正在取消…  等待当前操作安全结束。");
    }

    private async Task<bool> Work(string text, Func<IProgress<string>, CancellationToken, Task> work)
    {
        if (Busy || IsDisposed) return false;
        _previewOperation?.Cancel();
        using var pending = new CancellationTokenSource();
        _operation = pending;
        var progress = new Progress<string>(s =>
        {
            if (ReferenceEquals(_operation, pending) && !pending.IsCancellationRequested && !IsDisposed) Say(s);
        });
        Availability();
        Arrange();
        Say(text);
        try
        {
            await work(progress, pending.Token);
            return true;
        }
        catch (OperationCanceledException) { Say("操作已取消。此前生成的批次仍可从历史记录中查看。"); }
        catch (Exception ex) { Say(ex.Message, true); }
        finally
        {
            _operation = null;
            if (!IsDisposed)
            {
                Availability();
                Arrange();
            }
        }
        return false;
    }

    private async Task Execute(ProcessingRunMode mode, bool targetOnly = false)
    {
        if (Busy || _pending || !_projectionConfirmed || _draft is null) return;
        var plan = Plan.Clone();
        var options = Current.Options;
        string? target = targetOnly || mode is ProcessingRunMode.Through or ProcessingRunMode.Single ? Selected.Id : null;
        bool export = mode == ProcessingRunMode.Export;
        if (export && MessageBox.Show(this,
            $"将运行「{plan.Name}」并生成待复核的图件与 KMZ。\n\n{_output}\n\n请复核图件后再采用。原始测点和已采用的图件将保留。",
            "导出图件", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
        ProcessingRun? complete = null;
        bool ok = await Work(export ? "正在生成图件…" : "正在准备处理步骤…", async (progress, token) =>
        {
            var run = await Task.Run(() => Session.Run(plan, options, mode, target,
                OasisMapImage.Export, progress, token), token);
            complete = run;
            Current.Accept(run);
            if (target is null && run.Artifacts.Count > 0)
            {
                int last = Plan.Steps.FindLastIndex(s => run.Artifacts.ContainsKey(s.Id));
                if (last >= 0) Current.Index = last;
            }
            RefreshAll();
            await ShowCurrent(token);
            int reused = run.Artifacts.Values.Count(a => a.Reused);
            int warnings = run.Artifacts.Values.Sum(a => a.Warnings.Length);
            Say(export ? "已生成待复核的图件。请在「导出」中检查并采用本批次。"
                : $"本批次 {run.Artifacts.Count} 步，复用 {reused} 步，{warnings} 条提示。点击「质量统计」核对当前步骤。");
        });
        if (ok && Visible && !IsDisposed && complete?.MapsDirectory is { } folder) ViewMaps(folder);
    }

    private void StyleTabs()
    {
        for (int i = 0; i < Tabs.Length; i++)
        {
            var b = _buttons["tab" + i];
            b.AccessibleDescription = i == _tab ? "当前视图" : "切换预览";
            if (!SystemInformation.HighContrast)
                b.ForeColor = !b.Enabled ? UiTheme.Disabled : i == _tab ? UiTheme.Accent : UiTheme.TextSecondary;
            b.Invalidate();
        }
    }

    private void Tab(int value)
    {
        _tab = value;
        _statistics.Visible = value == 4;
        _canvas.Visible = value != 4;
        if (value == 4) _position.Text = "可选择并复制统计文字";
        else _position.Text = "滚轮缩放，拖动平移  ·  GN 格网北";
        Availability();
    }

    private async Task Display(int tab)
    {
        if (Busy || _draft is null) return;
        _previewOperation?.Cancel();
        if (tab == 0)
        {
            using var pending = new CancellationTokenSource();
            _previewOperation = pending;
            try { await ShowCurrent(pending.Token); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!pending.IsCancellationRequested && !IsDisposed) Say(ex.Message, true);
            }
            finally { if (_previewOperation == pending) _previewOperation = null; }
            return;
        }
        if (tab == 4)
        {
            _statistics.Text = QualityText();
            Tab(4);
            return;
        }
        try { await Compare(tab); }
        catch (Exception ex) { Say(ex.Message, true); }
    }

    private async Task ShowCurrent(CancellationToken token)
    {
        var artifact = Result;
        bool upstream = false;
        if (artifact is null && Node.SourceId is { } sourceId &&
            Current.Results.TryGetValue(sourceId, out var source) && !source.IsGrid)
        {
            artifact = source;
            upstream = true;
        }
        var session = Session;
        var options = Current.Options;
        string key = (upstream ? "parent-" : "") + (artifact?.Key ?? "source-" + session.Source.Sha256);
        if (artifact is { IsGrid: true } && options.ShowContours) key += "-contours";
        string caption = artifact is null ? $"原始测点  ·  {session.Source.Field}   /   尚未生成本步结果"
            : upstream ? $"上游测点  ·  {artifact.Label} / {artifact.Channel}   ·   本步待运行"
            : $"{artifact.Label}  ·  {artifact.Channel}";
        if (artifact is not null && Trace(Current, artifact).Summary is { Length: > 0 } treatment)
            caption += "\n" + treatment;
        Tab(0);
        if (_shownKey == key && _canvas.HasImage) return;
        var points = _sourcePoints;
        _shownKey = null;
        _canvas.Present(null, "正在读取测值…");
        Availability();
        var frame = await Task.Run(() =>
        {
            if (artifact is { IsGrid: true })
            {
                var view = session.Preview(artifact, options, null, token);
                return GridFrame(view, caption, token, options.ShowContours);
            }
            var samples = artifact is null ? points : session.ReadSamples(artifact, token);
            return ProcessingFrame.FromPoints(samples, caption, artifact?.Unit ?? "nT", token);
        }, token);
        if (token.IsCancellationRequested || IsDisposed) { frame.Dispose(); return; }
        _canvas.Present(frame);
        _shownKey = key;
        Availability();
    }

    private static ProcessingFrame GridFrame(ProcessingPreviewData view, string caption, CancellationToken token, bool contours)
    {
        var grid = view.Grid;
        string note = $"{(view.Artifact.IsGrid ? "计算网格" : "临时网格")}  ·  {grid.Width:N0} × {grid.Height:N0}  ·  格距 {grid.Cell:G6} m";
        return ProcessingFrame.FromGrids([grid], [caption], view.Artifact.Unit, note, token, contours: contours);
    }

    private async Task PreviewSingle()
    {
        if (Busy || Result is not { IsGrid: false } result) return;
        await Work("正在生成临时网格…", async (progress, token) =>
        {
            string summary = Trace(Current, result).Summary;
            var frame = await Task.Run(() => GridFrame(Session.Preview(result, Current.Options, progress, token),
                "临时网格  ·  " + result.Label + (summary.Length > 0 ? "\n" + summary : ""), token, Current.Options.ShowContours), token);
            if (token.IsCancellationRequested) { frame.Dispose(); token.ThrowIfCancellationRequested(); }
            _shownKey = null;
            _canvas.Present(frame);
            Tab(0);
            Say("临时网格只供审阅。点击「当前结果」返回测点。");
        });
    }

    private static string? TripletSummary(ProcessingStep step, ProcessingArtifact? result)
    {
        if (result==null || (step.Tool!="level" &&
            (step.Tool!="heading" || step.Parameters.GetValueOrDefault("method")=="同轨反向复测"))) return null;
        var s=result.Statistics;
        if (!s.ContainsKey("三线高差口径"))
            return "历史批次未记录左右高差与跨日支撑，不能按零处理。按原参数「执行至此」可生成新统计。";
        string Value(string key)=>s.TryGetValue(key,out var value)?value:"待核";
        return $"三线高差限值 {Value("三线高差限制 (m)")} m 用于中线与横向插值高程。逐侧差另列，未按逐侧差剔除。\r\n"+
            $"至少一侧大于限值    {Value("三线至少一侧高差大于限值 / 双侧可核点")}    两侧均大于限值    {Value("三线两侧高差均大于限值 / 双侧可核点")}\r\n"+
            $"跨源测日    {Value("三线跨日 / 三线日期可核点")}    含留出及未入选的对照点，各分母只计可核点。";
    }

    private string QualityText()
    {
        var report = new StringBuilder();
        void Line(string s = "") => report.AppendLine(s);
        Line(Plan.Name);
        Line(StepLabel(Current.Index));
        if (TripletSummary(Selected,Result) is { } summary) Line(summary);
        if (IsSeamPoint(Result)) Line("下方「作用范围」可按测线、测段、原行区分本步和历史留出，查看实际改值。「接缝复核」可比较两段。");
        else if (Result is { IsGrid: true } or { ReviewOnly: true }) Line("接缝复核请先选网格化前的测点步骤。");
        Line();
        if (Node.Error.Length > 0) Line($"请调整    {Node.Error}");
        if (Node.Warning.Length > 0) Line($"请留意    {Node.Warning}");
        bool profiles = Selected.Tool is "grid" or "hanning" or "area" or "clip";
        if (profiles)
        {
            Line(ProtectedReview(Result));
            Line();
        }
        if (Result is { } a)
        {
            Line($"{a.Channel}    {a.Unit}    ·    {(a.IsGrid ? "网格" : "测点")}");
            Line(a.Reused ? "复用已校验的缓存成果" : "本步已生成");
            Line("实际处理    " + Trace(Current, a).Description);
            if (Current.Origins.TryGetValue(a.StepId, out var origin))
                Line($"成果批次    {origin.Created:yyyy-MM-dd HH:mm:ss}    {origin.Directory}");
            Line();
            foreach (string warning in a.Warnings) Line("请复核    " + warning);
            foreach (var kv in a.Statistics)
                if (!profiles || !a.Statistics.ContainsKey(SegmentCounts) || !ProfileMeasures.Contains(kv.Key))
                    Line($"{kv.Key}    {kv.Value}");
            Line();
            Line($"成果    {a.Directory}");
        }
        else Line("尚未生成本步结果。下方列出输入和参数，不包含估计指标。");
        Line();
        Line("已应用参数");
        if (Node.SourceId is not null) Line($"输入    {StepLabel(IndexOf(Node.SourceId))}");
        foreach (var parameter in ProcessingCatalog.Get(Selected.Tool).Parameters)
            Line($"{parameter.Label}    {Selected.Parameters.GetValueOrDefault(parameter.Key, parameter.Default)}");
        Line();
        Line("源表与投影");
        Line(Session.Source.Csv);
        Line(Session.Source.Projection.Summary);
        Line($"测点 {Session.Source.PointCount:N0}    源测段 {Session.Source.LineCount:N0}（按连续标识划分，同名测线可有多段）");
        foreach (var warning in Session.Source.Warnings) Line("请复核    " + warning);
        if (Current.Batch is { } run)
        {
            Line();
            Line($"最近批次    {run.Created:yyyy-MM-dd HH:mm:ss}");
            Line(run.Directory);
            foreach (var a2 in run.Artifacts.Values)
                foreach (var warning in a2.Warnings) Line($"{a2.Label}    {warning}");
        }
        return report.ToString();
    }

    private async Task Compare(int tab)
    {
        int count = tab == 3 ? 4 : 2;
        var choices = _drafts.Where(d => d.Results.Count > 0).SelectMany(d =>
        {
            var nodes = Session.Validate(d.Plan);
            var before = nodes.Where((n, i) => d.Plan.Steps[i].Enabled && d.Plan.Steps[i].Tool is "grid" or "microlevel")
                .Select(n => n.SourceId).OfType<string>().ToHashSet();
            return d.Plan.Steps.Select((s, i) => d.Results.TryGetValue(s.Id, out var a)
                ? new Candidate(d, a, i, before.Contains(s.Id) && s.Tool != "microlevel") : null);
        }).OfType<Candidate>().ToArray();
        Candidate[]? defaults = null;
        if (count == 4)
        {
            bool SelectedStage(Candidate c) => c.Draft == Current && c.Artifact.StepId == Selected.Id;
            bool InGroup(Candidate c) => Current.TrialGroup is not null && c.Draft.TrialGroup == Current.TrialGroup;
            defaults = choices.GroupBy(c => (Stage: c.PreGrid ? "pre-grid" : c.Artifact.Tool, c.Artifact.Unit))
                .OrderByDescending(g => g.Key.Stage != "import" && g.Any(SelectedStage))
                .ThenByDescending(g => g.First().Artifact.IsGrid)
                .ThenByDescending(g => g.Key.Stage == "pre-grid")
                .Select(g => g.OrderByDescending(InGroup).ThenByDescending(c => c.Draft == Current)
                    .ThenByDescending(c => c.Artifact.StepId == Selected.Id)
                    .ThenByDescending(c => c.Artifact.Statistics.GetValueOrDefault("累计上延 m") ==
                        Result?.Statistics.GetValueOrDefault("累计上延 m"))
                    .DistinctBy(c => c.Draft).Take(4).OrderBy(c => _drafts.IndexOf(c.Draft)).ToArray())
                .FirstOrDefault(group => group.Length == 4);
            if (defaults is null)
            {
                await NewTrials();
                return;
            }
        }
        if (choices.Length < count)
        {
            Say($"请先生成至少 {count} 份结果。可从「历史」载入已有批次。", true);
            return;
        }
        using var dialog = Popup(Tabs[tab], U(770), U(count == 4 ? 435 : 332));
        dialog.Name = "processing.compare";
        dialog.BackColor = UiTheme.Surface;
        var body = new TableLayoutPanel { ColumnCount = 2, RowCount = count + 3 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        string instruction = tab switch
        {
            2 => "差值为后减前。仅显示同一投影、格距及对齐网格的共同有效区。",
            3 => "对比四个方案同一阶段的已有结果。使用统一色标和视野，测点直接显示散点。",
            _ => "选择处理前和处理后的结果。两图使用相同色标并联动缩放。"
        };
        var explain = DialogNote(instruction);
        body.Controls.Add(explain, 0, 0);
        body.SetColumnSpan(explain, 2);
        var selectors = new List<ComboBox>();
        for (int i = 0; i < count; i++)
        {
            string label = count == 4 ? $"图 {i + 1}" : i == 0 ? "处理前" : "处理后";
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Top, AccessibleName = label, Name = "processing.compare." + i };
            box.Items.AddRange(choices);
            var suggested = count == 4
                ? defaults![i]
                : choices.FirstOrDefault(c => c.Draft == Current && c.Artifact.StepId == (i == 0 ? Node.SourceId : Selected.Id));
            box.SelectedItem = suggested ?? choices[i];
            body.Controls.Add(DialogNote(label), 0, i + 1);
            body.Controls.Add(box, 1, i + 1);
            selectors.Add(box);
        }
        var note = DialogNote("");
        void Describe()
        {
            var selection = selectors.Select(b => b.SelectedItem).OfType<Candidate>().ToArray();
            var shared = selection[0].Actual.Context.Where(s => selection.All(c => c.Actual.Context.Contains(s))).ToArray();
            var lines = new List<string>();
            if (shared.Length > 0) lines.Add("共同条件    " + string.Join("  ·  ", shared));
            var groups = selection.Select((c, i) => (Position: i + 1, Description: string.Join("  ·  ",
                c.Actual.Actions.Concat(c.Actual.Context.Except(shared))))).GroupBy(p => p.Description);
            foreach (var row in groups.Where(row => row.Key.Length > 0))
                lines.Add($"图 {string.Join("、", row.Select(r => r.Position))}    {row.Key}");
            bool repeated = selection.DistinctBy(c => c.Artifact.Key).Count() < selection.Length;
            string hint = repeated ? "有相同的计算成果，请核对方案与处理阶段。\n" : "";
            if (count == 2 && selection.Any(c => !c.Artifact.IsGrid)) hint += "测点结果将调用 Oasis 临时网格化，保留原测点。\n";
            note.Text = hint + string.Join("\n", lines);
        }
        foreach (var box in selectors) box.SelectedIndexChanged += (_, _) => Describe();
        Describe();
        body.Controls.Add(note, 0, count + 1);
        body.SetColumnSpan(note, 2);
        if (count == 4)
        {
            var fresh = UiComponents.Button("从当前基准新建四份…", (_, _) => dialog.DialogResult = DialogResult.Retry);
            fresh.Name = "processing.fromBaseline";
            body.Controls.Add(fresh, 0, count + 2);
            body.SetColumnSpan(fresh, 2);
        }
        DialogActions(dialog, ScrollDialog(body, explain, note), "开始对比");
        var decision = dialog.ShowDialog(this);
        if (decision == DialogResult.Retry) { await NewTrials(); return; }
        if (decision != DialogResult.OK) return;
        var picks = selectors.Select(b => (Candidate)b.SelectedItem!).ToArray();
        if (picks.Distinct().Count() < count) { Say("不能重复选择同一份成果。", true); return; }
        if (count == 4 && (picks.DistinctBy(p => p.Draft).Count() != 4 ||
            !picks.All(p => p.PreGrid) && picks.Any(p => p.Artifact.Tool != picks[0].Artifact.Tool)))
        { Say("请在四个不同方案中选择同一处理阶段。", true); return; }
        await ShowComparison(tab, picks);
    }

    private async Task ShowComparison(int tab, Candidate[] picks)
    {
        if (picks.Any(p => p.Artifact.Unit != picks[0].Artifact.Unit)) { Say("量纲不同，无法对比。", true); return; }
        if (!_projectionConfirmed && picks.Any(p => !p.Artifact.IsGrid)) { Say("请先确认当前投影。", true); return; }
        await Work("正在核验输入并对齐对照范围…", async (progress, token) =>
        {
            var frame = await Task.Run(() =>
            {
                string unit = picks[0].Artifact.Unit;
                bool points = tab == 3 && picks.All(p => !p.Artifact.IsGrid);
                var (names, shared) = Captions(picks, points);
                if (points)
                {
                    var samples = picks.Select(p => Session.ReadSamples(p.Artifact, token)).ToArray();
                    return ProcessingFrame.FromPointSets(samples, names, unit, shared, token);
                }
                var views = picks.Select(p => Session.Preview(p.Artifact, p.Draft.Options, progress, token)).ToArray();
                var comparison = Session.Compare(views);
                string detail = shared + $"共同有效 {comparison.CommonCount:N0} 格点  ·  格距 {comparison.Grids[0].Cell:G6} m";
                if (tab == 2)
                {
                    var difference = comparison.Difference ?? throw new InvalidDataException("无法计算所选结果的差值。");
                    string caption = string.Join("\n", names.Reverse().Select(name => name.Replace("\n","  ·  ")));
                    return ProcessingFrame.FromGrids([difference], [caption], unit,
                        "后减前  ·  " + detail, token, difference: true, contours: Current.Options.ShowContours);
                }
                return ProcessingFrame.FromGrids(comparison.Grids, names, unit, detail, token,
                    minimum: comparison.Min, maximum: comparison.Max, contours: Current.Options.ShowContours);
            }, token);
            if (token.IsCancellationRequested) { frame.Dispose(); token.ThrowIfCancellationRequested(); }
            _shownKey = null;
            _canvas.Present(frame);
            Tab(tab);
            Say($"{Tabs[tab]}    " + string.Join("   /   ", picks.Select(c => c.Title + "   ·   " + c.Actual.Description)));
        });
    }
}
