using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MagOps.Desktop;

/// <summary>Paints the perimeter of a native field and leaves editing and the dropdown to Windows.</summary>
internal sealed class WorkspaceFieldBorder : NativeWindow
{
    private const int Paint = 0x000F;
    private const int PaintFrame = 0x0085;
    private const int SetFont = 0x0030;
    private const int SetEditMargins = 0x00D3;
    private readonly Control _field;

    internal WorkspaceFieldBorder(Control field)
    {
        _field = field;
        field.HandleCreated += (_, _) => Attach();
        field.DpiChangedAfterParent += (_, _) => FitTextMargins();
        field.HandleDestroyed += (_, _) => ReleaseHandle();
        field.GotFocus += (_, _) => field.Invalidate();
        field.LostFocus += (_, _) => field.Invalidate();
        field.EnabledChanged += (_, _) => field.Invalidate();
        if (field.IsHandleCreated) Attach();
    }

    private void Attach()
    {
        AssignHandle(_field.Handle);
        FitTextMargins();
    }

    private void FitTextMargins()
    {
        if (Handle == IntPtr.Zero || _field is not TextBox { Multiline: false, BorderStyle: BorderStyle.FixedSingle })
            return;
        int margin = SystemInformation.HighContrast ? 0xffff : _field.LogicalToDeviceUnits(UiTheme.ControlRadius);
        SendMessage(Handle, SetEditMargins, (IntPtr)3, (IntPtr)(margin | (margin << 16)));
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg == SetFont) FitTextMargins();
        if (message.Msg is not (Paint or PaintFrame) || SystemInformation.HighContrast || Handle == IntPtr.Zero ||
            _field.Disposing || _field.Width < 18 || _field.Height < 12)
            return;
        if (_field is TextBox { Multiline: true } or TextBox { BorderStyle: not BorderStyle.FixedSingle }
            or ComboBox { DropDownStyle: ComboBoxStyle.Simple })
            return;

        IntPtr dc = GetWindowDC(Handle);
        if (dc == IntPtr.Zero) return;
        try
        {
            using var graphics = Graphics.FromHdc(dc);
            float unit = _field.DeviceDpi / 96f;
            int rim = (int)Math.Ceiling(3 * unit);
            bool focused = _field.ContainsFocus && _field.Enabled;
            int side = focused ? rim : (int)Math.Ceiling(unit);
            graphics.SetClip(new Rectangle(side, rim, _field.Width - 2 * side, _field.Height - 2 * rim), CombineMode.Exclude);
            using var background = new SolidBrush(_field.Parent?.BackColor ?? UiTheme.Workspace);
            graphics.FillRectangle(background, 0, 0, _field.Width, _field.Height);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float stroke = focused ? 2 * unit : unit;
            float inset = stroke / 2;
            using var outline = UiGeometry.Outline(new RectangleF(inset, inset, _field.Width - stroke, _field.Height - stroke),
                UiTheme.ControlRadius * unit - inset);
            using var fill = new SolidBrush(_field.BackColor);
            using var line = new Pen(focused ? UiTheme.AccentHover : UiTheme.BorderStrong, stroke);
            graphics.FillPath(fill, outline);
            graphics.DrawPath(line, outline);
        }
        finally
        {
            ReleaseDC(Handle, dc);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr window);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}
