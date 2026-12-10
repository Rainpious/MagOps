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

    private void ApplyDesktopTheme()
    {
        bool highContrast = SystemParameters.HighContrast;
        void SetBrush(string key, Gdi.Color token, WpfMedia.Brush system)
        {
            var brush = new WpfMedia.SolidColorBrush(WpfMedia.Color.FromArgb(token.A, token.R, token.G, token.B));
            brush.Freeze();
            Resources[key] = highContrast ? system : brush;
        }

        Resources["TieFont"] = new WpfMedia.FontFamily($"{UiTheme.BodyFont.FontFamily.Name}, Segoe UI");
        Resources["TieTitleSize"] = UiTheme.TitleFont.SizeInPoints * (96d / 72d);
        Resources["TieSectionSize"] = UiTheme.SectionFont.SizeInPoints * (96d / 72d);
        Resources["TieBodySize"] = UiTheme.BodyFont.SizeInPoints * (96d / 72d);
        Resources["TieCaptionSize"] = UiTheme.CaptionFont.SizeInPoints * (96d / 72d);
        Resources["TieButtonHeight"] = (double)UiTheme.ButtonHeight;
        SetBrush("TieWorkspace", UiTheme.Workspace, System.Windows.SystemColors.ControlBrush);
        SetBrush("TieSurface", UiTheme.Surface, System.Windows.SystemColors.WindowBrush);
        SetBrush("TieMutedSurface", UiTheme.SurfaceMuted, System.Windows.SystemColors.ControlBrush);
        SetBrush("TieText", UiTheme.TextPrimary, System.Windows.SystemColors.WindowTextBrush);
        SetBrush("TieMuted", UiTheme.TextSecondary, System.Windows.SystemColors.WindowTextBrush);
        SetBrush("TieAccent", UiTheme.Accent, System.Windows.SystemColors.HighlightBrush);
        SetBrush("TieOnAccent", Gdi.Color.White, System.Windows.SystemColors.HighlightTextBrush);
        SetBrush("TieRule", UiTheme.Border, System.Windows.SystemColors.WindowTextBrush);
        SetBrush("TieOutline", UiTheme.BorderStrong, System.Windows.SystemColors.WindowTextBrush);
        SetBrush("TieFocus", UiTheme.AccentHover, System.Windows.SystemColors.HotTrackBrush);
        SetBrush("TieSelection", UiTheme.AccentSoft, System.Windows.SystemColors.ControlBrush);
    }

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
    private void LegendClick(object sender, RoutedEventArgs args) => LegendPopup.IsOpen = !LegendPopup.IsOpen;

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
        var entries = new (string Label, string Color, double[] Dash)[]
        {
            ("工区边界", "#495967", []),
            ("当前执行段", "#006B6F", []),
            ("其他切割线", "#79A0A1", []),
            ("切割线外延", "#006B6F", [5, 3]),
            ("连接段", "#AE2067", [3, 2]),
            ("接入 / 返航", "#5B6775", [1, 2]),
            ("正式测线 · 零交会", "#6D4B9E", [4, 2, 1, 2]),
            ("正式测线 · 一次交会", "#407494", [4, 2]),
            ("正式测线 · 至少两次交会", "#A4B2BB", []),
            ("选中正式测线", "#234694", []),
            ("起降点", "#2B6D38", []),
            ("整组拖动手柄", "#25518C", []),
            ("母线切点", "#6E3798", []),
        };
        foreach (var (label, color, dash) in entries)
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var sample = new Line
            {
                X1 = 0,
                X2 = 17,
                Y1 = 3,
                Y2 = 3,
                Stroke = (WpfMedia.Brush)new WpfMedia.BrushConverter().ConvertFromString(color)!,
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection(dash),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(sample, Dock.Left);
            row.Children.Add(sample);
            row.Children.Add(new TextBlock { Text = label });
            LegendItems.Children.Add(row);
        }
        AutomationProperties.SetName(LegendItems, "航线地图图例");
    }
}
