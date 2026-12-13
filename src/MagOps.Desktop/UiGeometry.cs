using System.Drawing.Drawing2D;

namespace MagOps.Desktop;

internal static class UiGeometry
{
    internal static GraphicsPath Outline(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static Color Blend(Color foreground, Color background, float opacity)
    {
        static int Channel(int front, int back, float alpha) => (int)Math.Round(back + (front - back) * alpha);
        return Color.FromArgb(Channel(foreground.R, background.R, opacity),
            Channel(foreground.G, background.G, opacity), Channel(foreground.B, background.B, opacity));
    }
}

internal sealed class WorkspaceButtonAppearance
{
    private readonly Button _button;
    private bool _hover;
    private bool _pressed;

    internal WorkspaceButtonAppearance(Button button)
    {
        _button = button;
        button.Paint += Paint;
        button.MouseEnter += (_, _) => { _hover = true; button.Invalidate(); };
        button.MouseLeave += (_, _) => { _hover = false; button.Invalidate(); };
        button.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) SetPressed(true); };
        button.MouseUp += (_, _) => SetPressed(false);
        button.MouseCaptureChanged += (_, _) => { if (!button.Capture) SetPressed(false); };
        button.KeyDown += (_, e) => { if (e.KeyCode == Keys.Space) SetPressed(true); };
        button.KeyUp += (_, e) => { if (e.KeyCode == Keys.Space) SetPressed(false); };
        button.GotFocus += (_, _) => button.Invalidate();
        button.LostFocus += (_, _) => SetPressed(false);
    }

    private void SetPressed(bool pressed)
    {
        _pressed = pressed;
        _button.Invalidate();
    }

    private void Paint(object? sender, PaintEventArgs e)
    {
        var button = _button;
        if (SystemInformation.HighContrast || button.FlatStyle != FlatStyle.Flat ||
            button.Image is not null || button.BackgroundImage is not null ||
            button.Width < 2 || button.Height < 2)
            return;

        var role = UiComponents.GetButtonRole(button);
        Color surrounding = button.Parent?.BackColor ?? UiTheme.Workspace;
        Color background = button.BackColor.A == 0 ? surrounding : button.BackColor;
        Color foreground = button.ForeColor;
        Color border = role == UiButtonRole.Subtle && button.BackColor.A == 0
            ? surrounding : button.FlatAppearance.BorderColor;
        if (button.Enabled && _hover)
        {
            border = role == UiButtonRole.Danger ? UiTheme.DangerBorder : UiTheme.BorderStrong;
            if (role == UiButtonRole.Danger) background = UiTheme.DangerHover;
        }
        if (!button.Enabled || (_pressed && (_hover || button.Focused)))
        {
            float opacity = button.Enabled ? .72f : .43f;
            background = UiGeometry.Blend(background, surrounding, opacity);
            border = UiGeometry.Blend(border, surrounding, opacity);
        }

        float unit = button.DeviceDpi / 96f;
        bool focus = button.Focused && button.Enabled;
        float stroke = focus ? 2 * unit : unit;
        float inset = stroke / 2;
        var bounds = new RectangleF(inset, inset, button.Width - stroke, button.Height - stroke);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        e.Graphics.Clear(surrounding);
        var state = e.Graphics.Save();
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var outline = UiGeometry.Outline(bounds, UiTheme.ControlRadius * unit - inset);
        using var fill = new SolidBrush(background);
        using var line = new Pen(focus ? UiTheme.AccentHover : border, stroke);
        e.Graphics.FillPath(fill, outline);
        e.Graphics.DrawPath(line, outline);
        if (focus && role == UiButtonRole.Primary && UiComponents.UsesContrastingFocus(button))
        {
            var inner = RectangleF.Inflate(bounds, -2 * unit, -2 * unit);
            if (inner.Width > 0 && inner.Height > 0)
            {
                using var ring = UiGeometry.Outline(inner, UiTheme.ControlRadius * unit - inset - 2 * unit);
                using var white = new Pen(Color.White, unit);
                e.Graphics.DrawPath(white, ring);
            }
        }
        e.Graphics.Restore(state);

        var textBounds = new Rectangle(
            button.Padding.Left, button.Padding.Top,
            Math.Max(1, button.Width - button.Padding.Horizontal),
            Math.Max(1, button.Height - button.Padding.Vertical));
        TextFormatFlags horizontal = button.TextAlign switch
        {
            ContentAlignment.TopLeft or ContentAlignment.MiddleLeft or ContentAlignment.BottomLeft => TextFormatFlags.Left,
            ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight => TextFormatFlags.Right,
            _ => TextFormatFlags.HorizontalCenter
        };
        TextFormatFlags vertical = button.TextAlign switch
        {
            ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight => TextFormatFlags.Top,
            ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => TextFormatFlags.Bottom,
            _ => TextFormatFlags.VerticalCenter
        };
        var textFlags = button.UseMnemonic ? TextFormatFlags.HidePrefix : TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, button.Text, button.Font, textBounds, foreground,
            horizontal | vertical | textFlags | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}
