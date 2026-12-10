using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Media;
using Wpf = System.Windows.Controls;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Binding = System.Windows.Data.Binding;

namespace MagOps.Desktop.NativeWpf.Project;

internal static class NativeProjectUi
{
    private static readonly Brush Ink = ColorBrush("#19362F");
    private static readonly Brush Muted = ColorBrush("#536860");
    private static readonly Brush BorderBrush = ColorBrush("#DCE7DE");
    private static readonly Brush Accent = ColorBrush("#126650");

    internal static Wpf.StackPanel Page(string title, string? subtitle = null)
    {
        var stack = new Wpf.StackPanel { Margin = new Thickness(15, 11, 15, 16) };
        var heading = Text(title, 26, true);
        AutomationProperties.SetName(heading, title);
        stack.Children.Add(heading);
        if (subtitle is not null)
        {
            var lead = Text(subtitle, 12);
            lead.Foreground = Muted;
            lead.Margin = new Thickness(0, 4, 0, 8);
            stack.Children.Add(lead);
        }
        return stack;
    }

    internal static Wpf.TextBlock Text(string text, double size = 13, bool strong = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = Ink,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    internal static Wpf.Border Card(UIElement content) => new()
    {
        Background = Brushes.White,
        BorderBrush = BorderBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12),
        Margin = new Thickness(0, 5, 0, 6),
        Child = content,
    };

    internal static Wpf.ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = Wpf.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = Wpf.ScrollBarVisibility.Disabled,
    };

    internal static Wpf.WrapPanel Commands(params UIElement[] items)
    {
        var row = new Wpf.WrapPanel { Margin = new Thickness(0, 4, 0, 3) };
        foreach (var item in items)
            row.Children.Add(item);
        return row;
    }

    internal static Wpf.Button Button(string label, Action action, bool primary = false)
    {
        var button = new Wpf.Button
        {
            Content = label,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 5),
            MinHeight = 29,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = primary ? Brushes.White : Ink,
            Background = primary ? Accent : Brushes.White,
            BorderBrush = primary ? Accent : BorderBrush,
        };
        button.Click += (_, _) => action();
        return button;
    }

    internal static Wpf.TextBox TextBox(string name, int width = 0, bool readOnly = false)
    {
        var box = new Wpf.TextBox
        {
            MinHeight = 29,
            MinWidth = width,
            IsReadOnly = readOnly,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(5, 3, 5, 3),
            Margin = new Thickness(0, 0, 6, 5),
        };
        AutomationProperties.SetName(box, name);
        return box;
    }

    internal static Wpf.ComboBox Combo(string name, double width = 0)
    {
        var combo = new Wpf.ComboBox
        {
            MinHeight = 29,
            MinWidth = width,
            Margin = new Thickness(0, 0, 6, 5),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(combo, name);
        return combo;
    }

    internal static Wpf.TextBox Details(string name, double minHeight = 132)
    {
        var box = TextBox(name, readOnly: true);
        box.TextWrapping = TextWrapping.Wrap;
        box.AcceptsReturn = true;
        box.VerticalContentAlignment = VerticalAlignment.Top;
        box.VerticalScrollBarVisibility = Wpf.ScrollBarVisibility.Auto;
        box.MinHeight = minHeight;
        return box;
    }

    internal static Wpf.DataGrid Table(string name, params (string Title, string Path, double Weight)[] headers)
    {
        var grid = new Wpf.DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            SelectionMode = Wpf.DataGridSelectionMode.Single,
            SelectionUnit = Wpf.DataGridSelectionUnit.FullRow,
            GridLinesVisibility = Wpf.DataGridGridLinesVisibility.Horizontal,
            HeadersVisibility = Wpf.DataGridHeadersVisibility.Column,
            MinRowHeight = 29,
            MinColumnWidth = 67,
            EnableRowVirtualization = true,
            EnableColumnVirtualization = true,
            Background = Brushes.White,
            BorderBrush = BorderBrush,
            HorizontalGridLinesBrush = BorderBrush,
        };
        AutomationProperties.SetName(grid, name);
        Wpf.VirtualizingPanel.SetVirtualizationMode(grid, Wpf.VirtualizationMode.Recycling);
        foreach (var header in headers)
        {
            var binding = new Binding(header.Path);
            if (header.Path.EndsWith("Status", StringComparison.Ordinal) || header.Path is "Role" or "ProcessingStage")
                binding.Converter = new DisplayStatusConverter();
            grid.Columns.Add(new Wpf.DataGridTextColumn
            {
                Header = header.Title,
                Binding = binding,
                Width = new Wpf.DataGridLength(header.Weight, Wpf.DataGridLengthUnitType.Star),
            });
        }
        return grid;
    }

    internal static void ShowText(FrameworkElement source, string title, string message)
    {
        var content = Details(title, 150);
        content.Text = message;
        var body = new Wpf.DockPanel { Margin = new Thickness(15) };
        var close = Button("关闭", () => Window.GetWindow(content)?.Close(), true);
        close.IsCancel = true;
        close.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        Wpf.DockPanel.SetDock(close, Wpf.Dock.Bottom);
        body.Children.Add(close);
        body.Children.Add(content);
        var window = CreateDialog(source, title, body, 570, 370);
        window.ShowDialog();
    }

    internal static Window CreateDialog(FrameworkElement source, string title, object body, double width, double height)
    {
        var owner = Window.GetWindow(source);
        return new Window
        {
            Owner = owner,
            Title = title,
            Content = body,
            Width = width,
            Height = Math.Min(height, SystemParameters.WorkArea.Height * .9),
            MinWidth = 420,
            MinHeight = 200,
            ShowInTaskbar = false,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI, Microsoft YaHei UI"),
        };
    }

    private static SolidColorBrush ColorBrush(string hex)
    {
        var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private sealed class DisplayStatusConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string status ? UiText.Display(status) : "";
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }
}
