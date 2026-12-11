using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed class WorkspaceSettingsDialog : Form
{
    private readonly TextBox _root = new() { Dock = DockStyle.Fill, AccessibleName = "全局工作目录" };
    private readonly TextBox _projects = new() { Dock = DockStyle.Fill, AccessibleName = "自定义项目目录" };
    private readonly TextBox _standalone = new() { Dock = DockStyle.Fill, AccessibleName = "自定义独立工具目录" };
    private readonly CheckBox _automatic = new() { Text = "自动保存到对应目录", AutoSize = true };

    public WorkspaceSettingsDialog()
    {
        Text = "工作目录设置";
        ClientSize = new Size(900, 510);
        MinimumSize = new Size(535, 325);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;

        var service = new GlobalWorkspaceService();
        var settings = service.Load();
        string defaultRoot = GlobalWorkspaceService.DefaultRoot;
        _root.Text = settings.Root.Length == 0 ? defaultRoot : settings.Root;
        _projects.Text = settings.ProjectsDirectory;
        _standalone.Text = settings.StandaloneDirectory;
        _automatic.Checked = settings.AutomaticOutput;

        var body = new Panel { AutoScroll = true, BackColor = UiTheme.Surface };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top, ColumnCount = 3, RowCount = 8, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12), Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        AddRow("全局工作目录", _root, 0, true);
        AddRow("项目目录（可选）", _projects, 2, false);
        AddRow("独立工具目录（可选）", _standalone, 4, false);
        layout.Controls.Add(_automatic, 0, 6);
        layout.SetColumnSpan(_automatic, 3);
        _automatic.Margin = new Padding(0, 11, 0, 3);
        var note = UiComponents.HelpLabel(
            $"默认目录为 {defaultRoot}。项目和独立工具目录留空时沿用全局目录。\r\n" +
            "以后可在“工作目录设置”中修改。");
        layout.Controls.Add(note, 0, 7);
        layout.SetColumnSpan(note, 3);
        body.Controls.Add(layout);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 8, 0, 0) };
        var save = UiComponents.Button(settings.Root.Length == 0 ? "开始使用" : "保存设置", (_, _) =>
        {
            try
            {
                service.Save(new() { Root = _root.Text.Trim(), ProjectsDirectory = _projects.Text.Trim(),
                    StandaloneDirectory = _standalone.Text.Trim(), AutomaticOutput = _automatic.Checked });
                service.EnsureDefaultLibrary();
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }, UiButtonRole.Primary);
        var skip = UiComponents.Button("跳过自定义项", (_, _) =>
        {
            _projects.Clear();
            _standalone.Clear();
            save.PerformClick();
        });
        var cancel = UiComponents.Button("取消", (_, _) => { }, UiButtonRole.Subtle);
        cancel.DialogResult = DialogResult.Cancel;
        buttons.Controls.AddRange([save, skip, cancel]);
        UiComponents.SetDialogContent(this, body, buttons, new Padding(12));
        UiComponents.WrapDialogText(layout, note);

        _root.TextChanged += (_, _) => RefreshInheritedPaths();
        RefreshInheritedPaths();
        AcceptButton = save;
        CancelButton = cancel;
        UiTheme.Apply(this);
        Shown += (_, _) => { _root.Focus(); _root.Select(0, 0); };

        void RefreshInheritedPaths()
        {
            string root = string.IsNullOrWhiteSpace(_root.Text) ? defaultRoot : _root.Text.Trim();
            _projects.PlaceholderText = Path.Combine(root, "项目");
            _standalone.PlaceholderText = Path.Combine(root, "临时任务");
        }

        void AddRow(string label, TextBox box, int row, bool global)
        {
            var title = new Label { Text = label, AutoSize = true, Font = UiTheme.BodyBoldFont,
                Margin = new Padding(0, row == 0 ? 0 : 9, 0, 2) };
            layout.Controls.Add(title, 0, row);
            layout.SetColumnSpan(title, 3);
            box.Margin = new Padding(0, 3, 4, 1);
            box.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            layout.Controls.Add(box, 0, row + 1);
            var browse = UiComponents.Button("选择…", (_, _) =>
            {
                using var picker = new FolderBrowserDialog
                {
                    Description = label, UseDescriptionForTitle = true, SelectedPath = box.Text
                };
                if (picker.ShowDialog(this) == DialogResult.OK) box.Text = picker.SelectedPath;
            });
            browse.AccessibleName = "选择" + label;
            layout.Controls.Add(browse, 1, row + 1);
            var reset = UiComponents.Button(global ? "使用默认" : "沿用全局", (_, _) =>
            {
                if (global) box.Text = defaultRoot;
                else box.Clear();
            }, UiButtonRole.Subtle);
            layout.Controls.Add(reset, 2, row + 1);
        }
    }
}
