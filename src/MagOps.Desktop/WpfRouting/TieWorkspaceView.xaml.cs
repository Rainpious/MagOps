using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Gdi = System.Drawing;
using GdiImaging = System.Drawing.Imaging;
using Wpf = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;

namespace MagOps.Desktop.WpfRouting;

public partial class TieWorkspaceView : Wpf.UserControl
{
    private readonly TieLineDesigner editor;
    private readonly Action returnToRoute;
    private readonly Action openAdvanced;
    private readonly Action<string> openDetail;
    private readonly TieFrontendActions? frontend;
    private TiePresentation? state;
    private int mapWidth;
    private int mapHeight;
    private DpiScale renderDpi;
    private bool refreshing;
    private bool pending;
    private bool mapDirty = true;
    private bool mapPressed;
    private bool attemptedLayout;
    private sealed record FlightStepRow(int Number, string Name);
    private bool subscribed;

    internal TieWorkspaceView(TieLineDesigner editor, Action returnToRoute, Action openAdvanced, Action<string> openDetail,
        TieFrontendActions? frontend = null)
    {
        this.editor = editor;
        this.returnToRoute = returnToRoute;
        this.openAdvanced = openAdvanced;
        this.openDetail = openDetail;
        this.frontend = frontend;
        InitializeComponent();
        ApplyDesktopTheme();
        if (editor.ReadTerrain != null)
        {
            TerrainSwitch.Visibility = Visibility.Visible;
            TerrainSwitch.Click += (_, _) =>
            {
                editor.TerrainToggle.Checked = TerrainSwitch.IsChecked == true;
                TerrainSwitch.IsChecked = editor.TerrainToggle.Checked;
            };
        }
        BuildLegend();
        Loaded += AttachPresentation;
        Unloaded += DetachPresentation;
        SizeChanged += (_, args) => ResizeSidebar(args.NewSize.Width);
        IsVisibleChanged += (_, _) => QueueRefresh();
        PreviewKeyDown += OnViewKeyDown;
    }

    private void AttachPresentation(object sender, RoutedEventArgs args)
    {
        if (!subscribed)
        {
            editor.PresentationChanged += OnPresentationChanged;
            SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
            subscribed = true;
        }
        ApplyDesktopTheme();
        ResizeSidebar(ActualWidth);
        QueueRefresh();
    }

    private void DetachPresentation(object sender, RoutedEventArgs args)
    {
        if (subscribed)
        {
            editor.PresentationChanged -= OnPresentationChanged;
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            subscribed = false;
        }
        CancelMapGesture();
    }

    private void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            Dispatcher.BeginInvoke(new Action(ApplyDesktopTheme));
    }

    private void ApplyDesktopTheme() => PreviewAppearance.Apply(this);

    private void ResizeSidebar(double width)
    {
        SidebarWidth.Width = new GridLength(Math.Clamp(width * .34, 196, 294));
        Page.Margin = width >= 680 ? new Thickness(12, 8, 12, 8) : new Thickness(6, 5, 6, 5);
        SpatialLabel.Visibility = width >= 680 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPresentationChanged(object? sender, EventArgs args) => QueueRefresh();

    private void QueueRefresh()
    {
        mapDirty = true;
        if (pending || !IsLoaded || !IsVisible || editor.IsDisposed)
            return;

        pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            pending = false;
            if (!IsLoaded || !IsVisible || editor.IsDisposed)
                return;
            SyncPresentation();
            RenderMap();
        }));
    }

    private void SyncPresentation()
    {
        var next = editor.GetPresentation();
        var prior = state;
        refreshing = true;
        try
        {
            WorkareaLabel.Text = next.Workarea;
            if (prior is null) LayoutSettings.IsExpanded = next.Flights.Count == 0;
            SpatialLabel.Text = next.SpatialReference;
            SpatialLabel.ToolTip = next.SpatialReference;
            if (prior?.Groups != next.Groups || attemptedLayout)
                GroupsInput.Text = next.Groups.ToString("0", CultureInfo.CurrentCulture);
            if (prior?.IntervalM != next.IntervalM || attemptedLayout)
                IntervalInput.Text = next.IntervalM.ToString("0.##", CultureInfo.CurrentCulture);
            attemptedLayout = false;

            StatusLabel.Text = editor.WpfMapPlacementPending || string.IsNullOrWhiteSpace(next.Status)
                ? next.Guide : next.Status;
            StatusLabel.ToolTip = string.Join(Environment.NewLine, new[] { next.Status, next.Guide }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal));
            bool hasFlights = next.Flights.Count > 0;
            bool hasLines = next.Lines.Count > 0;
            FlightHeader.Visibility = FlightSteps.Visibility = FlightDivider.Visibility =
                hasFlights ? Visibility.Visible : Visibility.Collapsed;
            DistanceUnit.Visibility = DistanceHeaders.Visibility = hasFlights ? Visibility.Visible : Visibility.Collapsed;
            FlightEmpty.Visibility = hasLines ? Visibility.Collapsed : Visibility.Visible;
            LineDetails.Visibility = EditDetails.Visibility = hasLines ? Visibility.Visible : Visibility.Collapsed;
            CrossingDetails.Visibility = hasLines && next.MainCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            CoverageLabel.Text = next.Coverage;
            OpenExportButton.Visibility = next.CanOpenExport ? Visibility.Visible : Visibility.Collapsed;

            if (prior is null || !SameFlights(prior.Flights, next.Flights))
                SortieList.ItemsSource = next.Flights;
            if (prior is null || !prior.Lines.SequenceEqual(next.Lines))
                LineList.ItemsSource = next.Lines;
            if (prior is null || !prior.CoverageRows.SequenceEqual(next.CoverageRows))
                CoverageList.ItemsSource = next.CoverageRows;
            SelectAndShow(SortieList, next.ActiveFlight);
            SelectAndShow(LineList, next.ActiveLine);
            SelectAndShow(CoverageList, next.ActiveMain);
            var selected = next.ActiveFlight >= 0 && next.ActiveFlight < next.Flights.Count
                ? next.Flights[next.ActiveFlight] : null;
            FlightId.Text = selected is null ? "" : $"{selected.Id} · {selected.Pair}";
            if (prior?.ActiveFlight != next.ActiveFlight || prior?.Flights != next.Flights)
                FlightSteps.ItemsSource = selected?.Steps.Select((step, index) => new FlightStepRow(index + 1, step)).ToArray();
            MapFrame.Cursor = editor.WpfMapPlacementPending ? WpfInput.Cursors.Cross : WpfInput.Cursors.Arrow;

            state = next;
            RefreshFrontend();
            TerrainSwitch.IsChecked = editor.TerrainToggle.Checked;
        }
        finally
        {
            refreshing = false;
        }
    }

    internal void RefreshFrontend()
    {
        if (state is not { } next) return;
        var status = frontend?.Read();
        if (status is not null)
        {
            ProjectStateLabel.Visibility = Visibility.Visible;
            ProjectStateLabel.Text = string.IsNullOrEmpty(status.FileName)
                ? status.Status : $"{status.FileName}  ·  {status.Status}";
            OpenBrowserButton.Visibility = status.ShowBrowser ? Visibility.Visible : Visibility.Collapsed;
            OpenBrowserButton.IsEnabled = status.CanOpenBrowser;
            OpenBrowserButton.ToolTip = status.CanOpenBrowser
                ? "用当前已保存的航线工程打开浏览器工作台" : "先保存当前切割线工程";
        }
        bool canSave = status?.CanSave ?? next.CanSave;
        SaveButton.Content = status is null ? next.SaveText : "保存设计";
        SaveButton.IsEnabled = canSave;
        SaveButton.Visibility = canSave ? Visibility.Visible : Visibility.Collapsed;
        ExportButton.IsEnabled = next.CanExport;
        ExportButton.Visibility = next.CanExport ? Visibility.Visible : Visibility.Collapsed;
        bool empty = next.Flights.Count == 0 && !next.CanSave;
        CenterButton.Style = ButtonStyle(empty);
        SaveButton.Style = ButtonStyle(canSave && !empty);
        ExportButton.Style = ButtonStyle(next.CanExport && !canSave);
    }

    private Style ButtonStyle(bool primary) => (Style)FindResource(primary ? "TiePrimary" : "TieButton");

    private static bool SameFlights(IReadOnlyList<TieFlightDisplay> oldFlights, IReadOnlyList<TieFlightDisplay> nextFlights)
    {
        if (oldFlights.Count != nextFlights.Count)
            return false;
        for (int index = 0; index < oldFlights.Count; index++)
        {
            var oldFlight = oldFlights[index];
            var newFlight = nextFlights[index];
            if (oldFlight.Id != newFlight.Id || oldFlight.Pair != newFlight.Pair ||
                oldFlight.Length != newFlight.Length || oldFlight.ExportLength != newFlight.ExportLength ||
                !oldFlight.Steps.SequenceEqual(newFlight.Steps))
                return false;
        }
        return true;
    }

    private static void SelectAndShow(Wpf.ListBox list, int index)
    {
        if (list.SelectedIndex == index)
            return;
        list.SelectedIndex = index;
        if (index >= 0 && index < list.Items.Count)
            list.ScrollIntoView(list.Items[index]);
    }

    private void UpdateLayoutCommand(bool onMap)
    {
        if (!decimal.TryParse(GroupsInput.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var groups)
            || groups is < 1 or > 500)
        {
            ShowValidation("组数请输入 1 至 500 的整数。", GroupsInput);
            return;
        }

        if (!decimal.TryParse(IntervalInput.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var interval)
            || interval is < .01m or > 100000000)
        {
            ShowValidation("组内线距请输入 0.01 至 100000000 m。", IntervalInput);
            return;
        }

        attemptedLayout = true;
        editor.ApplyWpfLayout(groups, interval, onMap);
        MapFrame.Cursor = editor.WpfMapPlacementPending ? WpfInput.Cursors.Cross : WpfInput.Cursors.Arrow;
        if (onMap)
            MapFrame.Focus();
        QueueRefresh();
    }

    private void ShowValidation(string message, Wpf.TextBox field)
    {
        StatusLabel.Text = message;
        field.Focus();
        field.SelectAll();
    }

    private void CenterClick(object sender, RoutedEventArgs args) => UpdateLayoutCommand(false);
    private void ChooseMapClick(object sender, RoutedEventArgs args) => UpdateLayoutCommand(true);
    private void AdvancedClick(object sender, RoutedEventArgs args) => openAdvanced();
    private void FlightDetailClick(object sender, RoutedEventArgs args) => openDetail("flight");
    private void CutsDetailClick(object sender, RoutedEventArgs args) => openDetail("cuts");
    private void ReturnClick(object sender, RoutedEventArgs args) => returnToRoute();
    private void SaveClick(object sender, RoutedEventArgs args)
    {
        if (frontend is null) editor.SaveFromWpf();
        else frontend.Save();
        QueueRefresh();
    }

    private void OpenBrowserClick(object sender, RoutedEventArgs args) => frontend?.OpenBrowser();
    private void ExportClick(object sender, RoutedEventArgs args) => editor.ExportFromWpf();
    private void OpenExportClick(object sender, RoutedEventArgs args) => editor.OpenExportFromWpf();
    private void LegendClick(object sender, RoutedEventArgs args)
    {
        if (!LegendPopup.IsOpen) BuildLegend();
        LegendPopup.IsOpen = !LegendPopup.IsOpen;
    }

    private void FlightSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!refreshing && SortieList.SelectedIndex >= 0)
            editor.SelectWpfFlight(SortieList.SelectedIndex);
    }

    private void LineSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!refreshing && LineList.SelectedIndex >= 0)
            editor.SelectWpfLine(LineList.SelectedIndex);
    }

    private void CoverageSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!refreshing && CoverageList.SelectedIndex >= 0)
            editor.SelectWpfMain(CoverageList.SelectedIndex);
    }

    private void MapSizeChanged(object sender, SizeChangedEventArgs args) => QueueRefresh();

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        QueueRefresh();
    }

    private bool RenderMap()
    {
        var dpi = VisualTreeHelper.GetDpi(MapFrame);
        var width = (int)Math.Round(MapFrame.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Round(MapFrame.ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0)
            return false;

        if (!mapDirty && width == mapWidth && height == mapHeight && renderDpi.DpiScaleX == dpi.DpiScaleX)
            return true;

        using var bitmap = editor.RenderForWpf(width, height, (float)dpi.PixelsPerInchX);
        var pixels = new Gdi.Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var region = bitmap.LockBits(pixels, GdiImaging.ImageLockMode.ReadOnly, GdiImaging.PixelFormat.Format32bppPArgb);
        try
        {
            var source = MapImage.Source as WriteableBitmap;
            if (source is null || source.PixelWidth != width || source.PixelHeight != height
                || source.DpiX != dpi.PixelsPerInchX || source.DpiY != dpi.PixelsPerInchY)
                source = new WriteableBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32, null);

            source.WritePixels(new Int32Rect(0, 0, width, height), region.Scan0, region.Stride * height, region.Stride, 0, 0);
            MapImage.Source = source;
            mapWidth = width;
            mapHeight = height;
            renderDpi = dpi;
            mapDirty = false;
            if (LegendPopup.IsOpen) BuildLegend();
        }
        finally
        {
            bitmap.UnlockBits(region);
        }
        return true;
    }

    private void ForwardMapPoint(string phase, WpfInput.MouseEventArgs args)
    {
        var location = args.GetPosition(MapFrame);
        int x = (int)Math.Floor(location.X * mapWidth / MapFrame.ActualWidth);
        int y = (int)Math.Floor(location.Y * mapHeight / MapFrame.ActualHeight);
        editor.ForwardWpfMapMouse(phase, x, y);
        QueueRefresh();
    }

    private void MapDown(object sender, MouseButtonEventArgs args)
    {
        if (!RenderMap())
            return;
        MapFrame.Focus();
        mapPressed = MapFrame.CaptureMouse();
        ForwardMapPoint("down", args);
        if (!mapPressed)
            editor.CancelWpfMapGesture();
        args.Handled = true;
    }

    private void MapMove(object sender, WpfInput.MouseEventArgs args)
    {
        if (mapPressed)
            ForwardMapPoint("move", args);
    }

    private void MapUp(object sender, MouseButtonEventArgs args)
    {
        if (!mapPressed)
            return;
        mapPressed = false;
        try
        {
            ForwardMapPoint("up", args);
        }
        finally
        {
            MapFrame.ReleaseMouseCapture();
        }
        args.Handled = true;
    }

    private void MapCaptureLost(object sender, WpfInput.MouseEventArgs args)
    {
        if (mapPressed)
            CancelMapGesture();
    }

    private void OnViewKeyDown(object sender, WpfInput.KeyEventArgs args)
    {
        if (args.Key != Key.Escape || (!mapPressed && !editor.WpfMapPlacementPending))
            return;
        CancelMapGesture();
        args.Handled = true;
    }

    private void CancelMapGesture()
    {
        if (!mapPressed && !editor.WpfMapPlacementPending)
            return;
        mapPressed = false;
        if (!editor.IsDisposed)
            editor.CancelWpfMapGesture();
        if (MapFrame.IsMouseCaptured)
            MapFrame.ReleaseMouseCapture();
        MapFrame.Cursor = WpfInput.Cursors.Arrow;
    }

    private void BuildLegend()
    {
        var items = editor.WpfLegendLayers.Select(ink => PreviewMapFrame.MapLayer(ink));
        if (editor.TerrainLegend is { } legend) items = items.Prepend(legend);
        PreviewLegendPresentation.Fill(LegendItems, items);
        AutomationProperties.SetName(LegendItems, "航线地图图例");
    }
}
