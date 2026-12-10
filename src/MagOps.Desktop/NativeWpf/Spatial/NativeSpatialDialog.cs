using System.Runtime.CompilerServices;
using Forms = System.Windows.Forms;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using Media = System.Windows.Media;

namespace MagOps.Desktop.NativeWpf;

internal static class NativeSpatialDialog
{
    private static readonly ConditionalWeakTable<Forms.Form, Wpf.Window> Windows = new();

    internal static Wpf.Window? Owner(Forms.IWin32Window? owner)
    {
        return owner switch
        {
            MainForm main => main.NativeOwner,
            Forms.Form form when Windows.TryGetValue(form, out var window) => window,
            Forms.Control control when control.FindForm() is { } parent && !ReferenceEquals(parent, control) => Owner(parent),
            _ => null
        };
    }

    internal static Forms.DialogResult Show(Forms.Form controller, Forms.IWin32Window? owner,
        Action? activated = null, Func<bool>? beforeClose = null, bool closeControllerOnWindowClose = false)
    {
        var parent = Owner(owner) ?? WorkbenchDialogs.ActiveOwner;
        if (parent is null)
            return controller.ShowDialog(owner);

        if (closeControllerOnWindowClose) _ = controller.Handle;
        var projection = new NativeSpatialProjection(controller);
        var window = new Wpf.Window
        {
            Owner = parent, Title = controller.Text, WindowStartupLocation = Wpf.WindowStartupLocation.CenterOwner,
            Width = Math.Clamp(controller.Width, 460, Math.Max(460, parent.ActualWidth - 20)),
            Height = Math.Clamp(controller.Height, 190, Math.Max(190, parent.ActualHeight - 15)),
            MinWidth = 430, MinHeight = 165, ShowInTaskbar = false,
            Background = Media.Brushes.WhiteSmoke, UseLayoutRounding = true,
            FontFamily = new Media.FontFamily("Segoe UI, Microsoft YaHei UI"), FontSize = 13,
            Content = new WpfControls.Border { Padding = new Wpf.Thickness(15), Child = projection }
        };
        window.Resources.MergedDictionaries.Add(new Wpf.ResourceDictionary
        {
            Source = new Uri("/MagOps;component/NativeWpf/WorkbenchTheme.xaml", UriKind.Relative)
        });
        Windows.Add(controller, window);
        bool closingWindow = false;
        bool completedFromController = false;
        Forms.DialogResult capturedResult = Forms.DialogResult.None;
        void ControllerClosed(object? sender, EventArgs args)
        {
            completedFromController = true;
            capturedResult = controller.DialogResult;
            if (closingWindow) return;
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (window.IsVisible) window.Close();
            }));
        }
        controller.Disposed += ControllerClosed;
        window.Closing += (_, args) =>
        {
            if (beforeClose is not null && !beforeClose())
            {
                args.Cancel = true;
                return;
            }
            if (closeControllerOnWindowClose && !completedFromController && !controller.IsDisposed && !controller.Disposing)
            {
                closingWindow = true;
                try { controller.Close(); }
                finally { closingWindow = false; }
                if (!controller.IsDisposed)
                {
                    args.Cancel = true;
                    return;
                }
            }
            if (controller.DialogResult == Forms.DialogResult.None)
                controller.DialogResult = Forms.DialogResult.Cancel;
        };
        window.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == WpfInput.Key.Escape && controller.CancelButton is Forms.Button cancel)
            {
                NativeSpatialProjection.PressDialogButton(cancel);
                args.Handled = true;
            }
            else if (args.Key == WpfInput.Key.Enter && args.OriginalSource is not WpfControls.TextBox { AcceptsReturn: true }
                && controller.AcceptButton is Forms.Button accept)
            {
                NativeSpatialProjection.PressDialogButton(accept);
                args.Handled = true;
            }
        };
        window.ContentRendered += (_, _) => activated?.Invoke();
        try
        {
            window.ShowDialog();
            return capturedResult != Forms.DialogResult.None ? capturedResult : controller.DialogResult;
        }
        finally
        {
            controller.Disposed -= ControllerClosed;
            projection.Pause();
            Windows.Remove(controller);
        }
    }

    internal static Forms.DialogResult ShowSystem(Forms.CommonDialog dialog, Forms.IWin32Window? owner)
    {
        var window = Owner(owner) ?? WorkbenchDialogs.ActiveOwner;
        return window is null ? dialog.ShowDialog(owner) :
            dialog.ShowDialog(new NativeHandle(new System.Windows.Interop.WindowInteropHelper(window).Handle));
    }

    internal static Forms.DialogResult Message(Forms.IWin32Window? owner, string message, string title,
        Forms.MessageBoxButtons buttons = Forms.MessageBoxButtons.OK,
        Forms.MessageBoxIcon icon = Forms.MessageBoxIcon.None,
        Forms.MessageBoxDefaultButton defaultButton = Forms.MessageBoxDefaultButton.Button1)
    {
        var window = Owner(owner) ?? WorkbenchDialogs.ActiveOwner;
        if (window is null || !Enum.IsDefined((Wpf.MessageBoxButton)(int)buttons))
            return Forms.MessageBox.Show(owner, message, title, buttons, icon, defaultButton);

        Wpf.MessageBoxResult defaultResult = (buttons, defaultButton) switch
        {
            (Forms.MessageBoxButtons.OKCancel, Forms.MessageBoxDefaultButton.Button2) => Wpf.MessageBoxResult.Cancel,
            (Forms.MessageBoxButtons.YesNo or Forms.MessageBoxButtons.YesNoCancel, Forms.MessageBoxDefaultButton.Button2) => Wpf.MessageBoxResult.No,
            (Forms.MessageBoxButtons.YesNoCancel, Forms.MessageBoxDefaultButton.Button3) => Wpf.MessageBoxResult.Cancel,
            _ => Wpf.MessageBoxResult.None
        };
        return (Forms.DialogResult)(int)Wpf.MessageBox.Show(window, message, title,
            (Wpf.MessageBoxButton)(int)buttons, (Wpf.MessageBoxImage)(int)icon, defaultResult);
    }

    private sealed record NativeHandle(IntPtr Handle) : Forms.IWin32Window;

    internal static void Complete(Forms.Form controller, Forms.DialogResult result)
    {
        controller.DialogResult = result;
        if (Windows.TryGetValue(controller, out var window))
            window.Close();
        else
            controller.Close();
    }

    internal static void CompleteButton(Forms.Button button)
    {
        if (button.FindForm() is { } controller && Windows.TryGetValue(controller, out var window)
            && controller.DialogResult != Forms.DialogResult.None && window.IsVisible)
            window.Close();
    }
}
