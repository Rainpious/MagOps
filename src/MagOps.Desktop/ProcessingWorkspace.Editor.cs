using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingWorkspace
{
    private sealed record Link(string? Id, string Text)
    {
        public override string ToString() => Text;
    }
    private sealed record FieldRow(Label Title, Control? Editor = null, Label? Help = null, bool Heading = false, Button? Browse = null);
    private readonly List<FieldRow> _rows = [];
    private readonly Dictionary<string, Control> _fields = [];
    private ComboBox? _from;
    private bool _pending;
    private bool HasReferenceGrid => _fields.TryGetValue("sourceGrd", out var path) && !string.IsNullOrWhiteSpace(path.Text.Trim().Trim('"'));

    private void SetInterpolationAvailability()
    {
        if (!_fields.ContainsKey("sourceGrd")) return;
        bool reference = HasReferenceGrid;
        foreach (var (key, field) in _fields)
            if (key is not ("sourceGrd" or "protectedRows"))
                field.Enabled = !reference || key == "holdoutLines" && !string.IsNullOrWhiteSpace(field.Text);
    }

    private void Availability()
    {
        bool ready = _draft is not null;
        bool editing = ready && !Busy;
        bool canEdit = editing && !_pending;
        bool item = canEdit && Current.Index > 0;
        bool allowed = canEdit && _projectionConfirmed;
        bool valid = allowed && Selected.Enabled && Node.Error.Length == 0;
        _planPicker.Enabled = _flow.Enabled = _editor.Enabled = editing;
        _buttons["open"].Enabled = !Busy;
        _buttons["cancel"].Visible = _progress.Visible = Busy;
        _buttons["cancel"].Enabled = Busy && !_operation!.IsCancellationRequested;
        _buttons["options"].Text = ready && !_projectionConfirmed ? "确认投影" : "成图设置";
        _buttons["toggle"].Text = ready && !Selected.Enabled ? "启用" : "停用";
        foreach (string name in new[] { "clone", "save", "history", "options", "reset", "add" }) _buttons[name].Enabled = canEdit;
        _buttons["undo"].Enabled = editing && (_pending || Current.Undo.Count > 0);
        _buttons["through"].Enabled = _buttons["single"].Enabled = valid;
        _buttons["run"].Enabled = allowed && _nodes.All(n => n.Error.Length == 0);
        _buttons["export"].Enabled = canEdit;
        _buttons["up"].Enabled = item && Current.Index > 1;
        _buttons["down"].Enabled = item && Current.Index + 1 < Plan.Steps.Count;
        _buttons["remove"].Enabled = _buttons["duplicate"].Enabled = _buttons["toggle"].Enabled = item;
        _buttons["defaults"].Enabled = editing;
        _buttons["apply"].Enabled = editing && _pending;
        _buttons["grid"].Enabled = allowed && Result is { IsGrid: false };
        _buttons["select"].Enabled = editing && _tab == 0 && _canvas.CanSelectSamples;
        _buttons["select"].Text = _canvas.BoxMode ? "结束框选" : "框选测点";
        for (int i = 0; i < Tabs.Length; i++) _buttons["tab" + i].Enabled = editing && !_pending;
        foreach (var key in new[] { "minus", "plus", "home" })
        {
            _buttons[key].Enabled = _tab != 4 && _canvas.HasImage;
            _buttons[key].Visible = _tab != 4;
        }
        _zoom.Visible = _tab != 4;
        _buttons["scope"].Visible = _buttons["seams"].Visible = _tab == 4;
        _buttons["scope"].Enabled = _buttons["seams"].Enabled = _tab == 4 && valid && IsSeamPoint(Result) && Current.Origins.ContainsKey(Selected.Id);
        string? primary = !ready ? "open" : _pending ? "apply" : !_projectionConfirmed ? "options" : "run";
        foreach (string key in new[] { "open", "options", "apply", "run" })
        {
            bool active = key == primary && _buttons[key].Enabled;
            UiComponents.SetButtonRole(_buttons[key], active ? UiButtonRole.Primary : UiButtonRole.Neutral);
            _buttons[key].Font = Face(13, active);
        }
        var select = _buttons["select"];
        select.AccessibleName = select.Text;
        UiTheme.ApplyButton(select, UiButtonRole.Neutral);
        if (_canvas.BoxMode && !SystemInformation.HighContrast)
        {
            select.BackColor = UiTheme.AccentSoft;
            select.FlatAppearance.BorderColor = UiTheme.BorderStrong;
        }
        StyleTabs();
    }

    private Label EditorLabel(string text, Color? colour = null)
    {
        var label = new Label { UseMnemonic = false, Text = text, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : colour ?? UiTheme.TextPrimary };
        _editor.Controls.Add(label);
        return label;
    }

    private void Inspect()
    {
        _editor.SuspendLayout();
        try
        {
            _pending = false;
            _editor.AutoScrollPosition = Point.Empty;
            _rows.Clear();
            _fields.Clear();
            _from = null;
            while (_editor.Controls.Count > 0)
            {
                var child = _editor.Controls[^1];
                _tips.SetToolTip(child, null);
                child.Dispose();
            }
            var tool = ProcessingCatalog.Get(Selected.Tool);
            bool sampled = _nodes[0].Channel == "GridSampledRmiNt";
            _editorTitle.Text = $"步骤参数    {Current.Index + 1:00}  /  {Node.Label}";
            _editorState.Text = !Selected.Enabled ? "已停用 · 不参与本次运行" : Node.Error.Length > 0
                ? "待调整 · 请先核对输入与参数" : $"{(Node.IsGrid ? "网格" : "测点")}   ·   {Result?.Channel ?? Node.Channel}   {Result?.Unit ?? Node.Unit}";
            _editorState.ForeColor = Node.Error.Length == 0 ? UiTheme.Accent : UiTheme.Danger;
            _tips.SetToolTip(_editorState, _editorState.Text);
            void Note(string text, Color? tone = null, bool heading = false)
            {
                if (!string.IsNullOrWhiteSpace(text)) _rows.Add(new(EditorLabel(text, tone ?? UiTheme.TextSecondary), Heading: heading));
            }
            Note(Node.Error, UiTheme.Danger);
            if (Selected.Tool == "import" && _quantityWarning.Visible)
            {
                var warning = EditorLabel("请核对 rigai 的含义。" + (Node.Error.Length == 0 ? "当前按站差计算。" : "") +
                    "历史表若存的是回采值，请选「网格回采异常」，应用后按当前通道新建流程。", UiTheme.Warning);
                if (!SystemInformation.HighContrast) warning.BackColor = UiTheme.WarningSoft;
                _rows.Add(new(warning, Heading: true));
            }
            else Note(Node.Warning, UiTheme.Warning);
            if (Result is { } applied && Trace(Current, applied).Summary is { Length: > 0 } summary)
                Note(summary, UiTheme.Accent, true);
            if (Current.Index > 0)
            {
                _from = new ComboBox { Name = "processing.inputStep", AccessibleName = "输入来源",
                    DropDownStyle = ComboBoxStyle.DropDownList, DropDownWidth = U(320) };
                int parent = IndexOf(Node.SourceId);
                _from.Items.Add(new Link(null, Selected.SourceId is null && parent >= 0 ? "自动 · " + StepLabel(parent) : "自动选择"));
                for (int i = 0; i < _nodes.Length; i++)
                {
                    if (i == Current.Index) continue;
                    var n = _nodes[i];
                    _from.Items.Add(new Link(n.StepId, StepLabel(i) + (!Plan.Steps[i].Enabled ? "（停用）" : n.IsGrid ? " · 网格" : " · 测点")));
                }
                if (Selected.SourceId is not null && !_from.Items.Cast<Link>().Any(v => v.Id == Selected.SourceId))
                    _from.Items.Add(new Link(Selected.SourceId, "已移除 · 请重新选择"));
                _from.SelectedItem = _from.Items.Cast<Link>().Single(v => v.Id == Selected.SourceId);
                _tips.SetToolTip(_from, _from.Text);
                _from.SelectedIndexChanged += ParameterChanged;
                _editor.Controls.Add(_from);
                _rows.Add(new(EditorLabel("输入来源"), _from));
            }
            Note(sampled && Selected.Tool == "grid"
                ? "核验配套母网格后沿用原始节点。未选母网格时仅供试算，不能采用或正式导图。"
                : tool.Description);
            if (Selected.Tool == "import")
            {
                var src = Session.Source;
                foreach (string warning in src.Warnings)
                    if (!warning.Contains("请确认 rigai", StringComparison.OrdinalIgnoreCase) &&
                        (!warning.Contains("明确 rigai", StringComparison.OrdinalIgnoreCase) || _quantityWarning.Visible))
                        Note(warning, UiTheme.Warning);
                if (!_projectionConfirmed) Note("请在「确认投影」中核实坐标后再运行。", UiTheme.Warning);
            }
            foreach (var p in tool.Parameters)
            {
                if (p.Key == "sourceGrd" && !sampled && string.IsNullOrEmpty(Selected.Parameters.GetValueOrDefault(p.Key))) continue;
                if (sampled && Selected.Tool == "grid" && p.Key == "spacing") Note("插值试算（引用母网格时跳过）", UiTheme.Accent, true);
                if (sampled && Selected.Tool == "grid" && p.Key == "protectedRows") Note("弱异常核验", UiTheme.Accent, true);
                if (p.Key == "lines") Note("作用范围与保护", UiTheme.Accent, true);
                if (p.Key == "maxHeightM") Note("质量控制", UiTheme.Accent, true);
                if (p.Key == "azimuth" && ProcessingCatalog.IsCleaning(Selected.Tool)) Note("测线匹配", UiTheme.Accent, true);
                string current = Selected.Parameters.GetValueOrDefault(p.Key, p.Default);
                string[]? choices = p.Choices;
                if (Selected.Tool == "import" && p.Key is "field" or "altitudeField")
                    choices = ["自动", .. (p.Key == "field" ? Session.Source.Fields : Session.Source.Columns).Distinct(StringComparer.OrdinalIgnoreCase)];
                Control control;
                if (choices is not null)
                {
                    var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DropDownWidth = U(285) };
                    combo.Items.AddRange(choices);
                    if (!combo.Items.Contains(current)) combo.Items.Add(current);
                    combo.SelectedItem = current;
                    combo.SelectedIndexChanged += ParameterChanged;
                    control = combo;
                }
                else
                {
                    var box = new TextBox { Text = current, PlaceholderText = p.Default };
                    box.TextChanged += ParameterChanged;
                    control = box;
                }
                control.Name = "processing.param." + p.Key;
                control.AccessibleName = p.Label;
                _editor.Controls.Add(control);
                _fields[p.Key] = control;
                if (p.Hint.Length > 0) _tips.SetToolTip(control, p.Hint);
                Button? browse = p.Key == "sourceGrd" && control is TextBox pathBox ? GridBrowser(pathBox) : null;
                _rows.Add(new(EditorLabel(p.Label), control, p.Hint.Length > 0 ? EditorLabel(p.Hint, UiTheme.TextSecondary) : null,
                    Browse: browse));
            }
            if (Selected.Tool == "import")
            {
                var rebuild = UiComponents.Button("按当前通道新建流程", (_, _) => RebuildForChannel());
                rebuild.AutoSize = false;
                rebuild.Name = "processing.rebuild";
                _editor.Controls.Add(rebuild);
                _rows.Add(new(EditorLabel("模板"), rebuild));
                var trials = UiComponents.Button("新建四组试算…", (_, _) => _ = NewTrials());
                trials.Name = "processing.newTrials";
                trials.AutoSize = false;
                _editor.Controls.Add(trials);
                _rows.Add(new(EditorLabel("基准对照"), trials));
                var src = Session.Source;
                Note("输入核验", UiTheme.Accent, true);
                Note(src.Projection.Summary);
                Note(src.Projection.Comparison);
                Note(src.Projection.Note, UiTheme.Warning);
                Note("字段对应", UiTheme.Accent, true);
                foreach (var mapping in src.Channels) Note($"{mapping.Key}   ·   {mapping.Value}");
                Note(src.Csv);
            }
            if (Result is { } result)
            {
                if (result.ReviewOnly) Note("仅供试算，不能采用或正式导图。", UiTheme.Warning, true);
                Note(result.Reused ? "已复用上游一致的成果" : "本步结果", UiTheme.Success, true);
                foreach (var warning in result.Warnings) Note(warning, UiTheme.Warning);
                if (result.IsGrid && result.Statistics.ContainsKey(SegmentCounts))
                {
                    Note("保护段复核", UiTheme.Accent, true);
                    foreach (string key in ProfileMeasures)
                        if (result.Statistics.TryGetValue(key, out var value)) Note($"{key}   ·   {value}");
                    Note("线号、原数据行和峰谷位移详见「质量统计」。");
                }
                else
                {
                    static bool Protected(string key) => key.Contains("保护") || key.Contains("弱异常") || key.Contains("极性");
                    int shown = 0;
                    foreach (var pair in result.Statistics.OrderByDescending(p => Protected(p.Key)))
                    {
                        if (shown >= 5 && !Protected(pair.Key)) break;
                        Note($"{pair.Key}   ·   {pair.Value}");
                        shown++;
                    }
                    if (result.Statistics.Count > shown) Note("完整指标见「质量统计」。");
                }
            }
            SetInterpolationAvailability();
            ArrangeEditor();
        }
        finally { _editor.ResumeLayout(); }
    }

    private Button GridBrowser(TextBox box)
    {
        void BrowseFile()
        {
            try
            {
                using var picker = new OpenFileDialog
                {
                    Title = "选择回采母网格或仅含一个 GRD 的 ZIP",
                    Filter = "回采母网格|*.grd;*.zip|Oasis 网格|*.grd|压缩包|*.zip",
                    InitialDirectory = Path.GetDirectoryName(Session.Source.Csv) ?? "",
                    RestoreDirectory = true
                };
                FileInteractions.For(this, "processing_oasis").Prepare(picker, box.Text.Trim().Trim('"'));
                if (picker.ShowDialog(this) == DialogResult.OK) box.Text = picker.FileName;
            }
            catch (Exception ex) { Say(ex.Message, true); }
        }
        var browse = UiComponents.Button("浏览…", (_, _) => BrowseFile());
        browse.AutoSize = false;
        browse.Name = "processing.browseSourceGrd";
        browse.AccessibleName = "选择配套 GRD 或 ZIP";
        _editor.Controls.Add(browse);
        box.PlaceholderText = "拖入 GRD / ZIP 或双击选择";
        box.DoubleClick += (_, _) => BrowseFile();
        void UpdatePath() => _tips.SetToolTip(box, box.TextLength == 0 ? box.PlaceholderText : box.Text);
        box.TextChanged += (_, _) => UpdatePath();
        UpdatePath();
        FileDropSupport.EnableSingle(box, path => box.Text = path,
            path => Path.GetExtension(path).ToLowerInvariant() is ".grd" or ".zip",
            () => !Busy, _ => Say("请选择一个 GRD 或仅含一个 GRD 的 ZIP。", true));
        return browse;
    }

    private void ArrangeEditor()
    {
        if (_rows.Count == 0) return;
        _editor.SuspendLayout();
        try
        {
            int first = -_editor.AutoScrollPosition.Y;
            _editor.AutoScrollPosition = Point.Empty;
            int width = Math.Max(U(200), _editor.Width - SystemInformation.VerticalScrollBarWidth - U(5));
            int left = Math.Min(U(119), (int)(width * .44)), y = 0;
            int Measure(Label label, int w) => TextRenderer.MeasureText(label.Text, label.Font,
                new Size(w - U(2), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + U(5);
            foreach (var row in _rows)
            {
                if (row.Editor is null)
                {
                    row.Title.Font = Face(row.Heading ? 14 : 13, row.Heading);
                    int h = Measure(row.Title, width);
                    if (row.Heading) y += U(6);
                    row.Title.SetBounds(0, y, width, h);
                    y += h + U(row.Heading ? 5 : 7);
                    continue;
                }
                row.Title.Font = Face(13);
                row.Editor.Font = Face(13);
                int editorHeight = row.Editor is Button ? Math.Max(row.Editor.MinimumSize.Height, U(34)) : row.Editor.PreferredSize.Height;
                int separator = row.Editor == _from ? U(68) : left;
                if (row.Editor is Button)
                    separator = Math.Min(separator, Math.Max(U(70), width - U(150)));
                int height = Math.Max(U(30), Math.Max(editorHeight, Measure(row.Title, separator - U(3))));
                if (row.Browse is { } file)
                {
                    file.Font = Face(13);
                    int h = Math.Max(file.MinimumSize.Height, U(34));
                    row.Title.SetBounds(0, y, width - U(86), h);
                    file.SetBounds(width - U(80), y, U(80), h);
                    y += h + U(5);
                    row.Editor.SetBounds(0, y, width, editorHeight);
                }
                else
                {
                    row.Title.SetBounds(0, y, separator - U(3), height);
                    row.Editor.SetBounds(separator, y + (height - editorHeight) / 2, width - separator, editorHeight);
                }
                y += height;
                if (row.Help is not null)
                {
                    row.Help.Font = Face(12);
                    int h = Measure(row.Help, width);
                    row.Help.SetBounds(0, y, width, h);
                    y += h;
                }
                y += U(10);
            }
            _editor.AutoScrollMinSize = new Size(0, y);
            _editor.AutoScrollPosition = new Point(0, first);
        }
        finally { _editor.ResumeLayout(); }
    }

    private void ParameterChanged(object? sender, EventArgs e)
    {
        if (_binding || _draft is null) return;
        SetInterpolationAvailability();
        if (sender == _from && _from is not null) _tips.SetToolTip(_from, _from.Text);
        _pending = (_from?.SelectedItem as Link)?.Id != Selected.SourceId ||
            _fields.Any(kv => kv.Value.Text.Trim() != Selected.Parameters.GetValueOrDefault(kv.Key,
                ProcessingCatalog.Get(Selected.Tool).Parameters.First(p => p.Key == kv.Key).Default));
        _editorState.Text = _pending ? "尚未应用 · 应用参数后再运行" : (Result?.Channel ?? Node.Channel) + "  " + (Result?.Unit ?? Node.Unit);
        _editorState.ForeColor = _pending ? UiTheme.Warning : UiTheme.Accent;
        Availability();
    }

    private bool LeaveEditor()
    {
        if (!_pending) return true;
        if (MessageBox.Show(this, "当前参数尚未应用。要放弃这些调整并继续吗？", "未应用的参数",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return false;
        Inspect();
        Availability();
        return true;
    }

    private void RestoreParameters()
    {
        var defaults = ProcessingCatalog.Create(Selected.Tool);
        ApplyOptions(defaults, Current.Options);
        if (defaults.Tool == "import") defaults.Parameters["field"] = Session.Source.Field;
        _binding = true;
        try
        {
            foreach (var p in defaults.Parameters)
            {
                if (!_fields.TryGetValue(p.Key, out var field)) continue;
                if (field is ComboBox picker) picker.SelectedItem = p.Value;
                else field.Text = p.Value;
            }
            if (_from is not null) _from.SelectedIndex = 0;
        }
        finally { _binding = false; }
        ParameterChanged(null, EventArgs.Empty);
        Say(_pending ? "已填入默认参数，应用后生效。" : "已是默认参数。");
    }

    private void ApplyParameters()
    {
        if (!_pending) return;
        var plan = Plan.Clone();
        var step = plan.Steps[Current.Index];
        step.SourceId = (_from?.SelectedItem as Link)?.Id;
        foreach (var pair in _fields) step.Parameters[pair.Key] = pair.Key == "sourceGrd"
            ? pair.Value.Text.Trim().Trim('"') : pair.Value.Text.Trim();
        Edit(plan, Current.Index, "已应用参数。依赖本步的结果将在下次执行时重新计算。");
    }

    private void RebuildForChannel()
    {
        try
        {
            if (_pending) { Say("请先应用输入参数，再按当前通道新建流程。", true); return; }
            var input = Plan.Steps[0];
            var recipe = Session.CreatePlan(Current.Template ?? "A", Current.Options,
                input.Parameters.GetValueOrDefault("field"), input.Parameters.GetValueOrDefault("quantity"));
            recipe.Steps[0].Parameters = new(input.Parameters);
            recipe.Name = UniqueName(recipe.Name + " · " + input.Parameters.GetValueOrDefault("field", "新通道"));
            var draft = new Draft(recipe, Current.Options, Current.Template) { Dirty = true };
            _drafts.Add(draft);
            SwitchDraft(draft);
            Say("已按新输入的物理含义生成独立方案。原方案仍可切回。");
            _ = Display(0);
        }
        catch (Exception ex) { Say(ex.Message, true); }
    }
}
