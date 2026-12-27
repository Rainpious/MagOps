using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    private sealed record TrialStage(string Label, string? Id = null, bool Points = false)
    {
        public override string ToString() => Label;
    }

    // Insert both alternatives at the same edge of the selected grid's resolved input chain.
    // All four drafts inherit the exact baseline, including manual branch inputs and local edits.
    private async Task NewTrials()
    {
        if (Busy || _draft is null) return;
        if (_pending) { Say("请先应用输入参数，再新建四组试算。", true); return; }
        try
        {
            if (Session.Source.HasHeadingCorrection ||
                Plan.Steps[0].Parameters.GetValueOrDefault("field", "").EndsWith("HeadingCorrectedNt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("输入已有方向改正记录。四组试算请回到方向改正前的初版数据，避免重复改正。");
            if (_nodes[0].Error.Length > 0) throw new InvalidDataException(_nodes[0].Error);
            if (_nodes[0].Channel == "GridSampledRmiNt")
                throw new InvalidDataException("回采值只用于核验成品，请使用成网前的测点表试算方向和调平。");
            var catalog = Plan.Steps.ToDictionary(s => s.Id);
            var nodes = _nodes.ToDictionary(n => n.StepId);
            IEnumerable<ProcessingStep> PathTo(string id)
            {
                var seen = new HashSet<string>();
                while (seen.Add(id) && catalog.TryGetValue(id, out var step))
                {
                    yield return step;
                    if (nodes[id].SourceId is not { } parent) break;
                    id = parent;
                }
            }
            var grids = Plan.Steps.Where(s => s.Enabled && s.Tool == "grid").ToArray();
            var grid = grids.Length == 1 ? grids[0] : PathTo(Selected.Id).FirstOrDefault(s => s.Enabled && s.Tool == "grid");
            if (grid is null) throw new InvalidDataException(grids.Length == 0
                ? "四组试算需要可成图的基准方案。请先选择磁异常或日变校正后的通道并建立基准流程。"
                : "有多个成网分支。请先选中用于对比的网格化或其下游步骤。");
            if (nodes[grid.Id].Error.Length > 0) throw new InvalidDataException(nodes[grid.Id].Error);
            var branch = PathTo(grid.Id).ToArray();
            if (branch.Any(s => s.Tool is "heading" or "level"))
                throw new InvalidDataException("所选成网分支已包括方向或邻线调平。请切回未添加两者的基准方案。");
            var anchor = branch.FirstOrDefault(s => s.Tool == "microlevel") ?? grid;
            var sourceId = nodes[anchor.Id].SourceId ?? throw new InvalidDataException("该分支缺少测点输入。");
            string commonStage = anchor.Tool == "microlevel" ? "微调平前" : "网格化前";
            var targets = new List<TrialStage>
            {
                new("仅新建四份方案，暂不执行"),
                new("执行至" + commonStage + "的测点，直接对比散点", sourceId, true)
            };
            foreach (var n in _nodes.Where(n => n.IsGrid && catalog[n.StepId].Enabled && n.Error.Length == 0))
            {
                if (PathTo(n.StepId).Any(s => s.Id == grid.Id))
                    targets.Add(new("执行至 " + StepLabel(IndexOf(n.StepId)) + "，对比网格", n.StepId));
            }
            var comparisonOptions = Current.Options;
            double Value(string key, double fallback) =>
                double.TryParse(anchor.Parameters.GetValueOrDefault(key), System.Globalization.CultureInfo.InvariantCulture, out double number)
                    ? number : fallback;
            var adjusted = comparisonOptions with
            {
                Spacing = Value("spacing", comparisonOptions.Spacing),
                Azimuth = Value("azimuth", comparisonOptions.Azimuth)
            };
            var heading = ProcessingCatalog.Create("heading");
            var level = ProcessingCatalog.Create("level");
            ApplyOptions(heading, adjusted);
            ApplyOptions(level, adjusted);
            string strength = level.Parameters["strength"];
            using var dialog = Popup("从当前基准新建四组试算", U(670), Math.Min(U(515), Math.Max(360, Screen.FromControl(this).WorkingArea.Height - U(26))));
            dialog.Name = "processing.trials";
            dialog.BackColor = UiTheme.Surface;
            var body = new TableLayoutPanel { ColumnCount = 1, RowCount = 11 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < body.RowCount; i++) body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var title = DialogNote("基准    " + Plan.Name + "    /    " + StepLabel(IndexOf(grid.Id)));
            title.Font = UiTheme.SectionFont;
            title.ForeColor = UiTheme.Accent;
            var recipe = DialogNote("");
            var confirm = new CheckBox
            {
                Name = "processing.trialDirection", Dock = DockStyle.Top, AutoSize = true, Checked = false,
                Text = "已核实机头随航迹反转且未做方向改正，允许 B、D 在条件满足时改正"
            };
            var explain = DialogNote("");
            explain.ForeColor = UiTheme.Warning;
            void Describe()
            {
                string correction = confirm.Checked ? "方向改正试算" : "方向差估计";
                recipe.Text = $"保留当前输入、已有步骤、参数和成图设置。{commonStage}插入以下试算步骤。\n" +
                    $"A    保留基准                       B    {correction}\nC    邻线调平 {strength}%               D    {correction}和邻线调平 {strength}%";
                explain.Text = confirm.Checked
                    ? "仅对满足支持条件的方向组改正。请按图上实际改正点数复核。"
                    : "方向步骤默认只估计，不改值。B 与 A、D 与 C 的测点值可能相同。";
            }
            confirm.CheckedChanged += (_, _) => Describe();
            Describe();
            var action = new ComboBox { Name = "processing.trialStage", AccessibleName = "试算范围",
                Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
            action.Items.AddRange(targets.ToArray());
            var review = grid.Parameters.GetValueOrDefault("protectedRows", "").Trim();
            var protect = new TextBox
            {
                Name = "processing.trialProtectedRows", AccessibleName = "改正保护行", Dock = DockStyle.Top,
                PlaceholderText = "数据行号，例如 12,40-55。留空不新增保护", Text = review, MaxLength = 0
            };
            var withheld = new TextBox
            {
                Name = "processing.trialHoldoutLines", AccessibleName = "改正留出测线", Dock = DockStyle.Top,
                PlaceholderText = "填写原线号，例如 L7,L8,L9。留空不留出", MaxLength = 0
            };
            var protection = DialogNote("改正保护行    预填网格复核行。跳过方向拟合与局部调平，仍可应用组方向常量。");
            var holdout = DialogNote("改正留出测线    建议整组三线留出。不参与拟合。网格的插值留出另设。");
            var note = DialogNote("新建独立方案并保留原批次。试算不导出图件，不切换采用版本。");
            var hint = DialogNote("");
            Control[] fields = [title, recipe, confirm, explain, protection, protect, holdout, withheld, action, hint, note];
            for (int i = 0; i < fields.Length; i++) body.Controls.Add(fields[i], 0, i);
            var start = DialogActions(dialog, ScrollDialog(body, title, recipe, explain, protection, holdout, hint, note), "新建方案");
            void Review()
            {
                bool execute = action.SelectedIndex > 0;
                start.Text = execute ? "新建并试算" : "新建方案";
                try
                {
                    var scope = Session.CheckTrialScope(protect.Text, withheld.Text);
                    start.Enabled = !execute || _projectionConfirmed;
                    hint.ForeColor = start.Enabled ? UiTheme.TextSecondary : UiTheme.Warning;
                    hint.Text = !start.Enabled ? "请先返回工作台确认投影。" :
                        $"新增步骤保护 {scope.Protected:N0} 行    ·    留出 {scope.Lines:N0} 线 / {scope.Held:N0} 点" +
                        (action.SelectedIndex > 1 ? "    ·    调用 Oasis，可取消" : "");
                }
                catch (InvalidDataException error)
                {
                    start.Enabled = false;
                    hint.ForeColor = UiTheme.Warning;
                    hint.Text = error.Message;
                }
            }
            protect.TextChanged += (_, _) => Review();
            withheld.TextChanged += (_, _) => Review();
            action.SelectedIndexChanged += (_, _) => Review();
            action.SelectedIndex = 0;
            if (dialog.ShowDialog(this) != DialogResult.OK || action.SelectedItem is not TrialStage stage) return;
            if (stage.Id != null && !_projectionConfirmed) return;
            string added = protect.Text.Trim();
            foreach (var step in new[] { heading, level })
            {
                step.Parameters["protectedRows"] = added;
                step.Parameters["holdoutLines"] = withheld.Text.Trim();
            }
            // Retain all existing checks in each plan. Also track any extra trial windows
            // after gridding, including the unmodified A branch, for a like-for-like review.
            string controls = review == added || added.Length == 0 ? review :
                review.Length == 0 ? added : review + "," + added;
            bool applyHeading = confirm.Checked;
            heading.Parameters["confirmed"] = applyHeading ? "是" : "否";
            string group = Guid.NewGuid().ToString("N");
            var drafts = new List<Draft>();
            foreach (string letter in new[] { "A", "B", "C", "D" })
            {
                var plan = Plan.Clone();
                plan.Steps.Single(s => s.Id == grid.Id).Parameters["protectedRows"] = controls;
                string direction = applyHeading ? "方向试算" : "方向估计";
                string name = letter switch { "A" => "基准", "B" => direction, "C" => "邻线调平", _ => direction + "与邻线调平" };
                plan.Name = UniqueName(letter + " · " + name);
                int index = plan.Steps.FindIndex(s => s.Id == anchor.Id);
                var destination = plan.Steps[index];
                string last = sourceId;
                void Insert(ProcessingStep tool)
                {
                    var copy = tool.Clone(newId: true);
                    if (destination.SourceId != null) copy.SourceId = last;
                    plan.Steps.Insert(index++, copy);
                    last = copy.Id;
                }
                if (letter is "B" or "D") Insert(heading);
                if (letter is "C" or "D") Insert(level);
                if (destination.SourceId != null) destination.SourceId = last;
                string target = stage.Id == null || stage.Points ? last : stage.Id;
                var validated = Session.Validate(plan);
                int at = plan.Steps.FindIndex(s => s.Id == target);
                if (validated[at].Error.Length != 0) throw new InvalidDataException(validated[at].Error);
                drafts.Add(new Draft(plan, comparisonOptions, letter) { Index = at, Dirty = true, TrialGroup = group });
            }
            _drafts.AddRange(drafts);
            SwitchDraft(drafts[0]);
            if (stage.Id is null)
            {
                Say("已新建四份独立方案。可在方案列表切换并分别调整参数。");
                await Display(0);
                return;
            }
            bool finished = await Work("正在试算四份方案…", async (progress, token) =>
            {
                foreach (var draft in drafts)
                {
                    token.ThrowIfCancellationRequested();
                    SwitchDraft(draft);
                    _shownKey = null;
                    _canvas.Present(null, "正在处理   " + draft.Plan.Name);
                    Tab(0);
                    string target = draft.Plan.Steps[draft.Index].Id;
                    var message = new Progress<string>(s => progress.Report(draft.Plan.Name + "  ·  " + s));
                    var run = await Task.Run(() => Session.Run(draft.Plan, draft.Options, ProcessingRunMode.Through,
                        target, null, message, token), token);
                    draft.Accept(run);
                    RefreshAll();
                }
            });
            if (!finished) { await Display(0); return; }
            SwitchDraft(drafts[0]);
            var results = drafts.Select(d => new Candidate(d, d.Results[d.Plan.Steps[d.Index].Id], d.Index, stage.Points)).ToArray();
            await ShowComparison(3, results);
        }
        catch (Exception ex) { Say(ex.Message, true); }
    }
}
