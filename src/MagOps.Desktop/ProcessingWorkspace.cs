using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

/// <summary>Docked workarea page with editable plans and immutable results.</summary>
internal sealed partial class ProcessingWorkspace : UserControl
{
    private string _output;
    private readonly string _area;
    private OasisProjectionMode _projection;
    private readonly Func<string>? _chooseOutput;
    private string _suggestedInput = "";
    private bool _suggestedManual;
    private readonly Action<string, bool>? _onOpened;
    private readonly Action<string>? _onAdopted;
    private readonly Action<string> _reveal;
    private readonly Panel _viewport = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Panel _page = new(), _header = new(), _bar = new(), _left = new(), _middle = new(), _right = new();
    private readonly Panel _editor = new() { AutoScroll = true, Name = "processing.editor" };
    private readonly Label _title = new(), _where = new(), _quantityWarning = new(), _summary = new(), _planLabel = new(), _stepTitle = new(),
        _stepCount = new(), _previewTitle = new(), _editorTitle = new(), _editorState = new(), _zoom = new(),
        _position = new(), _notice = new();
    private readonly ListBox _flow = new() { DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false,
        Name = "processing.steps", AccessibleName = "处理流程", BorderStyle = BorderStyle.None };
    private readonly ComboBox _planPicker = new() { DropDownStyle = ComboBoxStyle.DropDownList,
        Name = "processing.plans", AccessibleName = "当前方案" };
    private readonly ProcessingCanvas _canvas = new() { Name = "processing.chart" };
    private readonly TextBox _statistics = new() { Name = "processing.statistics", AccessibleName = "质量统计",
        ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, Visible = false };
    private readonly ProgressBar _progress = new() { Style = ProgressBarStyle.Marquee, Visible = false, MarqueeAnimationSpeed = 25 };
    private readonly ToolTip _tips = new() { AutoPopDelay = 12000, InitialDelay = 400, ReshowDelay = 150 };
    private readonly Dictionary<string, Button> _buttons = [];
    private readonly Dictionary<(int, bool), Font> _faces = [];
    private static readonly string[] Tabs = ["当前结果", "前后对比", "差值图", "四方案对比", "质量统计"];
    private double _scale = 1;
    private int _tab;
    private bool _expanded, _sizing, _binding;
    private CancellationTokenSource? _operation;
    private bool Busy => _operation is not null;
    private int U(double value) => (int)Math.Round(_scale * value);

    internal ProcessingWorkspace(string output, string area, string input, OasisProjectionMode projection, bool manual,
        Action<string, bool>? onOpened = null, Action<string>? onAdopted = null, Action<string>? reveal = null,
        Func<CancellationToken, string>? findInitialInput = null, Func<string>? chooseOutput = null)
    {
        _output = output;
        _chooseOutput = chooseOutput;
        _area = area;
        _projection = projection;
        _onOpened = onOpened;
        _onAdopted = onAdopted;
        _reveal = reveal ?? OpenDirectory;
        AccessibleName = "数据处理与成图";
        Name = "processing.workspace";
        AutoScaleMode = AutoScaleMode.None;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Font = UiTheme.BodyFont;
        Controls.Add(_viewport);
        _viewport.Controls.Add(_page);
        _page.BackColor = SystemInformation.HighContrast ? SystemColors.Control : UiTheme.Workspace;
        _page.Controls.AddRange([_header, _bar, _left, _middle, _right, _progress, _notice]);
        foreach (var card in new[] { _bar, _left, _middle, _right, _editor })
            card.BackColor = SystemInformation.HighContrast ? SystemColors.Window : UiTheme.Surface;
        _header.BackColor = SystemInformation.HighContrast ? SystemColors.Window : UiTheme.Surface;
        Caption(_header, _title, "数据处理与成图", UiTheme.TextPrimary);
        Caption(_header, _where, area.Length > 0 ? "工区  ·  " + area : "独立文件", UiTheme.Accent);
        Caption(_header, _quantityWarning, "rigai 按站差计算  ·  核对通道", UiTheme.Warning);
        _quantityWarning.Name = "processing.rigaiWarning";
        _quantityWarning.Visible = false;
        _quantityWarning.Cursor = Cursors.Hand;
        _quantityWarning.Click += (_, _) =>
        {
            if (Busy || _draft is null) return;
            if (_expanded) Expand();
            _flow.SelectedIndex = 0;
            if (Current.Index == 0 && _fields.TryGetValue("quantity", out var field)) field.Focus();
        };
        _tips.SetToolTip(_quantityWarning, "历史 rigai 若存的是网格回采值，请在输入测点中选择「网格回采异常」，再按当前通道新建流程。");
        Caption(_header, _summary, "未打开输入", UiTheme.TextSecondary);
        _summary.TextAlign = ContentAlignment.MiddleRight;
        _tips.SetToolTip(_where, "工作目录  " + output);
        Caption(_bar, _planLabel, "方案");
        _bar.Controls.Add(_planPicker);
        Command(_bar, "open", "打开测点表…", Browse, hint: "选择分线 CSV / CSV.GZ，也可直接拖入工作台。");
        Command(_bar, "clone", "复制方案", ClonePlan);
        Command(_bar, "save", "保存", () => _ = SaveVersion(), hint: "保存一个新的方案版本（Ctrl+S）。");
        Command(_bar, "undo", "撤销", Undo, hint: "Ctrl+Z 撤销，Ctrl+Y 重做本方案最近一次编辑。");
        Command(_bar, "history", "历史", () => _ = History(), hint: "载入方案版本、查看试算和已采用的批次。");
        Command(_bar, "options", "成图设置", EditOptions, hint: "投影确认、Oasis 路径、成图参数、图件色标与显示倍率。");
        Command(_bar, "through", "执行至选中", () => _ = Execute(ProcessingRunMode.Through));
        Command(_bar, "run", "全部运行", () => _ = Execute(ProcessingRunMode.All), UiButtonRole.Primary,
            "运行全部已启用的步骤，不自动导出图件。");
        Command(_bar, "export", "导出…", ExportMenu, hint: "生成待复核图件、导出本步成果、保存当前预览或采用批次。");
        _planPicker.SelectedIndexChanged += (_, _) => SelectPlan();
        _planPicker.DropDown += (_, _) => _planPicker.DropDownWidth = Math.Max(_planPicker.Width, U(310));
        Caption(_left, _stepTitle, "处理流程");
        Caption(_left, _stepCount, "", UiTheme.TextSecondary);
        Command(_left, "add", "＋ 添加步骤", AddStep, hint: "在选中步骤之后插入。");
        _left.Controls.Add(_flow);
        _flow.DrawItem += DrawStep;
        _flow.SelectedIndexChanged += (_, _) => SelectStep();
        _flow.DoubleClick += (_, _) => { if (_buttons["through"].Enabled) _ = Execute(ProcessingRunMode.Through); };
        _flow.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode is Keys.Up or Keys.Down) { MoveStep(e.KeyCode == Keys.Up ? -1 : 1); e.Handled = true; }
            if (e.KeyCode == Keys.Delete) { RemoveStep(); e.Handled = true; }
        };
        Command(_left, "up", "↑ 上移", () => MoveStep(-1));
        Command(_left, "down", "↓ 下移", () => MoveStep(1));
        Command(_left, "toggle", "停用", ToggleStep);
        Command(_left, "duplicate", "复制", DuplicateStep);
        Command(_left, "remove", "移除", RemoveStep, hint: "可撤销。引用此步的分支将提示重新选择输入。");
        Command(_left, "reset", "还原", ResetPlan, hint: "还原为本版本载入时的参数与顺序，可撤销。");
        Caption(_middle, _previewTitle, "成图预览");
        Command(_middle, "select", "框选测点", ToggleBox, hint: "打开后点选或拖框，也可按住 Shift 拖动。可回填保护行、作用测线或单一连续段。");
        _canvas.SamplesSelected += SampleMenu;
        Command(_middle, "grid", "临时网格", () => _ = PreviewSingle(), hint: "用当前成图参数临时网格化，不写回测点。");
        Command(_middle, "expand", "放大预览", Expand);
        for (int i = 0; i < Tabs.Length; i++)
        {
            int tab = i;
            Command(_middle, "tab" + tab, Tabs[tab], () =>
            {
                if (tab is 0 or 4) DescribeSelection();
                _ = Display(tab);
            });
        }
        _middle.Controls.AddRange([_canvas, _statistics]);
        Caption(_middle, _position, "滚轮缩放，拖动平移", UiTheme.TextSecondary);
        Caption(_middle, _zoom, "100%", UiTheme.TextSecondary);
        _zoom.TextAlign = ContentAlignment.MiddleCenter;
        _canvas.Magnification += text => _zoom.Text = text;
        _canvas.Readout += text =>
        {
            _position.Text = text.Length == 0 ? "滚轮缩放，拖动平移  ·  GN 格网北" : text;
            _tips.SetToolTip(_position, _position.Text);
        };
        Command(_middle, "minus", "−", () => _canvas.Zoom(.8), hint: "缩小");
        Command(_middle, "plus", "＋", () => _canvas.Zoom(1.25), hint: "放大");
        Command(_middle, "home", "复位", () => _canvas.Zoom(0));
        Command(_middle, "scope", "作用范围…", ShowScope, hint: "核实本步留出、历史留出、保护、掩膜和实际改值。");
        Command(_middle, "seams", "接缝复核…", ShowSeams, hint: "选择已运行的测点步骤，比较两个原始测段。只读，不改值。");
        Caption(_right, _editorTitle, "步骤参数");
        Caption(_right, _editorState, "", UiTheme.TextSecondary);
        _right.Controls.Add(_editor);
        Command(_right, "defaults", "恢复默认", RestoreParameters);
        Command(_right, "apply", "应用参数", () => ApplyParameters());
        Command(_right, "single", "仅运行此步", () => _ = Execute(ProcessingRunMode.Single),
            hint: "仅使用已生成且有效的上游结果。缺少输入时请执行至选中。");
        Caption(_page, _notice, "", UiTheme.Accent);
        _notice.Cursor = Cursors.Hand;
        _notice.Name = "processing.status";
        _notice.Click += (_, _) => Details("工作台消息", _notice.Text);
        Command(_page, "cancel", "取消运行", CancelOperation, UiButtonRole.Danger);
        _viewport.Resize += (_, _) => Arrange();
        VisibleChanged += (_, _) => { if (Visible) Arrange(); };
        DpiChangedAfterParent += (_, _) => Arrange();
        FileDropSupport.EnableSingle(this, path => _ = OpenInput(path, manual: true), OasisSurveyInput.IsSurveyFile,
            onError: _ => Say("请拖入一份分线成果 CSV 或 CSV.GZ。", true));
        bool initialized = false;
        Load += async (_, _) =>
        {
            Arrange();
            if (initialized) return;
            initialized = true;
            await UseInput(input, manual, projection, findInitialInput);
        };
        UiTheme.Apply(this);
        foreach (string key in new[] { "history", "undo", "reset", "defaults", "home", "expand" })
            UiComponents.SetButtonRole(_buttons[key], UiButtonRole.Subtle);
        for (int i = 0; i < Tabs.Length; i++)
        {
            int index = i;
            var tab = _buttons["tab" + i];
            UiComponents.SetButtonRole(tab, UiButtonRole.Subtle);
            tab.Paint += (_, e) =>
            {
                if (_tab != index) return;
                using var ink = new SolidBrush(SystemInformation.HighContrast ? SystemColors.ControlText : UiTheme.Accent);
                int line = U(3);
                e.Graphics.FillRectangle(ink, 0, tab.Height - line, tab.Width, line);
            };
        }
        // Adjacent sections share square edges and a single hairline.
        foreach (var panel in new[] { _header, _bar, _left, _middle, _right })
        {
            panel.Resize += (_, _) => panel.Invalidate();
            panel.Paint += (_, e) =>
            {
                using var pen = new Pen(SystemInformation.HighContrast ? SystemColors.ControlDark : UiTheme.Border);
                int y = panel == _header || panel == _bar ? panel.Height - 1 : U(47);
                e.Graphics.DrawLine(pen, 0, y, panel.Width, y);
                if (panel == _middle) e.Graphics.DrawLine(pen, 0, U(81), panel.Width, U(81));
            };
        }
        Availability();
        Arrange();
    }

    private void Command(Control parent, string key, string text, Action action,
        UiButtonRole role = UiButtonRole.Neutral, string hint = "")
    {
        var button = new Button { Text = text, Name = "processing." + key, AccessibleName = text,
            AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty, AutoEllipsis = true };
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (OperationCanceledException) { Say("操作已取消。"); }
            catch (Exception ex) { Say(ex.Message, true); }
        };
        _buttons[key] = button;
        UiComponents.SetButtonRole(button, role);
        if (hint.Length != 0) _tips.SetToolTip(button, hint);
        parent.Controls.Add(button);
    }

    private static void Caption(Control parent, Label label, string text, Color? colour = null)
    {
        label.Text = text;
        label.UseMnemonic = false;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.AutoEllipsis = true;
        label.ForeColor = SystemInformation.HighContrast
            ? (parent.BackColor == SystemColors.Highlight ? SystemColors.HighlightText : SystemColors.WindowText)
            : colour ?? UiTheme.TextPrimary;
        if (label.Parent is null) parent.Controls.Add(label);
    }

    private void Say(string text, bool warning = false)
    {
        if (IsDisposed || Disposing) return;
        _notice.Text = text;
        _notice.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : warning ? UiTheme.Danger : UiTheme.Accent;
        _tips.SetToolTip(_notice, text + Environment.NewLine + "单击查看完整消息。");
    }

    private Font Face(int pixels = 14, bool bold = false)
    {
        var key = (U(pixels), bold);
        if (!_faces.TryGetValue(key, out var font))
            _faces[key] = font = new Font(UiTheme.BodyFont.FontFamily, key.Item1, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        return font;
    }

    private void Expand()
    {
        _expanded = !_expanded;
        _left.Visible = _right.Visible = !_expanded;
        _buttons["expand"].Text = _expanded ? "返回编辑" : "放大预览";
        Arrange();
    }

    private void Arrange()
    {
        if (_sizing || IsDisposed || _viewport.Width <= 0 || _viewport.Height <= 0) return;
        _sizing = true;
        _page.SuspendLayout();
        try
        {
            double fit = Math.Min(_viewport.Width / 1076d, _viewport.Height / 670d);
            _scale = Math.Min(DeviceDpi / 96d, Math.Max(1, Math.Floor(fit * 10) / 10));
            // The host already reserves space for project and page navigation. At 980 × 700
            // keep the action rows visible and scroll individual lists before the whole page.
            const int minWidth = 948, minHeight = 490;
            bool scroll = _viewport.Width < U(minWidth) || _viewport.Height < U(minHeight);
            if (_viewport.AutoScroll != scroll)
            {
                _viewport.AutoScrollPosition = Point.Empty;
                if (!scroll) _viewport.AutoScrollMinSize = Size.Empty;
                _viewport.AutoScroll = scroll;
                _page.Dock = scroll ? DockStyle.None : DockStyle.Fill;
            }
            int width = Math.Max(minWidth, (int)((_viewport.Width - (_viewport.Height < U(minHeight) ? SystemInformation.VerticalScrollBarWidth : 0)) / _scale));
            int height = Math.Max(minHeight, (int)((_viewport.Height - (_viewport.Width < U(minWidth) ? SystemInformation.HorizontalScrollBarHeight : 0)) / _scale));
            if (scroll)
            {
                _page.Size = new Size(U(width), U(height));
                _viewport.AutoScrollMinSize = _page.Size;
            }
            _page.Font = Face();
            if (!SystemInformation.HighContrast) _flow.BorderStyle = BorderStyle.None;
            _flow.ItemHeight = U(48);
            _canvas.Font = Face(13);
            _statistics.Font = Face();
            _canvas.UiScale = _scale;
            void At(Control c, int x, int y, int w, int h, int size = 0, bool bold = false)
            {
                if (size > 0) c.Font = Face(size, bold);
                c.SetBounds(U(x), U(y), U(w), U(h));
            }
            void Place(string key, int x, int y, int w) => At(_buttons[key], x, y, w, UiTheme.ButtonHeight, 13, UiComponents.GetButtonRole(_buttons[key]) == UiButtonRole.Primary);
            At(_header, 0, 0, width, 46);
            At(_title, 12, 0, 165, 45, 19, true);
            int nameWidth = Math.Min(Math.Clamp(width / 4, 234, 390), width - 738);
            At(_where, 182, 0, nameWidth, _quantityWarning.Visible ? 23 : 45, 14);
            At(_quantityWarning, 182, 22, nameWidth, 23, 12, true);
            At(_summary, 192 + nameWidth, 0, width - 204 - nameWidth, 45, 13);
            At(_bar, 0, 46, width, 52);
            int input = Math.Clamp(154 + (width - 1050) * 2 / 3, 106, 370);
            Place("open", 12, 10, input);
            At(_planLabel, input + 27, 0, 37, 51, 14, true);
            int pick = Math.Min(305, 156 + (width - 1050) / 3);
            At(_planPicker, input + 67, 14, pick, 30, 14);
            int start = input + 76 + pick;
            Place("clone", start, 10, 79);
            Place("save", start + 85, 10, 57);
            Place("undo", start + 148, 10, 57);
            Place("history", start + 211, 10, 57);
            Place("options", start + 274, 10, 79);
            Place("through", width - 281, 10, 98);
            Place("run", width - 177, 10, 84);
            Place("export", width - 87, 10, 75);
            int body = height - 140;
            int compactBy = Math.Max(0, 1050 - width);
            int left = 232 - compactBy / 4;
            int right = Math.Clamp(width / 4, 304 - compactBy / 3, 360);
            At(_left, 6, 104, left, body);
            At(_stepTitle, 12, 5, left - 128, 38, 15, true);
            At(_stepCount, 10, 48, left - 20, 26, 12);
            Place("add", left - 110, 7, 100);
            At(_flow, 8, 75, left - 16, body - 168, 13);
            string[] commands = ["up", "down", "toggle", "duplicate", "remove", "reset"];
            int command = (left - 28) / 3;
            for (int i = 0; i < commands.Length; i++) Place(commands[i], 9 + i % 3 * (command + 5), body - 82 + i / 3 * 39, command);
            int center = _expanded ? width - 12 : width - left - right - 24;
            At(_middle, _expanded ? 6 : left + 12, 104, center, body);
            At(_previewTitle, 12, 5, center - 302, 38, 15, true);
            Place("select", center - 284, 7, 85);
            Place("grid", center - 192, 7, 86);
            Place("expand", center - 99, 7, 88);
            int tabWidth = Math.Min(104, (center - 16) / Tabs.Length);
            for (int i = 0; i < Tabs.Length; i++) Place("tab" + i, 8 + tabWidth * i, 48, tabWidth);
            At(_canvas, 8, 83, center - 16, body - 133);
            At(_statistics, 8, 85, center - 16, body - 137);
            At(_position, 10, body - 44, center - 234, 34, 12);
            Place("minus", center - 187, body - 44, 34);
            At(_zoom, center - 152, body - 44, 54, 34, 12);
            Place("plus", center - 98, body - 44, 34);
            Place("home", center - 60, body - 44, 50);
            Place("scope", center - 210, body - 44, 97);
            Place("seams", center - 107, body - 44, 97);
            At(_right, width - right - 6, 104, right, body);
            At(_editorTitle, 12, 5, right - 24, 38, 15, true);
            At(_editorState, 12, 48, right - 24, 24, 12);
            At(_editor, 10, 74, right - 18, body - 129);
            int action = (right - 32) / 3;
            Place("defaults", 10, body - 45, action);
            Place("apply", 16 + action, body - 45, action);
            Place("single", 22 + 2 * action, body - 45, action);
            At(_notice, 13, height - 35, width - (Busy ? 271 : 26), 34, 13);
            At(_progress, width - 248, height - 26, 139, 9);
            Place("cancel", width - 100, height - 35, 90);
            ArrangeEditor();
        }
        finally { _page.ResumeLayout(); _sizing = false; }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && (Busy || _expanded))
        {
            if (Busy) CancelOperation(); else Expand();
            return true;
        }
        if (!Busy && keyData == (Keys.Control | Keys.S)) { _buttons["save"].PerformClick(); return true; }
        if (!Busy && keyData == (Keys.Control | Keys.Y) && !_pending) { Redo(); return true; }
        if (!Busy && keyData == (Keys.Control | Keys.Z) && (!_pending || ActiveControl is not TextBoxBase))
        { _buttons["undo"].PerformClick(); return true; }
        if (!Busy && keyData == Keys.F5) { _buttons["through"].PerformClick(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _operation?.Cancel();
            _previewOperation?.Cancel();
            _tips.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) foreach (var font in _faces.Values) font.Dispose();
    }
}
