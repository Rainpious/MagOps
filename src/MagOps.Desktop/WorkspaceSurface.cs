using System.Drawing.Drawing2D;

namespace MagOps.Desktop;

internal sealed class WorkspaceSurface : Panel
{
    private readonly int _radius;

    internal WorkspaceSurface(int radius = UiTheme.PanelRadius)
    {
        _radius = radius;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = UiTheme.Surface;
        AccessibleRole = AccessibleRole.Grouping;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (ClientSize.Width < 2 || ClientSize.Height < 2) return;
        if (SystemInformation.HighContrast)
        {
            e.Graphics.Clear(SystemColors.Window);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, SystemColors.WindowText, ButtonBorderStyle.Solid);
            return;
        }

        e.Graphics.Clear(Parent?.BackColor ?? UiTheme.Workspace);
        float stroke = DeviceDpi / 96f;
        float inset = stroke / 2;
        using var outline = UiGeometry.Outline(
            new RectangleF(inset, inset, ClientSize.Width - stroke, ClientSize.Height - stroke),
            Math.Max(0, _radius * stroke - inset));
        var state = e.Graphics.Save();
        e.Graphics.SmoothingMode = _radius == 0 ? SmoothingMode.None : SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(UiTheme.Surface);
        using var border = new Pen(UiTheme.Border, stroke);
        e.Graphics.FillPath(fill, outline);
        e.Graphics.DrawPath(border, outline);
        e.Graphics.Restore(state);
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        Invalidate(true);
    }
}
