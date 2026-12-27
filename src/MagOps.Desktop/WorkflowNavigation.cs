
namespace MagOps.Desktop;

/// <summary>Hosts the existing feature pages without presenting a second navigation strip.</summary>
internal sealed class WorkflowPageTabs : TabControl
{
    private const int AdjustTabRectangle = 0x1328; // TCM_ADJUSTRECT

    public WorkflowPageTabs()
    {
        // Single-line overflow creates native arrow buttons above the hidden tab strip.
        Multiline = true;
    }

    public override Rectangle DisplayRectangle => ClientRectangle;

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == AdjustTabRectangle)
        {
            message.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref message);
    }
}

internal sealed class WorkflowNavigation : TableLayoutPanel
{
    private const int RailWidth = 168;
    private const int GroupHeadingHeight = 26;
    private readonly Dictionary<string, CheckBox> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Label> _headings = new(StringComparer.OrdinalIgnoreCase);
    private readonly ColumnStyle _railWidth = new(SizeType.Absolute, 0);
    private readonly TableLayoutPanel _rail;
    private readonly FlowLayoutPanel _compactBar;
    private readonly ComboBox _picker;
    private string _activeFeature = "";
    private bool _syncingPicker;

    public WorkflowNavigation(WorkflowPageTabs pages, Func<string, bool> navigate)
    {
        Name = "workflowNavigation";
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        ColumnCount = 2;
        RowCount = 2;
        ColumnStyles.Add(_railWidth);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var choices = NavigationModel.Current.OrderBy(p => p.Order).ToArray();
        _picker = new ComboBox
        {
            Name = "workflowPicker", AccessibleName = "作业页面",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 240, MaxDropDownItems = 12, Margin = new Padding(6, 0, 0, 0)
        };
        _picker.Items.AddRange(choices.Select(p => new PageChoice(p)).ToArray());
        bool navigatingPicker = false;
        void NavigateFromPicker()
        {
            if (navigatingPicker || _syncingPicker || _picker.SelectedItem is not PageChoice choice || choice.Page.FeatureId == _activeFeature)
                return;
            bool restoreFocus = _picker.ContainsFocus;
            navigatingPicker = true;
            try
            {
                // Closing the dropdown can raise another selection notification.
                if (_picker.DroppedDown) _picker.DroppedDown = false;
                if (!navigate(choice.Page.FeatureId) || _activeFeature != choice.Page.FeatureId)
                    SelectFeature(_activeFeature);
                if (restoreFocus && _picker.CanFocus) _picker.Focus();
            }
            finally { navigatingPicker = false; }
        }
        _picker.SelectionChangeCommitted += (_, _) => NavigateFromPicker();
        _picker.SelectedIndexChanged += (_, _) =>
        {
            if (!_picker.DroppedDown) NavigateFromPicker();
        };
        _compactBar = new FlowLayoutPanel
        {
            Name = "workflowCompactBar",
            Dock = DockStyle.Fill,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty, Padding = new Padding(12, 5, 12, 5),
            BackColor = SystemInformation.HighContrast ? SystemColors.Control : UiTheme.SurfaceMuted
        };
        _compactBar.Controls.Add(new Label
        {
            Text = "作业页面", AutoSize = true, Font = UiTheme.CaptionFont,
            ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : UiTheme.TextSecondary,
            Margin = new Padding(0, 5, 0, 0)
        });
        _compactBar.Controls.Add(_picker);
        Controls.Add(_compactBar, 0, 0);
        SetColumnSpan(_compactBar, 2);

        _rail = new TableLayoutPanel
        {
            Name = "workflowRail", AccessibleName = "作业导航",
            Dock = DockStyle.Fill, ColumnCount = 1,
            Margin = Padding.Empty, Padding = new Padding(11, 12, 13, 12),
            BackColor = SystemInformation.HighContrast ? SystemColors.Control : UiTheme.Surface,
            AutoScroll = true
        };
        _rail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _rail.Paint += (_, e) =>
        {
            if (SystemInformation.HighContrast || _rail.ClientSize.Width == 0) return;
            int edge = _rail.ClientSize.Width - 1;
            using var divider = new Pen(UiTheme.Border);
            e.Graphics.DrawLine(divider, edge, 0, edge, _rail.ClientSize.Height);
        };
        foreach (var group in NavigationModel.Groups.OrderBy(g => g.Order))
        {
            var entries = choices.Where(p => p.GroupId == group.GroupId).ToArray();
            if (entries.Length == 0) continue;
            var heading = new Label
            {
                Name = "navigationGroup." + group.GroupId,
                Text = group.Title, Font = UiTheme.SectionFont,
                AutoSize = true, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 8, 0),
                MinimumSize = new Size(0, GroupHeadingHeight),
                Margin = new Padding(0, _rail.RowCount == 0 ? 0 : 9, 0, 3)
            };
            AddRailRow(heading);
            _headings.Add(group.GroupId, heading);
            foreach (var entry in entries)
            {
                var tab = new CheckBox
                {
                    Name = "navigate." + entry.FeatureId,
                    AccessibleName = entry.Title,
                    Text = entry.Title,
                    Appearance = Appearance.Button,
                    AutoCheck = false,
                    AutoSize = true,
                    MinimumSize = new Size(0, UiTheme.ButtonHeight),
                    TextAlign = ContentAlignment.MiddleLeft,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(13, 0, 0, 2),
                    Padding = new Padding(12, 0, 8, 0)
                };
                tab.Click += (_, _) =>
                {
                    if (entry.FeatureId != _activeFeature) navigate(entry.FeatureId);
                };
                tab.Paint += (_, e) => PaintCurrentIndicator(tab, e.Graphics);
                AddRailRow(tab);
                _pages.Add(entry.FeatureId, tab);
            }
        }
        _rail.RowCount++;
        _rail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(_rail, 0, 1);

        pages.Dock = DockStyle.Fill;
        pages.Margin = Padding.Empty;
        pages.TabStop = false;
        Controls.Add(pages, 1, 1);
        SelectFeature("");
        UpdateNavigationLayout();
    }

    public void SelectFeature(string featureId)
    {
        _activeFeature = featureId;
        string? activeGroup = null;
        for (int index = 0; index < _picker.Items.Count; index++)
        {
            if (_picker.Items[index] is not PageChoice choice ||
                !choice.Page.FeatureId.Equals(featureId, StringComparison.OrdinalIgnoreCase)) continue;
            activeGroup = choice.Page.GroupId;
            _syncingPicker = true;
            try { _picker.SelectedIndex = index; }
            finally { _syncingPicker = false; }
            break;
        }

        bool highContrast = SystemInformation.HighContrast;
        _rail.BackColor = highContrast ? SystemColors.Control : UiTheme.Surface;
        _compactBar.BackColor = highContrast ? SystemColors.Control : UiTheme.SurfaceMuted;
        foreach (var (id, heading) in _headings)
        {
            bool active = id.Equals(activeGroup, StringComparison.OrdinalIgnoreCase);
            if (highContrast)
            {
                heading.BackColor = active ? SystemColors.Highlight : SystemColors.ControlLight;
                heading.ForeColor = active ? SystemColors.HighlightText : SystemColors.ControlText;
            }
            else
            {
                heading.BackColor = active ? UiTheme.AccentSoft : UiTheme.SurfaceMuted;
                heading.ForeColor = active ? UiTheme.AccentHover : UiTheme.TextSecondary;
            }
        }
        foreach (var (id, tab) in _pages)
        {
            bool selected = id.Equals(featureId, StringComparison.OrdinalIgnoreCase);
            tab.Checked = selected;
            tab.Font = selected ? UiTheme.BodyBoldFont : UiTheme.BodyFont;
            tab.FlatStyle = highContrast ? FlatStyle.Standard : FlatStyle.Flat;
            tab.UseVisualStyleBackColor = highContrast;
            tab.FlatAppearance.BorderSize = 0;
            tab.FlatAppearance.CheckedBackColor = UiTheme.AccentSoft;
            tab.FlatAppearance.MouseOverBackColor = selected ? UiTheme.AccentSoft : UiTheme.SurfaceMuted;
            tab.FlatAppearance.MouseDownBackColor = selected ? UiTheme.AccentSoft : UiTheme.Border;
            tab.BackColor = highContrast ? SystemColors.Control : selected ? UiTheme.AccentSoft : UiTheme.Surface;
            tab.ForeColor = highContrast ? SystemColors.ControlText : selected ? UiTheme.AccentHover : UiTheme.TextPrimary;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FitRailItems();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (_rail is not null) UpdateNavigationLayout();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitRailItems();
        UpdateNavigationLayout();
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        if (_rail is not null) SelectFeature(_activeFeature);
    }

    private void UpdateNavigationLayout()
    {
        bool showRail = ClientSize.Width >= LogicalToDeviceUnits(1030) &&
                        ClientSize.Height >= LogicalToDeviceUnits(590);
        int width = showRail ? LogicalToDeviceUnits(RailWidth) : 0;
        if (_railWidth.Width == width && _rail.Visible == showRail && _compactBar.Visible != showRail)
            return;

        // Preserve keyboard position when the focused navigation surface is hidden.
        // Leave focus on page inputs and the project bar when they already own it.
        Control? nextFocus = null;
        if (showRail && _compactBar.ContainsFocus && _pages.TryGetValue(_activeFeature, out var activeTab))
            nextFocus = activeTab;
        else if (!showRail && _rail.ContainsFocus)
            nextFocus = _picker;

        SuspendLayout();
        _railWidth.Width = width;
        _rail.Visible = showRail;
        _compactBar.Visible = !showRail;
        ResumeLayout();
        if (nextFocus is { CanFocus: true })
            nextFocus.Focus();
    }

    private void FitRailItems()
    {
        if (_rail is null) return;
        int height = LogicalToDeviceUnits(UiTheme.ButtonHeight);
        int headingHeight = LogicalToDeviceUnits(GroupHeadingHeight);
        _rail.SuspendLayout();
        foreach (Label heading in _headings.Values)
            heading.MinimumSize = new Size(0, headingHeight);
        foreach (CheckBox item in _pages.Values)
            item.MinimumSize = new Size(0, height);
        _rail.ResumeLayout(true);
    }

    private static void PaintCurrentIndicator(CheckBox tab, Graphics graphics)
    {
        if (!tab.Checked || SystemInformation.HighContrast)
            return;
        int inset = tab.LogicalToDeviceUnits(6);
        int height = tab.ClientSize.Height - 2 * inset;
        if (height <= 0)
            return;
        using var marker = new SolidBrush(UiTheme.Accent);
        graphics.FillRectangle(marker, 0, inset, tab.LogicalToDeviceUnits(4), height);
    }

    private void AddRailRow(Control control)
    {
        int row = _rail.RowCount++;
        _rail.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _rail.Controls.Add(control, 0, row);
    }

    private sealed record PageChoice(NavigationFeatureDefinition Page)
    {
        public override string ToString() => $"{Page.GroupTitle} / {Page.Title}";
    }
}
