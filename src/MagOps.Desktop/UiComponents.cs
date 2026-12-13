using System.Runtime.CompilerServices;

namespace MagOps.Desktop;

/// <summary>
/// Small reusable WinForms component helpers. These intentionally wrap native
/// controls instead of introducing a third-party UI framework.
/// </summary>
internal static class UiComponents
{
    private sealed class RoleHolder
    {
        public RoleHolder(UiButtonRole role)
        {
            Role = role;
        }

        public UiButtonRole Role { get; }
    }

    private sealed record ButtonMetrics(int LogicalHeight, bool ContrastingFocus);

    private static readonly ConditionalWeakTable<Button, RoleHolder> ButtonRoles = new();
    private static readonly ConditionalWeakTable<Button, ButtonMetrics> ButtonSizes = new();

    public static Button Button(
        string text,
        EventHandler click,
        UiButtonRole role = UiButtonRole.Neutral,
        int minimumWidth = 0,
        int minimumHeight = UiTheme.ButtonHeight,
        bool contrastingFocus = false)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(minimumWidth, minimumHeight),
            Padding = new Padding(8, 2, 8, 2),
            Margin = new Padding(3, 2, 3, 2)
        };
        ButtonSizes.Add(button, new ButtonMetrics(minimumHeight, contrastingFocus));
        button.Click += click;
        SetButtonRole(button, role);
        return button;
    }

    internal static void FitButtonHeight(Button button)
    {
        int logical = ButtonSizes.TryGetValue(button, out var metrics)
            ? Math.Max(UiTheme.ButtonHeight, metrics.LogicalHeight) : UiTheme.ButtonHeight;
        if (!button.AutoSize && metrics is null) return;
        int minimum = button.LogicalToDeviceUnits(logical);
        if (button.MinimumSize.Height < minimum)
            button.MinimumSize = new Size(button.MinimumSize.Width, minimum);
    }

    internal static bool UsesContrastingFocus(Button button) =>
        ButtonSizes.TryGetValue(button, out var metrics) && metrics.ContrastingFocus;

    public static void SetButtonRole(Button button, UiButtonRole role)
    {
        ButtonRoles.Remove(button);
        ButtonRoles.Add(button, new RoleHolder(role));
        UiTheme.ApplyButton(button, role);
    }

    public static UiButtonRole GetButtonRole(Button button) =>
        ButtonRoles.TryGetValue(button, out RoleHolder? holder) && holder is not null
            ? holder.Role
            : UiButtonRole.Neutral;


    public static Panel Card(Padding? padding = null) => new()
    {
        Dock = DockStyle.Fill,
        BackColor = UiTheme.Surface,
        BorderStyle = SystemInformation.HighContrast ? BorderStyle.FixedSingle : BorderStyle.None,
        Padding = padding ?? new Padding(12),
        Margin = Padding.Empty
    };

    internal static void SetDialogContent(Form dialog, Control body, FlowLayoutPanel actions, Padding padding)
    {
        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = padding
        };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.Dock = DockStyle.Fill;
        body.Margin = Padding.Empty;
        actions.Dock = DockStyle.Fill;
        actions.AutoSize = true;
        actions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        actions.WrapContents = true;
        shell.Controls.Add(body, 0, 0);
        shell.Controls.Add(actions, 0, 1);
        dialog.Controls.Add(shell);
        dialog.Load += (_, _) => UiLayout.FitFormToWorkingArea(dialog, dialog.Owner);
    }

    internal static void WrapDialogText(Control viewport, params Label[] labels)
    {
        void Fit()
        {
            int available = viewport.Width - viewport.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
            if (available <= 0) return;
            foreach (var label in labels)
                label.MaximumSize = new Size(Math.Max(1, available - label.Margin.Horizontal), 0);
        }
        viewport.SizeChanged += (_, _) => Fit();
        Fit();
    }

    public static Panel WorkspaceSection(string title, Control content, bool independentCard = false)
    {
        var surface = new WorkspaceSurface(independentCard ? UiTheme.CardRadius : UiTheme.PanelRadius)
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(14, 11, 14, 10), Margin = Padding.Empty,
            AccessibleName = title
        };
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, RowCount = 2, Margin = Padding.Empty
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.Controls.Add(SectionLabel("", title), 0, 0);
        content.Dock = DockStyle.Fill;
        body.Controls.Add(content, 0, 1);
        surface.Controls.Add(body);
        return surface;
    }

    public static Control StatTile(string caption, Label value, string hint = "")
    {
        bool detailed = !string.IsNullOrWhiteSpace(hint);
        var tile = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = detailed ? 1 : 2,
            RowCount = detailed ? 3 : 1,
            Margin = Padding.Empty,
            Padding = new Padding(8, 4, 8, 4),
            BackColor = SystemInformation.HighContrast ? SystemColors.Control : detailed ? UiTheme.SurfaceMuted : UiTheme.Surface
        };
        var title = new Label
        {
            Text = caption, Dock = DockStyle.Fill, AutoEllipsis = true, Margin = Padding.Empty,
            Font = UiTheme.CaptionFont, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : UiTheme.TextSecondary
        };
        value.Dock = DockStyle.Fill;
        value.AutoSize = false;
        value.AutoEllipsis = true;
        value.MinimumSize = Size.Empty;
        value.TextAlign = detailed ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
        value.Font = UiTheme.TitleFont;
        value.Margin = Padding.Empty;
        if (detailed)
        {
            tile.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tile.RowStyles.Add(new RowStyle(SizeType.Percent, 26));
            tile.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
            tile.RowStyles.Add(new RowStyle(SizeType.Percent, 26));
            tile.Controls.Add(value, 0, 1);
            tile.Controls.Add(new Label
            {
                Text = hint, Dock = DockStyle.Fill, AutoEllipsis = true, Margin = Padding.Empty,
                Font = UiTheme.CaptionFont, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = title.ForeColor
            }, 0, 2);
        }
        else
        {
            tile.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
            tile.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
            tile.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tile.Controls.Add(value, 1, 0);
        }
        tile.Controls.Add(title, 0, 0);
        return tile;
    }

    public static void ApplyStatusBadge(Label label, string status)
    {
        string normalized = (status ?? "").Trim().ToUpperInvariant();
        (Color background, Color foreground) = normalized switch
        {
            "PASSED" or "DONE" or "COMPLETED" or "RELEASED" or "ACTIVE"
                => (UiTheme.SuccessSoft, UiTheme.Success),
            "BLOCKED" or "FAILED"
                => (UiTheme.DangerSoft, UiTheme.Danger),
            "REVIEW_REQUIRED" or "PAUSED" or "DEFERRED"
                => (UiTheme.WarningSoft, UiTheme.Warning),
            _ => (UiTheme.SurfaceMuted, UiTheme.TextSecondary)
        };

        label.BackColor = SystemInformation.HighContrast ? SystemColors.Control : background;
        label.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : foreground;
        label.Padding = new Padding(8, 3, 8, 3);
        label.Margin = Padding.Empty;
        label.TextAlign = ContentAlignment.MiddleCenter;
    }

    public static Button ActionMenu(string caption, params (string Text, Action Run)[] actions)
    {
        var menu = new ContextMenuStrip();
        foreach (var action in actions) menu.Items.Add(action.Text, null, (_, _) => action.Run());
        var button = Button(caption, (_, _) => { }, UiButtonRole.Subtle);
        button.ContextMenuStrip = menu;
        button.Click += (_, _) => menu.Show(button, new Point(0, button.Height));
        button.Disposed += (_, _) => menu.Dispose();
        return button;
    }

    public static Control PageHeader(string title, string description = "")
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = new Padding(2, 1, 2, 7),
            BackColor = UiTheme.Workspace
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        layout.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Font = UiTheme.TitleFont,
            ForeColor = UiTheme.TextPrimary,
            Margin = Padding.Empty
        }, 0, 0);

        if (!string.IsNullOrWhiteSpace(description))
        {
            var detail = new Label
            {
                Text = description,
                AutoSize = true,
                Font = UiTheme.CaptionFont,
                ForeColor = UiTheme.TextSecondary,
                Margin = new Padding(0, 3, 0, 0)
            };
            layout.Controls.Add(detail, 0, 1);
            layout.SizeChanged += (_, _) =>
            {
                int available = layout.ClientSize.Width - layout.Padding.Horizontal;
                if (available > 40 && detail.MaximumSize.Width != available)
                    detail.MaximumSize = new Size(available, 0);
            };
        }

        return layout;
    }

    public static Label SectionLabel(string step, string title) => new()
    {
        Text = string.IsNullOrWhiteSpace(step) ? title : $"{step}  {title}",
        AutoSize = true,
        Font = UiTheme.SectionFont,
        ForeColor = UiTheme.TextPrimary,
        Margin = new Padding(0, 0, 0, 6)
    };

    public static Label HelpLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = UiTheme.CaptionFont,
        ForeColor = UiTheme.TextSecondary,
        Margin = new Padding(4, 4, 4, 4)
    };
}
