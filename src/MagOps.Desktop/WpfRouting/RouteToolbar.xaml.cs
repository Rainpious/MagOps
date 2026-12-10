using System.IO;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;

namespace MagOps.Desktop.WpfRouting;

internal partial class RouteToolbar : WpfControls.UserControl
{
    private bool _syncing;

    internal event Action<int>? LayoutRequested;
    internal event Action<string?>? ProjectRequested;
    internal event Action? GenerateRequested;
    internal event Action? ChecksRequested;

    public RouteToolbar() => InitializeComponent();

    internal void ShowLayout(int index)
    {
        _syncing = true;
        try
        {
            LayoutSelector.SelectedIndex = index;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnLayoutChanged(object sender, WpfControls.SelectionChangedEventArgs e)
    {
        if (!_syncing && LayoutSelector.SelectedIndex >= 0)
            LayoutRequested?.Invoke(LayoutSelector.SelectedIndex);
    }

    private void OnLoadProject(object sender, Wpf.RoutedEventArgs e) => ProjectRequested?.Invoke(null);
    private void OnGenerate(object sender, Wpf.RoutedEventArgs e) => GenerateRequested?.Invoke();
    private void OnDesignChecks(object sender, Wpf.RoutedEventArgs e) => ChecksRequested?.Invoke();

    private void OnProjectDragOver(object sender, Wpf.DragEventArgs e)
    {
        e.Effects = DroppedProject(e) is null ? Wpf.DragDropEffects.None : Wpf.DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnProjectDrop(object sender, Wpf.DragEventArgs e)
    {
        if (DroppedProject(e) is { } path)
            ProjectRequested?.Invoke(path);
        e.Handled = true;
    }

    private static string? DroppedProject(Wpf.DragEventArgs e) =>
        e.Data.GetData(Wpf.DataFormats.FileDrop) is string[] { Length: 1 } paths
            && Path.GetExtension(paths[0]).Equals(".json", StringComparison.OrdinalIgnoreCase)
            ? paths[0]
            : null;
}
