using System.Globalization;
using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    private sealed record Revision(ProcessingPlan Plan, OasisMapOptions Options, int Selection, bool Dirty, DateTime? VersionTime,
        Dictionary<string, ProcessingArtifact> Results, Dictionary<string, ProcessingRun> Origins, ProcessingRun? Batch);

    private sealed class Draft(ProcessingPlan plan, OasisMapOptions options, string? template = null)
    {
        public readonly string? Template = template;
        public string? TrialGroup;
        public readonly ProcessingPlan Original = plan.Clone();
        public readonly OasisMapOptions Defaults = options;
        public readonly Stack<Revision> Undo = [];
        public readonly Stack<Revision> Redo = [];
        public ProcessingPlan Plan = plan;
        public OasisMapOptions Options = options;
        public int Index;
        public bool Dirty;
        public DateTime? VersionTime;
        public ProcessingRun? Batch;
        public Dictionary<string, ProcessingArtifact> Results = [];
        // A partial rerun can leave an independent branch belonging to a different batch.
        public Dictionary<string, ProcessingRun> Origins = [];
        public void Accept(ProcessingRun run)
        {
            foreach (var (id, result) in run.Artifacts)
            {
                Results[id] = result;
                Origins[id] = run;
            }
            Batch = run;
        }
        public override string ToString() => Plan.Name + (VersionTime is { } v ? $"  ·  {v:MM-dd HH:mm:ss}" : "") + (Dirty ? "  *" : "");
        public Revision Snapshot() => new(Plan.Clone(), Options, Index, Dirty, VersionTime, new(Results), new(Origins), Batch);
    }

    private ProcessingSession? _session;
    private readonly List<Draft> _drafts = [];
    private Draft? _draft;
    private ProcessingNode[] _nodes = [];
    private bool _projectionConfirmed;
    private ProcessingSession Session => _session ?? throw new InvalidOperationException("请先打开测点表。");
    private Draft Current => _draft ?? throw new InvalidOperationException("请先选择方案。");
    private ProcessingPlan Plan => Current.Plan;
    private ProcessingStep Selected => Plan.Steps[Current.Index];
    private ProcessingNode Node => _nodes[Current.Index];
    private ProcessingArtifact? Result => _draft is null ? null : Current.Results.GetValueOrDefault(Selected.Id);
    private int IndexOf(string? id) => Plan.Steps.FindIndex(s => s.Id == id);
    private string StepLabel(int index) => index >= 0 && index < _nodes.Length ? $"{index + 1:00}  {_nodes[index].Label}" : "已移除";

    internal async Task UseInput(string path, bool manual, OasisProjectionMode projection,
        Func<CancellationToken, string>? findInput = null, string recent = "")
    {
        if (Busy || IsDisposed) return;
        if (!manual && findInput is not null)
        {
            // An empty page may now have a segmentation result. Keep an existing session
            // across normal tab switches, and recheck a newly exported file in this area.
            if (_session is not null && (recent.Length == 0 || recent.Equals(Session.Source.Csv, StringComparison.OrdinalIgnoreCase)))
                path = Session.Source.Csv;
            else if (!await Work("正在查找当前工区的处理用 CSV…", async (_, token) =>
            {
                path = await Task.Run(() => findInput(token), token);
                token.ThrowIfCancellationRequested();
            })) return;
        }
        if (path.Length == 0)
        {
            if (_session is null)
            {
                _projection = projection;
                _suggestedInput = "";
                _buttons["open"].Text = "打开测点表…";
                Say("选择或拖入分线测点表，可在「输入测点」核对通道和投影。");
            }
            return;
        }
        if (_session is not null)
        {
            if (Session.Source.Csv.Equals(path, StringComparison.OrdinalIgnoreCase) && _projection == projection) return;
            if (_pending || _drafts.Any(d => d.Dirty))
            {
                Say("Oasis 成图的输入或投影已变化。工作台保留未保存的调整，保存后重新进入可同步。", true);
                return;
            }
        }
        // Opening a page must never bring up a folder chooser. Defer manual output to a user action.
        if (_output.Length == 0)
        {
            _suggestedInput = path;
            _suggestedManual = manual;
            _projection = projection;
            _buttons["open"].Text = "选择输出目录…";
            _tips.SetToolTip(_buttons["open"], path);
            Say($"已找到 {Path.GetFileName(path)}。点击「选择输出目录」后载入，也可拖入其他测点表。");
            return;
        }
        await LoadInput(path, manual, projection);
    }

    private void Browse()
    {
        if (Busy) return;
        if (_suggestedInput.Length > 0)
        {
            _ = OpenInput(_suggestedInput, _suggestedManual);
            return;
        }
        using var open = new OpenFileDialog { Filter = "航磁测点 CSV|*.csv;*.csv.gz", Title = "选择处理用测点表" };
        FileInteractions.For(this, "processing_oasis").Prepare(open, _session?.Source.Csv ?? "");
        if (open.ShowDialog(this) == DialogResult.OK) _ = OpenInput(open.FileName, manual: true);
    }

    private Task OpenInput(string path, bool manual) => LoadInput(path, manual, _projection);

    private async Task LoadInput(string path, bool manual, OasisProjectionMode projection)
    {
        if (Busy || !ConfirmDiscard("更换测点表")) return;
        if (_output.Length == 0)
        {
            try { _output = _chooseOutput?.Invoke() ?? throw new InvalidOperationException("请先设置输出目录。"); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Say(ex.Message, true); return; }
            if (IsDisposed) return;
            _suggestedInput = "";
            _buttons["open"].Text = "打开测点表…";
        }
        await Work("正在核验测线、通道和投影…", async (_, token) =>
        {
            // A failed import must not invalidate the last working session.
            var next = new ProcessingSession(_output);
            var opened = await Task.Run(() =>
            {
                var src = next.Open(path, projection, token);
                string title = !manual && _area.Length > 0 ? _area : Path.GetFileNameWithoutExtension(path);
                var settings = MainForm.DefaultOasisOptions(next.Preparation, projection, title);
                var drafts = new[] { "A", "B", "C", "D" }.Select(t => new Draft(next.CreatePlan(t, settings), settings, t)).ToArray();
                var points = next.ReadSamples(token: token);
                return (Source: src, Drafts: drafts, Points: points);
            }, token);
            token.ThrowIfCancellationRequested();
            _projection = projection;
            _session = next;
            _sourcePoints = opened.Points;
            _drafts.Clear();
            _drafts.AddRange(opened.Drafts);
            _projectionConfirmed = !opened.Source.Projection.RequiresConfirmation;
            _buttons["open"].Text = Path.GetFileName(path);
            _buttons["open"].UseMnemonic = false;
            _tips.SetToolTip(_buttons["open"], path + "\n单击更换测点表。");
            SwitchDraft(_drafts[0]);
            _onOpened?.Invoke(path, manual);
            await ShowCurrent(token);
            var source = Session.Source;
            Say(!_projectionConfirmed ? "请在「确认投影」核对投影及原始 XY，确认后可执行。"
                : source.Warnings.Length > 0 ? string.Join("  ", source.Warnings)
                : $"已读入 {source.PointCount:N0} 个测点，选择步骤调整参数或执行。双击流程行可运行至该步。", !_projectionConfirmed);
        });
    }

    private void SwitchDraft(Draft draft)
    {
        var nodes = Session.Validate(draft.Plan);
        _draft = draft;
        _nodes = nodes;
        RefreshAll();
    }

    private void RefreshAll()
    {
        _binding = true;
        try
        {
            int first = _flow.TopIndex;
            _planPicker.BeginUpdate();
            _flow.BeginUpdate();
            _planPicker.Items.Clear();
            _planPicker.Items.AddRange(_drafts.ToArray());
            _planPicker.SelectedItem = Current;
            _flow.Items.Clear();
            _flow.Items.AddRange(_nodes.Select((n, i) => $"{i + 1:00} {n.Label} {StepState(i).Text}").ToArray());
            if (first >= 0 && first < _nodes.Length) _flow.TopIndex = first;
            _flow.SelectedIndex = Current.Index = Math.Clamp(Current.Index, 0, _nodes.Length - 1);
            _tips.SetToolTip(_planPicker, Current.ToString());
            int enabled = Plan.Steps.Count(s => s.Enabled);
            int errors = _nodes.Count(n => n.Error.Length > 0);
            _stepCount.Text = $"{Current.Results.Count} / {enabled} 已生成  ·  " +
                (errors == 0 ? "插入到选中项后" : $"{errors} 步待调整");
            _stepCount.ForeColor = errors > 0 ? UiTheme.Danger : UiTheme.TextSecondary;
            var source = Session.Source;
            var input = Plan.Steps[0].Parameters;
            string field = input.GetValueOrDefault("field", "自动");
            if (field is "" or "自动") field = source.Field;
            _quantityWarning.Visible = field.Equals("rigai", StringComparison.OrdinalIgnoreCase) &&
                input.GetValueOrDefault("quantity", "自动") is "" or "自动";
            _quantityWarning.Text = _nodes[0].Error.Length > 0 ? "rigai 含义待核对  ·  点击查看" : "rigai 按站差计算  ·  核对通道";
            _summary.Text = $"{source.PointCount:N0} 点   /   {source.LineCount:N0} 段     ·     " +
                $"{source.Projection.ShortLabel}    ·    {(_projectionConfirmed ? Current.Options.Scale.ModeName : "投影待确认")}";
            _tips.SetToolTip(_summary, "源测段按连续标识划分，同名测线可有多段。\n" + source.Projection.Summary + "\n" + source.Csv);
        }
        finally
        {
            _flow.EndUpdate();
            _planPicker.EndUpdate();
            _binding = false;
        }
        Inspect();
        Availability();
        Arrange();
    }

    private void SelectPlan()
    {
        if (_binding || Busy || _planPicker.SelectedItem is not Draft draft || draft == _draft) return;
        _binding = true;
        try { _planPicker.SelectedItem = Current; }
        finally { _binding = false; }
        if (!LeaveEditor()) return;
        SwitchDraft(draft);
        DescribeSelection();
        _ = Display(0);
    }

    private void SelectStep()
    {
        if (_binding || Busy || _draft is null || _flow.SelectedIndex < 0 || _flow.SelectedIndex == Current.Index) return;
        int index = _flow.SelectedIndex;
        if (!LeaveEditor())
        {
            _binding = true;
            try { _flow.SelectedIndex = Current.Index; }
            finally { _binding = false; }
            return;
        }
        Current.Index = Math.Min(index, Plan.Steps.Count - 1);
        if (_flow.SelectedIndex != Current.Index)
        {
            _binding = true;
            try { _flow.SelectedIndex = Current.Index; }
            finally { _binding = false; }
        }
        Inspect();
        Availability();
        DescribeSelection();
        _ = Display(_tab == 4 ? 4 : 0);
    }

    private void DescribeSelection()
    {
        if (_draft is null) return;
        string selected = $"{Plan.Name}    /    {StepLabel(Current.Index)}";
        if (!Selected.Enabled) Say(selected + "    ·    已停用，不参与运行。");
        else if (Node.Error.Length > 0) Say(selected + "    ·    " + Node.Error, true);
        else if (Result is { } result)
        {
            string status = result.Warnings.Length == 0 ? "已生成" : $"有 {result.Warnings.Length} 条提示，请查看质量统计。";
            Say($"{selected}    ·    {result.Channel}    ·    {status}");
        }
        else if (Node.Warning.Length > 0) Say(selected + "    ·    " + Node.Warning, true);
        else if (!_projectionConfirmed) Say(selected + "    ·    核对投影后可运行。", true);
        else Say(selected + "    ·    尚未生成结果，按 F5 可执行至本步。");
    }

    private void ClonePlan()
    {
        if (!LeaveEditor()) return;
        var clone = Plan.Clone();
        clone.Name = UniqueName(clone.Name + " 副本");
        var draft = new Draft(clone, Current.Options, Current.Template)
            { Index = Current.Index, Dirty = true, Results = new(Current.Results), Origins = new(Current.Origins) };
        _drafts.Add(draft);
        SwitchDraft(draft);
        Say("已创建独立副本。编辑后请保存方案版本。");
        _ = Display(0);
    }

    private string UniqueName(string basis)
    {
        string name = basis;
        int n = 2;
        while (_drafts.Any(p => p.Plan.Name == name)) name = $"{basis} {n++}";
        return name;
    }

    // Retain a previously generated result only if the step and its entire resolved input chain are unchanged.
    private void Edit(ProcessingPlan plan, int select, string message, OasisMapOptions? settings = null)
    {
        var nodes = Session.Validate(plan);
        var before = Current.Snapshot();
        var old = _nodes.ToDictionary(n => n.StepId);
        var previous = Plan.Steps.ToDictionary(s => s.Id);
        var next = plan.Steps.ToDictionary(s => s.Id);
        var now = nodes.ToDictionary(n => n.StepId);
        var kept = new Dictionary<string, bool>();
        bool Unchanged(string id)
        {
            if (kept.TryGetValue(id, out bool known)) return known;
            if (!previous.TryGetValue(id, out var a) || !next.TryGetValue(id, out var b) || !b.Enabled ||
                a.Tool != b.Tool || now[id].Error.Length != 0 || old[id].SourceId != now[id].SourceId ||
                a.Parameters.Count != b.Parameters.Count || a.Parameters.Any(p => b.Parameters.GetValueOrDefault(p.Key) != p.Value))
                return kept[id] = false;
            return kept[id] = now[id].SourceId is not { } input || Unchanged(input);
        }
        var retained = settings is not null && settings.Executable != Current.Options.Executable
            ? [] : Current.Results.Where(pair => Unchanged(pair.Key)).ToDictionary();
        Current.Undo.Push(before);
        Current.Redo.Clear();
        Current.Plan = plan;
        Current.Index = select;
        Current.Dirty = true;
        Current.Options = settings ?? Current.Options;
        Current.Results = retained;
        Current.Origins = Current.Origins.Where(pair => retained.ContainsKey(pair.Key)).ToDictionary();
        Current.Batch = null;
        _nodes = nodes;
        RefreshAll();
        Say(Node.Error.Length > 0 ? Node.Error : message, Node.Error.Length > 0);
        _ = Display(0);
    }

    private void Undo()
    {
        if (_draft is null || Busy) return;
        if (_pending)
        {
            Inspect();
            Availability();
            Say("已撤回尚未应用的参数。");
            return;
        }
        if (!Current.Undo.TryPop(out var last)) return;
        Current.Redo.Push(Current.Snapshot());
        Restore(last, "已撤销上次编辑。Ctrl+Y 可重做，已保存的方案和已导出的批次保持不变。");
    }

    private void Redo()
    {
        if (Busy || _draft is null || _pending) return;
        if (!Current.Redo.TryPop(out var next)) { Say("没有可重做的方案调整。"); return; }
        Current.Undo.Push(Current.Snapshot());
        Restore(next, "已重做上次撤销的编辑。");
    }

    private void Restore(Revision last, string message)
    {
        Current.Plan = last.Plan;
        Current.Options = last.Options;
        Current.Index = last.Selection;
        Current.Dirty = last.Dirty;
        Current.VersionTime = last.VersionTime;
        Current.Results = last.Results;
        Current.Origins = last.Origins;
        Current.Batch = last.Batch;
        SwitchDraft(Current);
        Say(message);
        _ = Display(0);
    }

    private void MoveStep(int offset)
    {
        if (Busy || _draft is null || Current.Index < 1 || !LeaveEditor()) return;
        int next = Current.Index + offset;
        if (next < 1 || next >= Plan.Steps.Count) return;
        var plan = Plan.Clone();
        (plan.Steps[Current.Index], plan.Steps[next]) = (plan.Steps[next], plan.Steps[Current.Index]);
        Edit(plan, next, "已移动步骤。自动输入按新顺序解析，指定输入仍引用原步骤。");
    }

    private void ToggleStep()
    {
        if (Current.Index < 1 || !LeaveEditor()) return;
        var plan = Plan.Clone();
        plan.Steps[Current.Index].Enabled = !Selected.Enabled;
        Edit(plan, Current.Index, Selected.Enabled ? "已停用本步。" : "已启用本步。");
    }

    private void DuplicateStep()
    {
        if (Current.Index < 1 || !LeaveEditor()) return;
        var plan = Plan.Clone();
        plan.Steps.Insert(Current.Index + 1, Selected.Clone(newId: true));
        Edit(plan, Current.Index + 1, "已复制为独立步骤。请核对输入来源。");
    }

    private void RemoveStep()
    {
        if (Busy || _draft is null || Current.Index < 1 || !LeaveEditor()) return;
        var plan = Plan.Clone();
        plan.Steps.RemoveAt(Current.Index);
        Edit(plan, Math.Min(Current.Index, plan.Steps.Count - 1), "已移除步骤。可撤销，已有文件仍保留。");
    }

    private void ResetPlan()
    {
        if (!LeaveEditor()) return;
        Edit(Current.Original.Clone(), 0, "已还原至载入时的步骤和成图设置。", Current.Defaults);
    }

    private static void ApplyOptions(ProcessingStep step, OasisMapOptions value, OasisMapOptions? previous = null)
    {
        void Set(string key, double number, double? old)
        {
            if (step.Parameters.ContainsKey(key) && old != number)
                step.Parameters[key] = number.ToString("R", CultureInfo.InvariantCulture);
        }
        Set("spacing", value.Spacing, previous?.Spacing);
        Set("azimuth", value.Azimuth, previous?.Azimuth);
        Set("firstCell", value.FirstCell, previous?.FirstCell);
        Set("lastCell", value.LastCell, previous?.LastCell);
        Set("cellStep", value.CellStep, previous?.CellStep);
        Set("stripLength", value.StripLength, previous?.StripLength);
        Set("passes", value.HanningPasses, previous?.HanningPasses);
        Set("amplitude", value.RtpAmplitudeInclination, previous?.RtpAmplitudeInclination);
        Set("threshold", value.ReductionInclinationThreshold, previous?.ReductionInclinationThreshold);
        Set("maxSpacingM", value.Spacing * 1.6, previous?.Spacing * 1.6);
    }

    private void EditOptions()
    {
        if (!LeaveEditor()) return;
        var previous = Current.Options;
        if (MainForm.EditOasisOptions(this, Session.Preparation, previous, workspace: true) is not { } options) return;
        if (options.Heights.Length == 0 || options.Heights.Any(h => !double.IsFinite(h) || h < 0))
            throw new InvalidDataException("至少选择一个非负上延距离。0 m 保留原流程图位。");
        if (options.FirstCell <= 0 || options.CellStep <= 0 || options.LastCell < options.FirstCell ||
            !(options.Spacing > 0 && double.IsFinite(options.Spacing)) || !(options.StripLength > 0 && double.IsFinite(options.StripLength)) ||
            options.Azimuth is not (>= 0 and < 180) || options.HanningPasses is < 1 or > 100 ||
            options.RtpAmplitudeInclination is not (>= -90 and <= 90))
            throw new InvalidDataException("请检查成图设置中的实测线距、方位、格距及滤波参数。");
        if (!options.Heights.Order().SequenceEqual(previous.Heights.Order()))
        {
            if (MessageBox.Show(this, "上延高度已更改。要按新高度生成一份独立的模板方案吗？\n原方案与手动编辑的步骤将完整保留。新方案仅继承输入通道和成图设置。",
                "更新上延分支", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            var input = Plan.Steps[0];
            var plan = Session.CreatePlan(Current.Template ?? "A", options, input.Parameters.GetValueOrDefault("field"),
                input.Parameters.GetValueOrDefault("quantity"));
            plan.Steps[0].Parameters = new(input.Parameters);
            plan.Name = UniqueName(plan.Name + " · 多高度");
            var draft = new Draft(plan, options, Current.Template) { Dirty = true };
            _drafts.Add(draft);
            _projectionConfirmed = true;
            SwitchDraft(draft);
            Say("已用新高度生成独立模板，原方案仍可切回。");
            _ = Display(0);
            return;
        }
        _projectionConfirmed = true;
        var updated = Plan.Clone();
        foreach (var step in updated.Steps) ApplyOptions(step, options, previous);
        if (options with { Heights = previous.Heights } == previous)
        {
            RefreshAll();
            Say("投影已确认，当前方案可以执行。");
            return;
        }
        Edit(updated, Current.Index, "已应用成图设置。改动的公共参数已同步到本方案对应步骤。", options);
    }

    private (string Text, Color Colour) StepState(int index)
    {
        var node = _nodes[index];
        if (!Plan.Steps[index].Enabled) return ("已停用", UiTheme.Disabled);
        if (node.Error.Length > 0) return ("待调整", UiTheme.Danger);
        if (Current.Results.TryGetValue(node.StepId, out var result))
        {
            if (result.Tool is "heading" or "level" && result.Statistics.GetValueOrDefault("本步改正点") == "0")
                return (result.Tool == "heading" && Trace(Current, result).Actions.Contains("方向仅估计")
                    ? "仅估计" : "未改值", UiTheme.Warning);
            return result.ReviewOnly ? ("仅试算", UiTheme.Warning) : result.Warnings.Length > 0 ? ("待复核", UiTheme.Warning)
                : (result.Reused ? "已复用" : "已完成", UiTheme.Success);
        }
        return node.Warning.Length > 0 ? ("需留意", UiTheme.Warning) : ("待运行", UiTheme.TextSecondary);
    }

    private void DrawStep(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _nodes.Length || _draft is null) return;
        bool chosen = (e.State & DrawItemState.Selected) != 0;
        bool contrast = SystemInformation.HighContrast;
        var node = _nodes[e.Index];
        var state = StepState(e.Index);
        var row = e.Bounds;
        var bg = contrast ? chosen ? SystemColors.Highlight : SystemColors.Window :
            chosen ? UiTheme.AccentSoft : UiTheme.Surface;
        using var paper = new SolidBrush(bg);
        e.Graphics.FillRectangle(paper, row);
        using var divider = new Pen(contrast ? SystemColors.ControlDark : UiTheme.Border);
        e.Graphics.DrawLine(divider, row.Left, row.Bottom - 1, row.Right, row.Bottom - 1);
        if (chosen)
        {
            using var mark = new SolidBrush(contrast ? SystemColors.HighlightText : UiTheme.Accent);
            e.Graphics.FillRectangle(mark, row.Left, row.Top, U(4), row.Height);
        }
        void Line(string text, int x, int y, int w, int h, Font font, Color colour)
        {
            if (contrast) colour = chosen ? SystemColors.HighlightText : SystemColors.WindowText;
            TextRenderer.DrawText(e.Graphics, text, font, new Rectangle(row.Left + U(x), row.Top + U(y), w, U(h)), colour,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
        var step = Plan.Steps[e.Index];
        Line($"{e.Index + 1:00}", 10, 3, U(23), 22, Face(12), UiTheme.TextSecondary);
        Line(node.Label, 34, 3, row.Width - U(39), 22, Face(14, true),
            !step.Enabled ? UiTheme.Disabled : chosen ? UiTheme.Accent : UiTheme.TextPrimary);
        int source = IndexOf(node.SourceId);
        string origin = e.Index == 0 ? step.Parameters.GetValueOrDefault("field", "自动") :
            source >= 0 ? $"{(step.SourceId is null ? "自动" : "指定")}  {source + 1:00}" : step.Enabled ? "缺少输入" : "跳过";
        Line(origin, 34, 25, row.Width - U(93), 19, Face(12), UiTheme.TextSecondary);
        Line(state.Text, (int)(row.Width / _scale) - 49, 25, U(48), 19, Face(12), state.Colour);
        if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
    }
}
