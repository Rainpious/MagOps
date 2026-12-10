
namespace MagOps.Desktop;

internal enum UiButtonRole
{
    Neutral,
    Primary,
    Subtle,
    Danger
}

/// <summary>
/// Central visual tokens for the WinForms desktop shell.
/// Keep this class dependency-free so the production UI remains self-contained.
/// </summary>
internal static class UiTheme
{
    private static readonly string InterfaceFont = ResolveInterfaceFont();
    public static readonly Font BodyFont = new(InterfaceFont, 10f, FontStyle.Regular);
    public static readonly Font BodyBoldFont = new(InterfaceFont, 10f, FontStyle.Bold);
    public static readonly Font CaptionFont = new(InterfaceFont, 9f, FontStyle.Regular);
    public static readonly Font SectionFont = new(InterfaceFont, 11f, FontStyle.Bold);
    public static readonly Font TitleFont = new(InterfaceFont, 14.5f, FontStyle.Bold);
    public static readonly Font BrandFont = new(InterfaceFont, 12f, FontStyle.Bold);
    public const int ButtonHeight = 33;

    private static string ResolveInterfaceFont()
    {
        const string preferred = "Microsoft YaHei UI";
        using var font = new Font(preferred, 9f);
        return font.Name == preferred ? preferred : SystemFonts.MessageBoxFont?.FontFamily.Name ?? "Segoe UI";
    }

    public static readonly Color Workspace = Color.FromArgb(244, 246, 248);
    public static readonly Color Surface = Color.FromArgb(255, 255, 255);
    public static readonly Color SurfaceMuted = Color.FromArgb(239, 243, 246);
    public static readonly Color Border = Color.FromArgb(217, 225, 232);
    public static readonly Color BorderStrong = Color.FromArgb(181, 194, 205);

    public static readonly Color TextPrimary = Color.FromArgb(31, 41, 55);
    public static readonly Color TextSecondary = Color.FromArgb(74, 89, 104);
    public static readonly Color Accent = Color.FromArgb(11, 100, 117);
    public static readonly Color AccentHover = Color.FromArgb(9, 82, 96);
    public static readonly Color AccentSoft = Color.FromArgb(225, 240, 243);
    public static readonly Color Success = Color.FromArgb(32, 112, 75);
    public static readonly Color SuccessSoft = Color.FromArgb(229, 246, 237);
    public static readonly Color Warning = Color.FromArgb(146, 85, 5);
    public static readonly Color WarningSoft = Color.FromArgb(255, 246, 219);
    public static readonly Color RepeatedMeasurement = Color.FromArgb(112, 77, 170);
    public static readonly Color Danger = Color.FromArgb(157, 48, 59);
    public static readonly Color DangerSoft = Color.FromArgb(252, 235, 235);
    public static readonly Color Disabled = Color.FromArgb(109, 125, 142);

    public static readonly Padding PagePadding = new(12);
    public static readonly Padding SectionPadding = new(12, 10, 12, 10);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> Observed = new();

    // A single application scope also covers existing dialogs that do not call Apply explicitly.
    internal static IDisposable TrackApplication() => new AppearanceScope();

    private sealed class AppearanceScope : IDisposable
    {
        private System.Runtime.CompilerServices.ConditionalWeakTable<Form, object> _forms = new();
        private bool _highContrast = SystemInformation.HighContrast;
        internal AppearanceScope() => System.Windows.Forms.Application.Idle += ApplyPending;
        private void ApplyPending(object? sender, EventArgs e)
        {
            if (_highContrast != SystemInformation.HighContrast)
            {
                _highContrast = SystemInformation.HighContrast;
                _forms = new();
            }
            foreach (Form form in System.Windows.Forms.Application.OpenForms.Cast<Form>().ToArray())
            {
                if (form.IsDisposed || _forms.TryGetValue(form, out _)) continue;
                _forms.Add(form, new());
                Apply(form);
            }
        }
        public void Dispose() => System.Windows.Forms.Application.Idle -= ApplyPending;
    }

    public static void Apply(Control root)
    {
        ApplyRecursive(root);
        root.Invalidate(true);
    }

    private static void ApplyRecursive(Control control)
    {
        if (!Observed.TryGetValue(control, out _))
        {
            Observed.Add(control, new());
            control.ControlAdded += (_, e) => { if (e.Control is not null) ApplyRecursive(e.Control); };
            if (control is Button observedButton)
            {
                observedButton.EnabledChanged += (_, _) => ApplyButton(observedButton, UiComponents.GetButtonRole(observedButton));
                observedButton.AccessibleName ??= observedButton.Text.Replace("&", "");
            }
        }
        switch (control)
        {
            case Form form:
                form.BackColor = Workspace;
                form.ForeColor = TextPrimary;
                break;

            case TabPage tabPage:
                tabPage.BackColor = Workspace;
                tabPage.ForeColor = TextPrimary;
                break;

            case GroupBox group:
                group.BackColor = Surface;
                group.ForeColor = TextPrimary;
                break;

            case Button button:
                ApplyButton(button, UiComponents.GetButtonRole(button));
                break;

            case DataGridView grid:
                ApplyGrid(grid);
                break;

            case TextBox textBox:
                textBox.BackColor = textBox.ReadOnly ? SurfaceMuted : Surface;
                textBox.ForeColor = TextPrimary;
                textBox.BorderStyle = BorderStyle.FixedSingle;
                break;

            case RichTextBox richTextBox:
                richTextBox.BackColor = richTextBox.ReadOnly ? SurfaceMuted : Surface;
                richTextBox.ForeColor = TextPrimary;
                richTextBox.BorderStyle = BorderStyle.FixedSingle;
                break;

            case ComboBox combo:
                combo.BackColor = Surface;
                combo.ForeColor = TextPrimary;
                break;

            case ListBox list:
                list.BackColor = Surface;
                list.ForeColor = TextPrimary;
                list.BorderStyle = BorderStyle.FixedSingle;
                break;

            case StatusStrip status:
                status.BackColor = Surface;
                status.ForeColor = TextSecondary;
                status.RenderMode = ToolStripRenderMode.System;
                break;
        }

        if (SystemInformation.HighContrast)
        {
            switch (control)
            {
                case Form or TabPage or GroupBox:
                    control.BackColor = SystemColors.Control; control.ForeColor = SystemColors.ControlText; break;
                case TextBoxBase or ComboBox or ListBox:
                    control.BackColor = SystemColors.Window; control.ForeColor = SystemColors.WindowText; break;
            }
        }
        foreach (Control child in control.Controls)
            ApplyRecursive(child);
    }

    public static void ApplyButton(Button button, UiButtonRole role)
    {
        UiComponents.FitButtonHeight(button);
        if (SystemInformation.HighContrast)
        {
            button.FlatStyle = FlatStyle.Standard;
            button.UseVisualStyleBackColor = true;
            button.BackColor = SystemColors.Control;
            button.ForeColor = button.Enabled ? SystemColors.ControlText : SystemColors.GrayText;
            return;
        }
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = role == UiButtonRole.Subtle ? 0 : 1;
        button.UseVisualStyleBackColor = false;
        button.Cursor = button.Enabled ? Cursors.Hand : Cursors.Default;

        switch (role)
        {
            case UiButtonRole.Primary:
                button.BackColor = Accent;
                button.ForeColor = Color.White;
                button.FlatAppearance.BorderColor = Accent;
                button.FlatAppearance.MouseOverBackColor = AccentHover;
                button.FlatAppearance.MouseDownBackColor = AccentHover;
                break;

            case UiButtonRole.Subtle:
                button.BackColor = Color.Transparent;
                button.ForeColor = TextSecondary;
                button.FlatAppearance.MouseOverBackColor = SurfaceMuted;
                button.FlatAppearance.MouseDownBackColor = AccentSoft;
                break;

            case UiButtonRole.Danger:
                button.BackColor = DangerSoft;
                button.ForeColor = Danger;
                button.FlatAppearance.BorderColor = Color.FromArgb(231, 188, 188);
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(248, 221, 221);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(248, 221, 221);
                break;

            default:
                button.BackColor = Surface;
                button.ForeColor = TextPrimary;
                button.FlatAppearance.BorderColor = BorderStrong;
                button.FlatAppearance.MouseOverBackColor = SurfaceMuted;
                button.FlatAppearance.MouseDownBackColor = AccentSoft;
                break;
        }

        if (!button.Enabled)
        {
            button.BackColor = SurfaceMuted;
            button.ForeColor = Disabled;
            button.FlatAppearance.BorderColor = Border;
            button.Cursor = Cursors.Default;
        }
    }

    public static void ApplyGrid(DataGridView grid)
    {
        grid.BackgroundColor = Surface;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Border;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersDefaultCellStyle.Font = BodyBoldFont;
        grid.ColumnHeadersDefaultCellStyle.BackColor = SurfaceMuted;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = TextPrimary;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = SurfaceMuted;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = TextPrimary;
        grid.DefaultCellStyle.BackColor = Surface;
        grid.DefaultCellStyle.ForeColor = TextPrimary;
        grid.DefaultCellStyle.SelectionBackColor = AccentSoft;
        grid.DefaultCellStyle.SelectionForeColor = TextPrimary;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(250, 251, 252);
        grid.RowHeadersDefaultCellStyle.BackColor = SurfaceMuted;
        grid.RowHeadersDefaultCellStyle.ForeColor = TextSecondary;
        grid.ColumnHeadersHeight = Math.Max(grid.ColumnHeadersHeight, Math.Max(32, grid.Font.Height + 10));
        grid.RowTemplate.Height = Math.Max(grid.RowTemplate.Height, Math.Max(28, grid.Font.Height + 8));
        if (SystemInformation.HighContrast)
        {
            grid.EnableHeadersVisualStyles = true;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.Single;
            grid.GridColor = SystemColors.WindowText;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.ColumnHeadersDefaultCellStyle.Font = SystemFonts.MessageBoxFont;
            grid.BackgroundColor = SystemColors.Window;
            grid.DefaultCellStyle.BackColor = SystemColors.Window;
            grid.DefaultCellStyle.ForeColor = SystemColors.WindowText;
            grid.DefaultCellStyle.SelectionBackColor = SystemColors.Highlight;
            grid.DefaultCellStyle.SelectionForeColor = SystemColors.HighlightText;
            grid.AlternatingRowsDefaultCellStyle.BackColor = SystemColors.Window;
        }
    }
}
