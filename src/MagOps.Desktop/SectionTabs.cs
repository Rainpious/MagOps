namespace MagOps.Desktop;

/// <summary>Native tabs with a readable selected section and the system keyboard behavior.</summary>
internal sealed class SectionTabs : TabControl
{
    private readonly bool _underline;

    public SectionTabs(bool underline = false)
    {
        _underline = underline;
        ShowToolTips = true;
        if (_underline) Padding = new Point(13, 7);
        SetDrawingMode();
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (e.Control is TabPage page && page.ToolTipText.Length == 0)
            page.ToolTipText = page.Text;
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        SetDrawingMode();
    }

    private void SetDrawingMode()
    {
        bool highContrast = SystemInformation.HighContrast;
        DrawMode = highContrast ? TabDrawMode.Normal : TabDrawMode.OwnerDrawFixed;
        if (_underline)
            Appearance = highContrast ? TabAppearance.Normal : TabAppearance.FlatButtons;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= TabPages.Count || e.Bounds.Width < 3) return;
        bool selected = e.Index == SelectedIndex;
        using var surface = new SolidBrush(_underline
            ? (selected ? UiTheme.AccentSoft : UiTheme.Workspace)
            : (selected ? UiTheme.Surface : UiTheme.SurfaceMuted));
        e.Graphics.FillRectangle(surface, e.Bounds);

        if (selected)
        {
            using var marker = new SolidBrush(UiTheme.Accent);
            int height = LogicalToDeviceUnits(2);
            int inset = _underline ? LogicalToDeviceUnits(8) : 0;
            int top = _underline ? e.Bounds.Bottom - height : e.Bounds.Top;
            e.Graphics.FillRectangle(marker, e.Bounds.Left + inset, top, Math.Max(1, e.Bounds.Width - 2 * inset), height);
        }

        TextRenderer.DrawText(e.Graphics, TabPages[e.Index].Text,
            _underline && selected ? UiTheme.BodyBoldFont : Font, e.Bounds,
            selected ? UiTheme.AccentHover : UiTheme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
    }
}
