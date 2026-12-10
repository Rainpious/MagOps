using System.ComponentModel;
using System.Windows.Threading;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;

namespace MagOps.Desktop.NativeWpf;

internal sealed record NativePage(Wpf.FrameworkElement View, Action Refresh, Action? Deactivate = null);
internal sealed record NativeChoice(string Key, string Label);
internal sealed record NativeOasisLaunch(string Project, string Area, string Csv, string Sha256);
internal sealed record NativeShellState(IReadOnlyList<NativeChoice> Projects, string Project,
    IReadOnlyList<NativeChoice> Workareas, string Workarea, string Status, string Context, bool SaveElsewhere);

internal partial class WorkbenchWindow
{
    private readonly MainForm controller;
    private readonly string? startupRoute;
    private readonly string? startupBoundary;
    private readonly Dictionary<string, Func<NativePage>> factories;
    private readonly Dictionary<string, NativePage> opened = new(StringComparer.Ordinal);
    private readonly ShellItem[] navigation;
    private NativeShellState? lastShell;
    private string currentFeature = "";
    private bool synchronizing;
    private bool refreshPending;
    internal NativeOasisLaunch? StartupOasis { get; init; }

    internal WorkbenchWindow(MainForm controller, string? startupRoute = null, string? startupBoundary = null)
    {
        this.controller = controller;
        this.startupRoute = startupRoute;
        this.startupBoundary = startupBoundary;
        factories = controller.NativePageFactories();
        navigation = NavigationModel.Current.Where(definition => !definition.Frozen && factories.ContainsKey(definition.FeatureId))
            .OrderBy(definition => definition.Order)
            .Select(definition => new ShellItem(definition.FeatureId, definition.Title, FeatureIcon(definition.FeatureId))).ToArray();
        InitializeComponent();
        Navigation.ItemsSource = navigation;
        Loaded += OnLoaded;
        controller.NativeStateChanged += OnControllerChanged;
        PreviewKeyDown += OnShellKey;
        SizeChanged += (_, _) =>
        {
            bool compact = ActualWidth < 980;
            NavigationColumn.Width = new Wpf.GridLength(compact ? 59 : 181);
            Brand.Visibility = compact ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
            Navigation.Tag = compact ? "Compact" : "";
        };
    }

    private static string FeatureIcon(string featureId) => featureId switch
    {
        FeatureIds.ProjectDashboard => "\uE80F",
        FeatureIds.ArtifactWorkspace => "\uE8B7",
        FeatureIds.DepartureReadiness => "\uE73E",
        FeatureIds.Coordinates => "\uE909",
        FeatureIds.RouteDesign => "\uE9D2",
        FeatureIds.FieldOperations => "\uE707",
        FeatureIds.SegmentationProcessing => "\uE8EF",
        FeatureIds.OasisProcessing => "\uEB9F",
        FeatureIds.ReportCompilation => "\uE8A5",
        FeatureIds.QualityChecks => "\uE9D9",
        _ => "\uE946"
    };

    private void OnLoaded(object sender, Wpf.RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        controller.AttachNativeWorkbench(this);
        SelectPage(controller.NativeActiveFeature);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (StartupOasis is { } oasis)
                controller.OpenNativeOasisProject(oasis, () => SelectPage(FeatureIds.OasisProcessing));
            else if (startupRoute is null)
                controller.RestoreNativeWorkbench();
            else
                controller.OpenNativeTieProject(startupRoute, startupBoundary, () => SelectPage(FeatureIds.RouteDesign));
            SynchronizeShell();
        }));
    }

    private void OnControllerChanged(object? sender, EventArgs e)
    {
        if (refreshPending)
            return;
        refreshPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            refreshPending = false;
            if (!IsLoaded)
                return;
            SynchronizeShell();
        }));
    }

    private void SynchronizeShell()
    {
        var next = controller.ReadNativeShell();
        synchronizing = true;
        try
        {
            if (lastShell is null || !lastShell.Projects.SequenceEqual(next.Projects))
                ProjectSelector.ItemsSource = next.Projects;
            ProjectSelector.SelectedItem = next.Projects.FirstOrDefault(row => row.Key == next.Project);
            if (lastShell is null || !lastShell.Workareas.SequenceEqual(next.Workareas))
                WorkareaSelector.ItemsSource = next.Workareas;
            WorkareaSelector.SelectedItem = next.Workareas.FirstOrDefault(row => row.Key == next.Workarea);
            OperationStatus.Text = next.Status;
            ContextStatus.Text = next.Context;
            SaveElsewhereMenu.IsChecked = next.SaveElsewhere;
            lastShell = next;
        }
        finally { synchronizing = false; }

        if (currentFeature != controller.NativeActiveFeature && factories.ContainsKey(controller.NativeActiveFeature))
            SelectPage(controller.NativeActiveFeature);
        else if (opened.TryGetValue(currentFeature, out var page))
            page.Refresh();
    }

    private void SelectPage(string featureId)
    {
        if (!factories.TryGetValue(featureId, out var create))
        {
            if (navigation.Length == 0)
                return;
            featureId = navigation[0].FeatureId;
            create = factories[featureId];
        }
        if (currentFeature == featureId)
            return;

        if (opened.TryGetValue(currentFeature, out var previous))
            previous.Deactivate?.Invoke();

        if (!opened.TryGetValue(featureId, out var page))
        {
            page = create();
            opened.Add(featureId, page);
        }

        currentFeature = featureId;
        synchronizing = true;
        try { Navigation.SelectedItem = navigation.First(row => row.FeatureId == featureId); }
        finally { synchronizing = false; }

        PageHost.Content = page.View;
        page.Refresh();
    }

    private void NavigationChanged(object sender, WpfControls.SelectionChangedEventArgs e)
    {
        if (synchronizing || !IsLoaded || Navigation.SelectedItem is not ShellItem item)
            return;
        if (controller.NavigateNative(item.FeatureId))
            SelectPage(item.FeatureId);
        else
            ResetNavigationSelection();
    }

    private void ResetNavigationSelection()
    {
        synchronizing = true;
        try { Navigation.SelectedItem = navigation.FirstOrDefault(row => row.FeatureId == currentFeature); }
        finally { synchronizing = false; }
    }

    private void ProjectChanged(object sender, WpfControls.SelectionChangedEventArgs e)
    {
        if (!synchronizing && ProjectSelector.SelectedItem is NativeChoice choice)
            Execute(() => controller.SelectNativeProject(choice.Key));
    }

    private void WorkareaChanged(object sender, WpfControls.SelectionChangedEventArgs e)
    {
        if (!synchronizing && WorkareaSelector.SelectedItem is NativeChoice choice)
            Execute(() => controller.SelectNativeWorkarea(choice.Key));
    }

    private void Execute(Action action)
    {
        action();
        SynchronizeShell();
    }

    private async void OnShellKey(object sender, WpfInput.KeyEventArgs e)
    {
        if (e.Key == WpfInput.Key.F5 && controller.NativeHasProject)
        {
            Execute(() => controller.NativeCommand("refresh"));
            e.Handled = true;
        }
        else if (e.Key == WpfInput.Key.O && WpfInput.Keyboard.Modifiers == WpfInput.ModifierKeys.Control)
        {
            Execute(() => controller.NativeCommand("open"));
            e.Handled = true;
        }
        else if (e.Key == WpfInput.Key.S && controller.NativeHasProject &&
                 WpfInput.Keyboard.Modifiers == (WpfInput.ModifierKeys.Control | WpfInput.ModifierKeys.Shift))
        {
            e.Handled = true;
            await controller.NativeScan(false);
            SynchronizeShell();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (controller.NativeOwner is not null && !controller.CloseNativeWorkbench())
            e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        controller.NativeStateChanged -= OnControllerChanged;
        if (opened.TryGetValue(currentFeature, out var page))
            page.Deactivate?.Invoke();
        controller.DetachNativeWorkbench();
        base.OnClosed(e);
    }

    private void OpenProjectClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("open"));
    private void RefreshClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("refresh"));
    private void InitializeClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("initialize"));
    private void NewProjectClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("new-project"));
    private void NewWorkareaClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("new-workarea"));
    private void OpenWorkareaClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("open-workarea"));
    private void SettingsClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("settings"));
    private void RenameProjectClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("rename-project"));
    private void RenameWorkareaClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("rename-workarea"));
    private void MeridianClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("meridian"));
    private void LatestClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("latest"));
    private void CurrentDirectoryClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("workarea-directory"));
    private void ImportRouteClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("import-route"));
    private void HandoffClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeCommand("handoff"));
    private void SaveElsewhereClick(object s, Wpf.RoutedEventArgs e) => Execute(() => controller.NativeSaveElsewhere(SaveElsewhereMenu.IsChecked));
    private async void ScanClick(object s, Wpf.RoutedEventArgs e) { await controller.NativeScan(false); SynchronizeShell(); }
    private async void HashScanClick(object s, Wpf.RoutedEventArgs e) { await controller.NativeScan(true); SynchronizeShell(); }

    private void ToolsClick(object s, Wpf.RoutedEventArgs e)
    {
        ToolsButton.ContextMenu.PlacementTarget = ToolsButton;
        ToolsButton.ContextMenu.IsOpen = true;
    }

    private sealed record ShellItem(string FeatureId, string Title, string Icon);
}
