using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    private static Form Popup(string text, int width, int height) => new()
    {
        Text = text, StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.Dpi,
        Font = UiTheme.BodyFont, Size = new Size(width, height), MinimumSize = new Size(390, Math.Min(height, 310)),
        ShowInTaskbar = false, MinimizeBox = false
    };

    private static Button DialogActions(Form dialog, Control body, string confirm, string cancel = "取消")
    {
        var actions = new FlowLayoutPanel { Margin = new Padding(0, 8, 0, 0) };
        var accept = UiComponents.Button(confirm, (_, _) => { }, UiButtonRole.Primary);
        accept.DialogResult = DialogResult.OK;
        actions.Controls.Add(accept);
        dialog.AcceptButton = accept;
        if (cancel.Length > 0)
        {
            var back = UiComponents.Button(cancel, (_, _) => { }, UiButtonRole.Subtle);
            back.DialogResult = DialogResult.Cancel;
            actions.Controls.Add(back);
            dialog.CancelButton = back;
        }
        else dialog.CancelButton = accept;
        UiComponents.SetDialogContent(dialog, body, actions, new Padding(14));
        return accept;
    }

    private void Details(string title, string message)
    {
        using var dialog = Popup(title, 680, 410);
        var box = new TextBox { Text = message.ReplaceLineEndings(), ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
        DialogActions(dialog, box, "关闭", "");
        dialog.ShowDialog(this);
    }

    private static Label DialogNote(string text) => new()
    {
        Text = text, ForeColor = UiTheme.TextSecondary, Dock = DockStyle.Top, AutoSize = true,
        UseMnemonic = false, Margin = new Padding(3, 8, 3, 8)
    };

    private static Panel ScrollDialog(TableLayoutPanel contents, params Label[] notes)
    {
        var viewport = new Panel { AutoScroll = true, Margin = Padding.Empty };
        contents.Dock = DockStyle.Top;
        contents.AutoScroll = false;
        contents.AutoSize = true;
        contents.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        viewport.Controls.Add(contents);
        UiComponents.WrapDialogText(viewport, notes);
        return viewport;
    }

    private sealed record ToolItem(ToolDefinition Definition)
    {
        public override string ToString() => $"{Definition.Category}   ·   {Definition.Label}";
    }

    private void AddStep()
    {
        if (!LeaveEditor()) return;
        using var dialog = Popup("添加步骤", 640, 620);
        dialog.Name = "processing.tools";
        var body = new TableLayoutPanel { ColumnCount = 2, RowCount = 4 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var anchor = DialogNote($"插在 {StepLabel(Current.Index)} 之后，添加后可在右侧指定输入。");
        anchor.Font = UiTheme.SectionFont;
        anchor.ForeColor = UiTheme.Accent;
        body.Controls.Add(anchor, 0, 0);
        body.SetColumnSpan(anchor, 2);
        var group = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "工具分类" };
        var query = new TextBox { Name = "processing.search", Dock = DockStyle.Top, PlaceholderText = "查找名称、功能或英文标识" };
        var tools = ProcessingCatalog.All.Where(t => t.Id != "import").ToArray();
        group.Items.Add("全部工具");
        group.Items.AddRange(tools.Select(t => t.Category).Distinct().ToArray());
        group.SelectedIndex = 0;
        var choices = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "处理工具" };
        var description = DialogNote("");
        description.MinimumSize = new Size(100, 56);
        body.Controls.Add(group, 0, 1);
        body.Controls.Add(query, 1, 1);
        body.Controls.Add(choices, 0, 2);
        body.SetColumnSpan(choices, 2);
        body.Controls.Add(description, 0, 3);
        body.SetColumnSpan(description, 2);
        UiComponents.WrapDialogText(body, anchor, description);
        var insert = DialogActions(dialog, body, "插入步骤");
        void Describe()
        {
            insert.Enabled = choices.SelectedItem is ToolItem;
            description.Text = choices.SelectedItem is ToolItem item ? item.Definition.Description : "未找到匹配的工具。";
        }
        void Search()
        {
            choices.BeginUpdate();
            choices.Items.Clear();
            foreach (var tool in tools)
            {
                if (group.SelectedIndex != 0 && tool.Category != group.Text) continue;
                if ((tool.Id + tool.Category + tool.Label + tool.Description).Contains(query.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                    choices.Items.Add(new ToolItem(tool));
            }
            if (choices.Items.Count > 0) choices.SelectedIndex = 0;
            choices.EndUpdate();
            Describe();
        }
        choices.SelectedIndexChanged += (_, _) => Describe();
        choices.DoubleClick += (_, _) => insert.PerformClick();
        query.TextChanged += (_, _) => Search();
        group.SelectedIndexChanged += (_, _) => Search();
        dialog.Shown += (_, _) => query.Focus();
        Search();
        if (dialog.ShowDialog(this) != DialogResult.OK || choices.SelectedItem is not ToolItem selected) return;
        var plan = Plan.Clone();
        var step = ProcessingCatalog.Create(selected.Definition.Id);
        ApplyOptions(step, Current.Options);
        plan.Steps.Insert(Current.Index + 1, step);
        Edit(plan, Current.Index + 1, $"已添加{selected.Definition.Label}。请核对输入和参数。");
    }

    private bool ConfirmDiscard(string reason)
    {
        if (!_pending && !_drafts.Any(p => p.Dirty)) return true;
        return MessageBox.Show(FindForm(), $"数据处理与成图有尚未保存的方案或参数。{reason}会丢弃这些调整，已有批次仍会保留。\n继续吗？",
            "未保存的调整", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
    }

    internal bool CanLeaveWorkarea(string reason, bool closing)
    {
        if (!Busy) return ConfirmDiscard(reason);
        if (closing) CancelOperation();
        return false;
    }

    private async Task SaveVersion()
    {
        if (Busy || _draft is null || !LeaveEditor()) return;
        using var dialog = Popup("保存方案版本", 535, 240);
        dialog.Name = "processing.saveVersion";
        var body = new TableLayoutPanel { RowCount = 3, ColumnCount = 1 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var input = new TextBox { Name = "processing.versionName", AccessibleName = "方案名称", Text = Plan.Name,
            Dock = DockStyle.Top, MaxLength = 100 };
        body.Controls.Add(DialogNote("方案名称"), 0, 0);
        body.Controls.Add(input, 0, 1);
        var note = DialogNote("每次保存都会创建独立版本。保存处理步骤、输入来源和成图设置，计算结果可在批次历史中查看。");
        body.Controls.Add(note, 0, 2);
        UiComponents.WrapDialogText(body, note);
        var save = DialogActions(dialog, body, "保存新版本");
        input.TextChanged += (_, _) => save.Enabled = !string.IsNullOrWhiteSpace(input.Text);
        if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(input.Text)) return;
        var plan = Plan.Clone();
        plan.Name = input.Text.Trim();
        await Work("正在保存方案版本…", async (_, token) =>
        {
            string path = await Task.Run(() => Session.SavePlan(plan, Current.Options), token);
            Current.Plan = plan;
            Current.VersionTime = File.GetCreationTime(path);
            Current.Dirty = false;
            RefreshAll();
            Say($"已保存「{plan.Name}」的新版本。{path}");
        });
    }

    private sealed record HistoryItem(ProcessingHistory Entry)
    {
        public override string ToString() => $"{Entry.Created:yyyy-MM-dd HH:mm:ss}     {Entry.Name}    ·    {Entry.Status}";
    }

    private async Task History()
    {
        if (Busy || !LeaveEditor()) return;
        ProcessingHistory[] runs = [], plans = [];
        if (!await Work("正在查找本工区的方案与批次…", async (_, token) =>
        {
            (runs, plans) = await Task.Run(() => (Session.ListRuns(), Session.ListPlans()), token);
        })) return;
        if (!Visible || IsDisposed) return;
        using var dialog = Popup("处理历史", 780, 514);
        dialog.Name = "processing.history";
        var body = new TableLayoutPanel { ColumnCount = 1, RowCount = 3 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var filter = new ComboBox { AccessibleName = "历史类型", Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        filter.Items.AddRange([$"同一输入及投影的批次  ·  {runs.Length} 项", $"当前工作目录的方案版本  ·  {plans.Length} 项"]);
        var list = new ListBox { Name = "processing.historyList", AccessibleName = "版本记录", Dock = DockStyle.Fill,
            IntegralHeight = false, HorizontalScrollbar = true };
        var summary = DialogNote("");
        UiComponents.WrapDialogText(body, summary);
        body.Controls.Add(filter, 0, 0);
        body.Controls.Add(list, 0, 1);
        body.Controls.Add(summary, 0, 2);
        var load = DialogActions(dialog, body, "载入为独立方案");
        void SelectItem()
        {
            load.Enabled = list.SelectedItem is HistoryItem;
            summary.Text = list.SelectedItem is HistoryItem h
                ? (filter.SelectedIndex == 0 ? "批次沿用方案名称。载入后可按步骤查看实际改正点数与调平强度。\n" : "") + h.Entry.Path
                : "没有可用记录。";
        }
        filter.SelectedIndexChanged += (_, _) =>
        {
            list.Items.Clear();
            list.Items.AddRange((filter.SelectedIndex == 0 ? runs : plans).Select(e => new HistoryItem(e)).ToArray());
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            SelectItem();
        };
        list.SelectedIndexChanged += (_, _) => SelectItem();
        list.DoubleClick += (_, _) => load.PerformClick();
        filter.SelectedIndex = runs.Length == 0 ? 1 : 0;
        if (dialog.ShowDialog(this) != DialogResult.OK || list.SelectedItem is not HistoryItem selected) return;
        string path = selected.Entry.Path;
        bool batch = filter.SelectedIndex == 0;
        await Work("正在校验历史版本…", async (_, token) =>
        {
            var draft = await Task.Run(() =>
            {
                if (!batch)
                {
                    var options = Session.LoadPlanOptions(path) ?? Current.Options;
                    return new Draft(Session.LoadPlan(path), options with
                    {
                        ProjectionMode = _projection, ExpectedProjection = Session.Source.Projection
                    });
                }
                var run = Session.LoadRun(path, token);
                int last = run.Plan.Steps.FindLastIndex(s => run.Artifacts.ContainsKey(s.Id));
                var restored = new Draft(run.Plan.Clone(), run.Options) { Index = Math.Max(0, last) };
                restored.Accept(run);
                return restored;
            }, token);
            token.ThrowIfCancellationRequested();
            Session.Validate(draft.Plan);
            draft.VersionTime = selected.Entry.Created;
            _drafts.Add(draft);
            SwitchDraft(draft);
            await ShowCurrent(token);
            string action = Result is { } loaded ? Trace(Current, loaded).Summary : "";
            Say((draft.Batch?.MapsDirectory is not null ? "已载入历史批次。图件可在「导出」中复核和采用。"
                : batch ? "已载入试算批次。可查看本步结果和质量统计。" : "已载入方案版本，请核对当前测点表的字段和投影。") +
                (action.Length > 0 ? "  " + action : ""));
        });
    }
}
