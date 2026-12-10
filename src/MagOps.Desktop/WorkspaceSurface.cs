using System.Drawing.Drawing2D;

namespace MagOps.Desktop;

internal sealed class WorkspaceSurface : Panel
{
    internal WorkspaceSurface()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = UiTheme.Surface;
        AccessibleRole = AccessibleRole.Grouping;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (SystemInformation.HighContrast)
        {
            e.Graphics.Clear(SystemColors.Window);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, SystemColors.WindowText, ButtonBorderStyle.Solid);
            return;
        }

        e.Graphics.Clear(Parent?.BackColor ?? UiTheme.Workspace);
        int curve = Math.Min(LogicalToDeviceUnits(14), Math.Min(ClientSize.Width, ClientSize.Height) - 1);
        if (curve < 2) return;
        float right = ClientSize.Width - 1f;
        float bottom = ClientSize.Height - 1f;
        using var outline = new GraphicsPath();
        outline.AddArc(0, 0, curve, curve, 180, 90);
        outline.AddArc(right - curve, 0, curve, curve, 270, 90);
        outline.AddArc(right - curve, bottom - curve, curve, curve, 0, 90);
        outline.AddArc(0, bottom - curve, curve, curve, 90, 90);
        outline.CloseFigure();
        var smoothing = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(UiTheme.Surface);
        using var stroke = new Pen(UiTheme.Border);
        e.Graphics.FillPath(fill, outline);
        e.Graphics.DrawPath(stroke, outline);
        e.Graphics.SmoothingMode = smoothing;
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        Invalidate(true);
    }
}
