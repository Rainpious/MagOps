using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Wpf = System.Windows.Controls;
using WpfPrimitives = System.Windows.Controls.Primitives;
using Media = System.Windows.Media;

namespace MagOps.Desktop.NativeWpf;

// The old command model continues to own values and permissions. Only WPF elements are
// attached to the desktop. Operations run through the controllers that own the data.
internal sealed partial class NativeSpatialProjection : Wpf.ContentControl
{
    private readonly Dictionary<Forms.Control, NativeNode> nodes = [];
    private readonly DispatcherTimer refreshTimer;
    private readonly Forms.Control source;
    private NativeNode? root;
    private bool syncing;
    private bool queued;
    private bool paused;

    internal NativeSpatialProjection(Forms.Control source, bool scroll = false)
    {
        this.source = source;
        var host = new Wpf.ContentControl();
        Content = scroll ? Scroll(host) : host;
        refreshTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(380)
        };
        refreshTimer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            root ??= GetNode(source);
            host.Content = root.View;
            Refresh();
        };
        IsVisibleChanged += (_, _) => UpdateTimer();
        Unloaded += (_, _) => refreshTimer.Stop();
    }

    internal void Refresh()
    {
        paused = false;
        if (source.IsDisposed)
        {
            refreshTimer.Stop();
            return;
        }
        if (syncing) return;
        syncing = true;
        try
        {
            foreach (var disposed in nodes.Keys.Where(control => control.IsDisposed).ToArray())
            {
                Detach(nodes[disposed].View);
                nodes.Remove(disposed);
            }
            root?.Pull();
        }
        finally { syncing = false; }
        UpdateTimer();
    }

    internal void Pause()
    {
        paused = true;
        refreshTimer.Stop();
    }

    private void UpdateTimer()
    {
        if (IsLoaded && IsVisible && !paused && !source.IsDisposed)
            refreshTimer.Start();
        else
            refreshTimer.Stop();
    }

    private void RequestRefresh()
    {
        if (queued || !IsLoaded)
            return;
        queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            queued = false;
            if (IsLoaded && !paused)
                Refresh();
        });
    }

    private void Act(Action change)
    {
        if (syncing)
            return;
        try { change(); }
        finally { RequestRefresh(); }
    }

    private NativeNode GetNode(Forms.Control control)
    {
        if (nodes.TryGetValue(control, out var existing))
            return existing;
        var node = Build(control);
        nodes.Add(control, node);
        string accessible = control.AccessibleName ?? control.Name;
        if (!string.IsNullOrWhiteSpace(accessible))
            AutomationProperties.SetName(node.View, accessible);
        WireDrop(control, node.View);
        return node;
    }

    private NativeNode Build(Forms.Control control) => control switch
    {
        Forms.TabControl tabs => BuildTabs(tabs),
        Forms.TableLayoutPanel table => BuildTable(table),
        Forms.FlowLayoutPanel flow => BuildStack(flow),
        Forms.SplitContainer split => BuildSplit(split),
        Forms.GroupBox group => BuildGroup(group),
        Forms.TextBoxBase text => BuildText(text),
        Forms.RadioButton radio => BuildRadio(radio),
        Forms.CheckBox check => BuildCheck(check),
        Forms.Button button => BuildButton(button),
        Forms.ComboBox choices => BuildCombo(choices),
        Forms.NumericUpDown number => BuildNumber(number),
        Forms.DataGridView rows => BuildDataGrid(rows),
        Forms.ListView listView => BuildListView(listView),
        Forms.ListBox items => BuildList(items),
        Forms.Label label => BuildLabel(label),
        Forms.PictureBox picture => BuildPicture(picture),
        Forms.ProgressBar progress => BuildProgress(progress),
        Forms.DateTimePicker date => BuildDate(date),
        Forms.ToolStrip strip => BuildToolStrip(strip),
        _ => IsDrawingSurface(control) ? BuildRaster(control) : BuildContainer(control)
    };

    private static bool IsDrawingSurface(Forms.Control control) =>
        control.GetType().Assembly == typeof(NativeSpatialProjection).Assembly &&
        control.GetType().GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)?.DeclaringType?.Assembly
            == typeof(NativeSpatialProjection).Assembly &&
        control is not Forms.UserControl;

    private NativeNode BuildTable(Forms.TableLayoutPanel source)
    {
        var table = new Wpf.Grid();
        var panel = source.AutoScroll ? Scroll(table) : (FrameworkElement)table;
        string structure = "";
        return new(panel, () =>
        {
            var children = source.Controls.Cast<Forms.Control>().Where(IsLocallyVisible).ToArray();
            var cells = children.Select(child =>
            {
                var cell = source.GetCellPosition(child);
                if (cell.Column < 0 || cell.Row < 0)
                    cell = source.GetPositionFromControl(child);
                return (Child: child, Column: Math.Max(0, cell.Column), Row: Math.Max(0, cell.Row),
                    ColumnSpan: source.GetColumnSpan(child), RowSpan: source.GetRowSpan(child));
            }).ToArray();
            var rows = source.RowStyles.Cast<Forms.RowStyle>().Select(style => Measure(style.SizeType, style.Height)).ToArray();
            var columns = source.ColumnStyles.Cast<Forms.ColumnStyle>().Select(style => Measure(style.SizeType, style.Width)).ToArray();
            var key = string.Join('|', rows.Select(row => row.ToString())) + ";" + string.Join('|', columns.Select(column => column.ToString())) + ";" +
                string.Join('|', cells.Select(cell => $"{GetNode(cell.Child).Id}:{cell.Column}:{cell.Row}:{cell.ColumnSpan}:{cell.RowSpan}"));
            if (structure != key)
            {
                structure = key;
                table.Children.Clear();
                table.RowDefinitions.Clear();
                table.ColumnDefinitions.Clear();
                var rowCount = Math.Max(rows.Length, cells.Length == 0 ? 0 : cells.Max(cell => cell.Row + cell.RowSpan));
                var columnCount = Math.Max(columns.Length, cells.Length == 0 ? 0 : cells.Max(cell => cell.Column + cell.ColumnSpan));
                for (int row = 0; row < rowCount; row++)
                    table.RowDefinitions.Add(new Wpf.RowDefinition { Height = row < rows.Length ? rows[row] : GridLength.Auto });
                for (int column = 0; column < columnCount; column++)
                    table.ColumnDefinitions.Add(new Wpf.ColumnDefinition { Width = column < columns.Length ? columns[column] : columnCount == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                foreach (var cell in cells)
                {
                    var view = GetNode(cell.Child).View;
                    Detach(view, table);
                    Wpf.Grid.SetColumn(view, cell.Column);
                    Wpf.Grid.SetRow(view, cell.Row);
                    Wpf.Grid.SetColumnSpan(view, cell.ColumnSpan);
                    Wpf.Grid.SetRowSpan(view, cell.RowSpan);
                    table.Children.Add(view);
                }
            }
            foreach (var child in children)
                GetNode(child).Pull();
        });
    }

    private NativeNode BuildStack(Forms.FlowLayoutPanel source)
    {
        bool horizontal = source.FlowDirection is Forms.FlowDirection.LeftToRight or Forms.FlowDirection.RightToLeft;
        var direction = horizontal ? Wpf.Orientation.Horizontal : Wpf.Orientation.Vertical;
        Wpf.Panel panel = source.WrapContents ? new Wpf.WrapPanel { Orientation = direction } : new Wpf.StackPanel { Orientation = direction };
        var view = source.AutoScroll ? (FrameworkElement)Scroll(panel) : panel;
        return BuildChildren(source, view, panel, source.FlowDirection is Forms.FlowDirection.RightToLeft or Forms.FlowDirection.BottomUp);
    }

    private NativeNode BuildGroup(Forms.GroupBox source)
    {
        var panel = new Wpf.DockPanel { LastChildFill = true };
        var group = new Wpf.GroupBox { Content = panel, Padding = new Thickness(9), Margin = new Thickness(3) };
        var content = BuildChildren(source, group, panel);
        return new(group, () => { group.Header = source.Text; content.Pull(); });
    }

    private NativeNode BuildContainer(Forms.Control source)
    {
        var panel = new Wpf.DockPanel { LastChildFill = true };
        var view = source is Forms.ScrollableControl { AutoScroll: true } ? (FrameworkElement)Scroll(panel) : panel;
        return BuildChildren(source, view, panel);
    }

    private NativeNode BuildChildren(Forms.Control source, FrameworkElement view, Wpf.Panel host, bool reverse = false)
    {
        Forms.Control[] prior = [];
        return new(view, () =>
        {
            IEnumerable<Forms.Control> ordered = source.Controls.Cast<Forms.Control>().Where(IsLocallyVisible);
            if (host is Wpf.DockPanel)
                ordered = ordered.OrderBy(child => child.Dock == Forms.DockStyle.Fill);
            if (reverse)
                ordered = ordered.Reverse();
            var children = ordered.ToArray();
            if (!prior.SequenceEqual(children))
            {
                prior = children;
                host.Children.Clear();
                foreach (var child in children)
                {
                    var native = GetNode(child).View;
                    Detach(native, host);
                    if (host is Wpf.DockPanel)
                        Wpf.DockPanel.SetDock(native, child.Dock switch
                        {
                            Forms.DockStyle.Bottom => Wpf.Dock.Bottom, Forms.DockStyle.Right => Wpf.Dock.Right,
                            Forms.DockStyle.Left => Wpf.Dock.Left, _ => Wpf.Dock.Top
                        });
                    host.Children.Add(native);
                }
            }
            foreach (var child in children)
                GetNode(child).Pull();
        });
    }

    private NativeNode BuildSplit(Forms.SplitContainer source)
    {
        bool horizontal = source.Orientation == Forms.Orientation.Vertical;
        var grid = new Wpf.Grid();
        if (horizontal)
        {
            grid.ColumnDefinitions.Add(new Wpf.ColumnDefinition { Width = new GridLength(42, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new Wpf.ColumnDefinition { Width = new GridLength(6) });
            grid.ColumnDefinitions.Add(new Wpf.ColumnDefinition { Width = new GridLength(58, GridUnitType.Star) });
        }
        else
        {
            grid.RowDefinitions.Add(new Wpf.RowDefinition());
            grid.RowDefinitions.Add(new Wpf.RowDefinition { Height = new GridLength(6) });
            grid.RowDefinitions.Add(new Wpf.RowDefinition());
            grid.MinHeight = 330;
        }
        var first = GetNode(source.Panel1);
        var second = GetNode(source.Panel2);
        var divider = new Wpf.GridSplitter
        {
            Background = NativeInk.Line, HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch, VerticalAlignment = System.Windows.VerticalAlignment.Stretch
        };
        if (horizontal) { Wpf.Grid.SetColumn(divider, 1); Wpf.Grid.SetColumn(second.View, 2); }
        else { Wpf.Grid.SetRow(divider, 1); Wpf.Grid.SetRow(second.View, 2); }
        grid.Children.Add(first.View);
        grid.Children.Add(divider);
        grid.Children.Add(second.View);
        return new(grid, () =>
        {
            first.View.Visibility = source.Panel1Collapsed ? Visibility.Collapsed : Visibility.Visible;
            second.View.Visibility = source.Panel2Collapsed ? Visibility.Collapsed : Visibility.Visible;
            divider.Visibility = source.Panel1Collapsed || source.Panel2Collapsed ? Visibility.Collapsed : Visibility.Visible;
            if (!source.Panel1Collapsed) first.Pull();
            if (!source.Panel2Collapsed) second.Pull();
        });
    }

    private NativeNode BuildTabs(Forms.TabControl source)
    {
        var tabs = new Wpf.TabControl { Background = Media.Brushes.Transparent, BorderBrush = NativeInk.Line };
        Forms.TabPage[] prior = [];
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.Source == tabs && tabs.SelectedIndex >= 0 && tabs.SelectedIndex < source.TabCount)
                Act(() => source.SelectedIndex = tabs.SelectedIndex);
        };
        return new(tabs, () =>
        {
            var pages = source.TabPages.Cast<Forms.TabPage>().ToArray();
            if (!prior.SequenceEqual(pages))
            {
                prior = pages;
                tabs.Items.Clear();
                foreach (var page in pages)
                    tabs.Items.Add(new Wpf.TabItem { Header = page.Text });
            }
            var index = source.SelectedIndex;
            if (index < 0 && pages.Length > 0)
                source.SelectedIndex = index = 0;
            tabs.SelectedIndex = index;
            if (index >= 0 && index < pages.Length)
            {
                var selected = GetNode(pages[index]);
                if (tabs.Items[index] is Wpf.TabItem tab && !ReferenceEquals(tab.Content, selected.View))
                {
                    Detach(selected.View, tab);
                    tab.Content = selected.View;
                }
                selected.Pull();
            }
        });
    }

    private static void Detach(FrameworkElement view, DependencyObject? destination = null)
    {
        if (ReferenceEquals(view.Parent, destination)) return;
        switch (view.Parent)
        {
            case Wpf.Panel panel:
                panel.Children.Remove(view);
                break;
            case Wpf.Decorator decorator when ReferenceEquals(decorator.Child, view):
                decorator.Child = null;
                break;
            case Wpf.ContentControl content when ReferenceEquals(content.Content, view):
                content.Content = null;
                break;
        }
    }

    private static Wpf.ScrollViewer Scroll(FrameworkElement content) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = Wpf.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Wpf.ScrollBarVisibility.Auto,
        CanContentScroll = false
    };

    private static GridLength Measure(Forms.SizeType type, float size) => type switch
    {
        Forms.SizeType.Percent => new(Math.Max(.01, size), GridUnitType.Star),
        Forms.SizeType.Absolute => new(Math.Max(0, size)),
        _ => GridLength.Auto
    };

    private sealed class NativeNode(FrameworkElement view, Action pull)
    {
        private static int nextId;
        internal int Id { get; } = Interlocked.Increment(ref nextId);
        internal FrameworkElement View { get; } = view;
        internal void Pull() => pull();
    }

    private static readonly MethodInfo ReadState = typeof(Forms.Control).GetMethod("GetState", BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly object VisibleState = Enum.Parse(ReadState.GetParameters()[0].ParameterType, "Visible");

    private static bool IsLocallyVisible(Forms.Control control) => !control.IsDisposed &&
        (bool)ReadState.Invoke(control, [VisibleState])!;

    private static readonly Dictionary<string, MethodInfo> InputHooks = new(StringComparer.Ordinal);

    private static void InvokeHook(Forms.Control target, string eventName, EventArgs args)
    {
        if (!InputHooks.TryGetValue(eventName, out var callback))
            InputHooks[eventName] = callback = typeof(Forms.Control)
                .GetMethod(eventName, BindingFlags.NonPublic | BindingFlags.Instance)!;
        try { callback.Invoke(target, [args]); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
        }
    }

    private static class NativeInk
    {
        internal static readonly Media.Brush Line = Brush("#D9E4DD");
        internal static readonly Media.Brush Text = Brush("#243F36");
        internal static readonly Media.Brush Muted = Brush("#61766D");
        internal static readonly Media.Brush Primary = Brush("#126650");
        private static Media.Brush Brush(string hex)
        {
            var brush = (Media.Brush)new Media.BrushConverter().ConvertFromString(hex)!;
            brush.Freeze();
            return brush;
        }
    }
}
