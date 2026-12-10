using System.Runtime.ExceptionServices;
using Wpf = System.Windows;
using Wc = System.Windows.Controls;
using Wm = System.Windows.Media;

namespace MagOps.Desktop.NativeWpf;

internal static class NativeOwnedUi
{
    internal static Wm.Brush Ink { get; } = Brush("#213A33");
    internal static Wm.Brush Quiet { get; } = Brush("#526B61");

    internal static Wm.Brush Brush(string value) =>
        (Wm.Brush)new Wm.BrushConverter().ConvertFromString(value)!;

    internal static Wc.TextBlock Text(string value, double size = 13, bool subdued = false) => new()
    {
        Text = value, FontSize = size, TextWrapping = Wpf.TextWrapping.Wrap, Foreground = subdued ? Quiet : Ink
    };

    internal static Wc.Button Button(string label, Action click, bool primary = false)
    {
        var button = new Wc.Button
        {
            Content = label, Padding = new Wpf.Thickness(10, 5, 10, 5), MinHeight = 29,
            Margin = new Wpf.Thickness(0, 0, 6, 4)
        };
        if (primary) button.SetResourceReference(Wc.Button.StyleProperty, "MagOpsPrimaryButton");
        button.Click += (_, _) => click();
        return button;
    }

    internal static Wpf.Window Dialog(Wpf.FrameworkElement anchor, string title, double width,
        double height, Wpf.UIElement content) => new()
    {
        Title = title, Owner = Wpf.Window.GetWindow(anchor), Width = width, Height = height,
        WindowStartupLocation = Wpf.Window.GetWindow(anchor) is null
            ? Wpf.WindowStartupLocation.CenterScreen : Wpf.WindowStartupLocation.CenterOwner,
        MinWidth = Math.Min(440, width), MinHeight = Math.Min(220, height),
        FontFamily = new Wm.FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontSize = 13, Background = Brush("#F7FAF7"), Content = content, ShowInTaskbar = false
    };

    internal static string? ChooseKey(Wpf.FrameworkElement anchor, string title, string label,
        KeyValuePair<string, string>[] choices, string? previous)
    {
        var root = new Wc.DockPanel { Margin = new Wpf.Thickness(12) };
        var heading = Text(label, subdued: true);
        heading.Margin = new Wpf.Thickness(0, 0, 0, 7);
        Wc.DockPanel.SetDock(heading, Wc.Dock.Top);
        root.Children.Add(heading);
        var list = new Wc.ListBox { ItemsSource = choices, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = previous };
        var dialog = Dialog(anchor, title, 525, 330, root);
        var select = AddButtons(root, dialog, "采用选择", () => list.SelectedIndex >= 0);
        select.IsEnabled = list.SelectedIndex >= 0;
        list.SelectionChanged += (_, _) => select.IsEnabled = list.SelectedIndex >= 0;
        root.Children.Add(list);
        return dialog.ShowDialog() == true ? list.SelectedValue as string : null;
    }

    internal static Wc.Button AddButtons(Wc.DockPanel panel, Wpf.Window dialog, string label, Func<bool> accept)
    {
        var actions = new Wc.StackPanel { Orientation = Wc.Orientation.Horizontal,
            HorizontalAlignment = Wpf.HorizontalAlignment.Right, Margin = new Wpf.Thickness(0, 8, 0, 0) };
        var ok = Button(label, () => { if (accept()) dialog.DialogResult = true; }, true);
        ok.IsDefault = true;
        actions.Children.Add(ok);
        var cancel = Button("取消", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        Wc.DockPanel.SetDock(actions, Wc.Dock.Bottom);
        panel.Children.Add(actions);
        return ok;
    }

    internal static Microsoft.Win32.OpenFileDialog OpenFile(string title, string filter) => new()
    {
        Title = title, Filter = filter, CheckFileExists = true, RestoreDirectory = true
    };

    internal static bool ShowFile(Wpf.FrameworkElement anchor, Microsoft.Win32.CommonDialog dialog) =>
        (Wpf.Window.GetWindow(anchor) is { } window ? dialog.ShowDialog(window) : dialog.ShowDialog()) == true;

    internal static bool SetInitialDirectory(Microsoft.Win32.CommonItemDialog dialog, string? path)
    {
        if (!Directory.Exists(path)) return false;
        dialog.InitialDirectory = path;
        return true;
    }

    internal static void Alert(Wpf.FrameworkElement anchor, string title, string text)
    {
        if (Wpf.Window.GetWindow(anchor) is { } window)
            Wpf.MessageBox.Show(window, text, title, Wpf.MessageBoxButton.OK, Wpf.MessageBoxImage.Information);
        else
            Wpf.MessageBox.Show(text, title, Wpf.MessageBoxButton.OK, Wpf.MessageBoxImage.Information);
    }

    internal static TResult Run<TResult>(Wpf.FrameworkElement anchor, string title, string message,
        Func<TResult> work) => Run(anchor, title, message, (_, _) => work(), false);

    internal static TResult Run<TResult>(Wpf.FrameworkElement anchor, string title, string message,
        Func<IProgress<string>, CancellationToken, TResult> work, bool cancellable)
    {
        using var cancellation = new CancellationTokenSource();
        var stack = new Wc.StackPanel { Margin = new Wpf.Thickness(18) };
        var detail = Text(message, subdued: true);
        var progressBar = new Wc.ProgressBar
        {
            IsIndeterminate = true, Height = 6, Margin = new Wpf.Thickness(0, 12, 0, 10)
        };
        stack.Children.Add(detail);
        stack.Children.Add(progressBar);
        var dialog = Dialog(anchor, title, 500, cancellable ? 177 : 136, stack);
        dialog.ResizeMode = Wpf.ResizeMode.NoResize;
        Wc.Button? cancel = null;
        if (cancellable)
        {
            cancel = Button("取消", RequestCancel);
            cancel.HorizontalAlignment = Wpf.HorizontalAlignment.Right;
            stack.Children.Add(cancel);
        }

        void RequestCancel()
        {
            if (!cancellable || cancellation.IsCancellationRequested) return;
            if (cancel is not null) cancel.IsEnabled = false;
            detail.Text = "正在取消并清理临时成果…";
            cancellation.Cancel();
        }

        TResult result = default!;
        ExceptionDispatchInfo? failure = null;
        bool finished = false;
        dialog.Closing += (_, args) =>
        {
            if (finished) return;
            args.Cancel = true;
            RequestCancel();
        };
        dialog.ContentRendered += async (_, _) =>
        {
            try
            {
                var progress = new Progress<string>(value =>
                {
                    if (!finished && !cancellation.IsCancellationRequested) detail.Text = value;
                });
                result = await Task.Run(() => work(progress, cancellation.Token));
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally { finished = true; dialog.Close(); }
        };
        dialog.ShowDialog();
        failure?.Throw();
        return result;
    }
}
