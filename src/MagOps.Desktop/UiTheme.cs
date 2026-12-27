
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
    public const int PanelRadius = 0;
    public const int ControlRadius = 4;
    public const int CardRadius = 6;
    public const int OverlayRadius = 8;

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
    public static readonly Color DangerBorder = Color.FromArgb(231, 188, 188);
    public static readonly Color DangerHover = Color.FromArgb(248, 221, 221);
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
                observedButton.DpiChangedAfterParent += (_, _) => UiComponents.FitButtonHeight(observedButton);
                _ = new WorkspaceButtonAppearance(observedButton);
            }
            // System combos paint their own hot and focus frames. A second outline
            // after WM_PAINT competes with the native hover animation.
            if (control is TextBox or RichTextBox or ComboBox { FlatStyle: not FlatStyle.System })
                _ = new WorkspaceFieldBorder(control);
            if (control is ListBox { DrawMode: DrawMode.Normal } observedList)
            {
                observedList.DrawMode = DrawMode.OwnerDrawFixed;
                observedList.DrawItem += DrawListItem;
                observedList.FontChanged += (_, _) => FitListWidth(observedList);
                observedList.DpiChangedAfterParent += (_, _) => FitListWidth(observedList);
                FitListWidth(observedList);
            }
            if (control is DataGridView observedGrid)
            {
                observedGrid.ColumnAdded += (_, e) => AlignNumber(e.Column);
                observedGrid.DataBindingComplete += (_, _) => AlignNumbers(observedGrid);
                observedGrid.RowPostPaint += MarkSelectedRow;
                observedGrid.DpiChangedAfterParent += (_, _) => ApplyGrid(observedGrid);
                if (observedGrid is EmptyStateDataGridView)
                    GridHeaders.UseFlushRightNumericHeaders(observedGrid);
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

            case TextBoxBase textBox when textBox is TextBox or RichTextBox:
                bool detail = textBox.ReadOnly && textBox.Multiline && !SystemInformation.HighContrast;
                textBox.BackColor = detail ? Color.FromArgb(246, 249, 251) : textBox.ReadOnly ? SurfaceMuted : Surface;
                textBox.ForeColor = TextPrimary;
                textBox.BorderStyle = detail ? BorderStyle.None : BorderStyle.FixedSingle;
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
                button.FlatAppearance.MouseOverBackColor = Accent;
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
                button.FlatAppearance.BorderColor = DangerBorder;
                button.FlatAppearance.MouseOverBackColor = DangerHover;
                button.FlatAppearance.MouseDownBackColor = DangerHover;
                break;

            default:
                button.BackColor = Surface;
                button.ForeColor = TextPrimary;
                button.FlatAppearance.BorderColor = Border;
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

    private static void MarkSelectedRow(object? sender, DataGridViewRowPostPaintEventArgs e)
    {
        if (sender is not DataGridView { RowHeadersVisible: false, SelectionMode: DataGridViewSelectionMode.FullRowSelect } grid ||
            SystemInformation.HighContrast || (e.State & DataGridViewElementStates.Selected) == 0) return;
        using var brush = new SolidBrush(Accent);
        e.Graphics.FillRectangle(brush, e.RowBounds.Left, e.RowBounds.Top, grid.LogicalToDeviceUnits(3), e.RowBounds.Height - 1);
    }

    public static void ApplyGrid(DataGridView grid)
    {
        AlignNumbers(grid);
        grid.BackgroundColor = Surface;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Color.FromArgb(226, 233, 238);
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersDefaultCellStyle.Font = BodyBoldFont;
        var header = grid.ColumnHeadersDefaultCellStyle;
        header.BackColor = header.SelectionBackColor = Color.FromArgb(232, 240, 244);
        header.ForeColor = header.SelectionForeColor = Color.FromArgb(49, 73, 91);
        grid.DefaultCellStyle.BackColor = Surface;
        grid.DefaultCellStyle.ForeColor = TextPrimary;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(215, 238, 241);
        grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(15, 63, 76);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
        grid.RowHeadersDefaultCellStyle.BackColor = SurfaceMuted;
        grid.RowHeadersDefaultCellStyle.ForeColor = TextSecondary;
        bool list = grid.ReadOnly && grid.SelectionMode == DataGridViewSelectionMode.FullRowSelect;
        if (list)
        {
            int inset = grid.LogicalToDeviceUnits(5);
            header.Padding = grid.DefaultCellStyle.Padding = new Padding(inset, 0, inset, 0);
        }
        if (grid.ColumnHeadersHeightSizeMode != DataGridViewColumnHeadersHeightSizeMode.AutoSize)
            grid.ColumnHeadersHeight = Math.Max(grid.ColumnHeadersHeight, Math.Max(32, grid.Font.Height + grid.LogicalToDeviceUnits(list ? 12 : 8)));
        grid.RowTemplate.Height = Math.Max(grid.RowTemplate.Height, Math.Max(28, grid.Font.Height + grid.LogicalToDeviceUnits(list ? 8 : 6)));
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

    internal static void FitListWidth(ListBox list)
    {
        if (!list.HorizontalScrollbar) return;
        int width = list.Items.Cast<object>().Select(item =>
            TextRenderer.MeasureText(list.GetItemText(item), list.Font).Width).DefaultIfEmpty(0).Max();
        list.HorizontalExtent = width == 0 ? 0 : width + list.LogicalToDeviceUnits(8);
    }

    private static void DrawListItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ListBox list || e.Index < 0 || e.Index >= list.Items.Count) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        bool highContrast = SystemInformation.HighContrast;
        Color background = highContrast
            ? (selected ? SystemColors.Highlight : SystemColors.Window)
            : (selected ? AccentSoft : Surface);
        Color foreground = highContrast
            ? (selected ? SystemColors.HighlightText : SystemColors.WindowText)
            : (list.Enabled ? TextPrimary : Disabled);
        using var fill = new SolidBrush(background);
        e.Graphics.FillRectangle(fill, e.Bounds);
        var text = e.Bounds;
        text.Inflate(-list.LogicalToDeviceUnits(3), 0);
        TextRenderer.DrawText(e.Graphics, list.GetItemText(list.Items[e.Index]), list.Font, text, foreground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        if ((e.State & DrawItemState.Focus) != 0)
            ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, foreground, background);
    }

    private static void AlignNumbers(DataGridView grid)
    {
        foreach (DataGridViewColumn column in grid.Columns)
            AlignNumber(column);
    }

    private static void AlignNumber(DataGridViewColumn column)
    {
        if (!IsNumericColumn(column)) return;

        if (column.DefaultCellStyle.Alignment == DataGridViewContentAlignment.NotSet)
            column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        if (column.HeaderCell.Style.Alignment == DataGridViewContentAlignment.NotSet)
            column.HeaderCell.Style.Alignment = column.DefaultCellStyle.Alignment;
    }

    internal static bool IsNumericColumn(DataGridViewColumn column) => column.ValueType is { } type &&
        Type.GetTypeCode(Nullable.GetUnderlyingType(type) ?? type) is
            TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or
            TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
}
