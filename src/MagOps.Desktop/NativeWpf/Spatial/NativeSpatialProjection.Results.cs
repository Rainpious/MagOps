using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Binding = System.Windows.Data.Binding;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;
using Wpf = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using Drawing = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace MagOps.Desktop.NativeWpf;

internal sealed partial class NativeSpatialProjection
{
    private NativeNode BuildList(Forms.ListBox source)
    {
        var list = new Wpf.ListBox { BorderBrush = NativeInk.Line, MinHeight = 74, Margin = new Thickness(2) };
        list.SelectionMode = source.SelectionMode is Forms.SelectionMode.MultiExtended or Forms.SelectionMode.MultiSimple
            ? Wpf.SelectionMode.Extended : Wpf.SelectionMode.Single;
        var snapshot = Array.Empty<string>();
        list.SelectionChanged += (_, _) => Act(() =>
        {
            if (source.SelectionMode == Forms.SelectionMode.None) return;
            if (list.SelectionMode == Wpf.SelectionMode.Single)
            {
                source.SelectedIndex = list.SelectedIndex;
                return;
            }
            foreach (string item in list.Items)
                if (list.Items.IndexOf(item) is var index && index >= 0 && index < source.Items.Count)
                    source.SetSelected(index, list.SelectedItems.Contains(item));
        });
        list.MouseDoubleClick += (_, _) => Act(() => InvokeHook(source, "OnDoubleClick", EventArgs.Empty));
        return new(list, () =>
        {
            var values = source.Items.Cast<object>().Select(item => source.GetItemText(item) ?? string.Empty).ToArray();
            if (!snapshot.SequenceEqual(values))
            {
                snapshot = values;
                list.ItemsSource = snapshot;
            }
            if (list.SelectionMode == Wpf.SelectionMode.Single)
                list.SelectedIndex = source.SelectedIndex;
            else if (!list.SelectedItems.Cast<object>().SequenceEqual(source.SelectedIndices.Cast<int>().Select(i => list.Items[i])))
            {
                list.SelectedItems.Clear();
                foreach (int index in source.SelectedIndices) list.SelectedItems.Add(list.Items[index]);
            }
            list.IsEnabled = source.Enabled;
        });
    }

    private NativeNode BuildListView(Forms.ListView source)
    {
        var list = new Wpf.ListView { BorderBrush = NativeInk.Line, MinHeight = 85, Margin = new Thickness(2) };
        if (source.MultiSelect) list.SelectionMode = Wpf.SelectionMode.Extended;
        var display = new Wpf.GridView();
        list.View = display;
        var columns = Array.Empty<string>();
        var rows = Array.Empty<NativeGridRow>();
        list.SelectionChanged += (_, _) => Act(() =>
        {
            if (list.SelectedItem is not NativeGridRow selected || selected.Index >= source.Items.Count) return;
            foreach (Forms.ListViewItem item in source.Items)
                item.Selected = false;
            foreach (NativeGridRow item in list.SelectedItems)
                source.Items[item.Index].Selected = true;
            source.Items[selected.Index].Focused = true;
        });
        list.MouseDoubleClick += (_, _) => Act(() => InvokeHook(source, "OnDoubleClick", EventArgs.Empty));
        return new(list, () =>
        {
            var headers = source.Columns.Cast<Forms.ColumnHeader>().Select(header => header.Text).DefaultIfEmpty("项目").ToArray();
            if (!columns.SequenceEqual(headers))
            {
                columns = headers;
                display.Columns.Clear();
                for (int index = 0; index < columns.Length; index++)
                    display.Columns.Add(new Wpf.GridViewColumn
                    {
                        Header = columns[index], DisplayMemberBinding = new Binding($"Values[{index}]")
                    });
            }
            var items = source.Items.Cast<Forms.ListViewItem>().Select(item =>
                new NativeGridRow(item.Index, item.SubItems.Cast<Forms.ListViewItem.ListViewSubItem>()
                    .Select(subitem => (object?)subitem.Text).ToArray())).ToArray();
            if (!RowsMatch(rows, items))
            {
                rows = items;
                list.ItemsSource = rows;
            }
            list.IsEnabled = source.Enabled;
            if (source.SelectedIndices.Count is 1 && source.SelectedIndices[0] < rows.Length)
                list.SelectedItem = rows[source.SelectedIndices[0]];
        });
    }

    private sealed record NativeGridRow(int Index, object?[] Values);

    private static bool RowsMatch(IReadOnlyList<NativeGridRow> first, IReadOnlyList<NativeGridRow> second) =>
        first.Count == second.Count && first.Zip(second).All(pair =>
            pair.First.Index == pair.Second.Index && pair.First.Values.SequenceEqual(pair.Second.Values));

    private NativeNode BuildDataGrid(Forms.DataGridView source)
    {
        var grid = new Wpf.DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            CanUserSortColumns = false, MinHeight = 106, Margin = new Thickness(2),
            GridLinesVisibility = Wpf.DataGridGridLinesVisibility.Horizontal,
            HeadersVisibility = Wpf.DataGridHeadersVisibility.Column, BorderBrush = NativeInk.Line,
            Background = System.Windows.Media.Brushes.White,
            SelectionUnit = Wpf.DataGridSelectionUnit.FullRow, SelectionMode = Wpf.DataGridSelectionMode.Single
        };
        if (source.MultiSelect) grid.SelectionMode = Wpf.DataGridSelectionMode.Extended;
        Wpf.VirtualizingPanel.SetIsVirtualizing(grid, true);
        Wpf.VirtualizingPanel.SetVirtualizationMode(grid, Wpf.VirtualizationMode.Recycling);
        Forms.DataGridViewColumn[] modelColumns = [];
        var snapshot = Array.Empty<NativeGridRow>();
        bool stale = true;
        Forms.CurrencyManager? bindingManager = null;
        void BindingItemsChanged(object? sender, Forms.ItemChangedEventArgs args) { stale = true; RequestRefresh(); }
        source.Disposed += (_, _) => { if (bindingManager is not null) bindingManager.ItemChanged -= BindingItemsChanged; };
        source.DataSourceChanged += (_, _) => stale = true;
        source.RowsAdded += (_, _) => stale = true;
        source.RowsRemoved += (_, _) => stale = true;
        source.CellValueChanged += (_, _) => stale = true;
        source.ColumnAdded += (_, _) => stale = true;
        source.ColumnRemoved += (_, _) => stale = true;

        void ActivateRow(NativeGridRow selected)
        {
            if (selected.Index < 0 || selected.Index >= source.Rows.Count) return;
            var row = source.Rows[selected.Index];
            var firstVisible = row.Cells.Cast<Forms.DataGridViewCell>().FirstOrDefault(cell => cell.Visible);
            if (firstVisible is null) return;
            if (source.CurrentCell?.RowIndex != selected.Index)
                source.CurrentCell = firstVisible;
            if (!row.Selected) row.Selected = true;
        }

        grid.SelectionChanged += (_, _) => Act(() =>
        {
            if (grid.SelectedItem is not NativeGridRow selected) return;
            if (source.MultiSelect)
            {
                source.ClearSelection();
                foreach (NativeGridRow item in grid.SelectedItems)
                    if (item.Index < source.Rows.Count) source.Rows[item.Index].Selected = true;
            }
            ActivateRow(selected);
        });
        grid.MouseDoubleClick += (_, _) => Act(() =>
        {
            if (grid.SelectedItem is not NativeGridRow row || row.Index >= source.Rows.Count || modelColumns.Length == 0)
                return;
            int index = grid.CurrentColumn?.DisplayIndex ?? 0;
            var column = modelColumns[Math.Clamp(index, 0, modelColumns.Length - 1)];
            InvokeHook(source, "OnDoubleClick", EventArgs.Empty);
            InvokeGridCellDoubleClick(source, new Forms.DataGridViewCellEventArgs(column.Index, row.Index));
        });
        grid.CellEditEnding += (_, args) => Act(() =>
        {
            int index = args.Column.DisplayIndex;
            if (args.EditAction != Wpf.DataGridEditAction.Commit || args.Row.Item is not NativeGridRow edited
                || edited.Index >= source.Rows.Count || index < 0 || index >= modelColumns.Length
                || args.EditingElement is not Wpf.TextBox entry)
                return;
            var cell = source.Rows[edited.Index].Cells[modelColumns[index].Index];
            if (cell.ReadOnly || !TryGridValue(entry.Text, cell.ValueType, out var value))
            {
                args.Cancel = true;
                return;
            }
            cell.Value = value;
            stale = true;
        });

        return new(grid, () =>
        {
            if (source.BindingContext is null)
                source.BindingContext = new Forms.BindingContext();
            var manager = source.DataSource is { } data ? source.BindingContext[data, source.DataMember] as Forms.CurrencyManager : null;
            if (!ReferenceEquals(bindingManager, manager))
            {
                if (bindingManager is not null) bindingManager.ItemChanged -= BindingItemsChanged;
                bindingManager = manager;
                if (bindingManager is not null) bindingManager.ItemChanged += BindingItemsChanged;
                stale = true;
            }
            grid.IsReadOnly = source.ReadOnly;
            grid.IsEnabled = source.Enabled;
            var visible = source.Columns.Cast<Forms.DataGridViewColumn>().Where(column => column.Visible)
                .OrderBy(column => column.DisplayIndex).ToArray();
            if (!modelColumns.SequenceEqual(visible) || grid.Columns.Zip(visible).Any(pair =>
                !Equals(pair.First.Header, pair.Second.HeaderText) || pair.First.IsReadOnly != pair.Second.ReadOnly))
            {
                modelColumns = visible;
                grid.Columns.Clear();
                for (int index = 0; index < visible.Length; index++)
                    grid.Columns.Add(new Wpf.DataGridTextColumn
                    {
                        Header = visible[index].HeaderText,
                        IsReadOnly = visible[index].ReadOnly,
                        Binding = new Binding($"Values[{index}]") { Mode = BindingMode.OneWay },
                        MinWidth = 46,
                    });
                stale = true;
            }
            if (stale)
            {
                stale = false;
                var loaded = source.Rows.Cast<Forms.DataGridViewRow>().Where(row => row.Visible && !row.IsNewRow)
                    .Select(row => new NativeGridRow(row.Index, modelColumns.Select(column => ReadGridValue(row.Cells[column.Index], column)).ToArray()))
                    .ToArray();
                if (!RowsMatch(snapshot, loaded))
                {
                    snapshot = loaded;
                    grid.ItemsSource = snapshot;
                }
            }
            var current = snapshot.FirstOrDefault(row => row.Index == source.CurrentRow?.Index);
            if (current is not null && !ReferenceEquals(grid.SelectedItem, current))
                grid.SelectedItem = current;
        });
    }

    private static object? ReadGridValue(Forms.DataGridViewCell cell, Forms.DataGridViewColumn column) =>
        cell.Value is IFormattable number && !string.IsNullOrEmpty(column.DefaultCellStyle.Format)
            ? number.ToString(column.DefaultCellStyle.Format, CultureInfo.CurrentCulture) : cell.Value;

    private static bool TryGridValue(string input, Type? type, out object? value)
    {
        value = input;
        if (type is null || type == typeof(string) || type == typeof(object)) return true;
        try
        {
            value = TypeDescriptor.GetConverter(type).ConvertFromString(null, CultureInfo.CurrentCulture, input);
            return true;
        }
        catch (Exception error) when (error is NotSupportedException or FormatException or ArgumentException) { return false; }
    }

    private static readonly System.Reflection.MethodInfo GridCellDoubleClick = typeof(Forms.DataGridView)
        .GetMethod("OnCellDoubleClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

    private static void InvokeGridCellDoubleClick(Forms.DataGridView grid, Forms.DataGridViewCellEventArgs args) =>
        GridCellDoubleClick.Invoke(grid, [args]);

    private NativeNode BuildPicture(Forms.PictureBox source)
    {
        var image = new Wpf.Image { Stretch = System.Windows.Media.Stretch.Uniform, MinHeight = 70 };
        Drawing.Image? before = null;
        return new(image, () =>
        {
            if (ReferenceEquals(before, source.Image)) return;
            before = source.Image;
            if (before is null)
            {
                image.Source = null;
                return;
            }
            using var bitmap = new Drawing.Bitmap(before);
            image.Source = BitmapFor(bitmap);
        });
    }

    private NativeNode BuildRaster(Forms.Control source)
    {
        var image = new Wpf.Image
        {
            Stretch = System.Windows.Media.Stretch.Fill, MinHeight = 180, Focusable = true,
            Cursor = WpfInput.Cursors.Cross
        };
        var border = new Wpf.Border { Child = image, BorderBrush = NativeInk.Line, BorderThickness = new Thickness(1), Margin = new Thickness(2) };
        bool stale = true;
        bool painting = false;
        bool activeGesture = false;
        Drawing.Size paintSize = Drawing.Size.Empty;
        source.Invalidated += (_, _) => { if (!painting) { stale = true; RequestRefresh(); } };
        border.SizeChanged += (_, _) => { stale = true; RequestRefresh(); };
        image.Loaded += (_, _) => { stale = true; RequestRefresh(); };

        void Pointer(string action, WpfInput.MouseEventArgs args, Forms.MouseButtons button, int clicks = 0, int delta = 0)
        {
            if (paintSize.IsEmpty || image.ActualWidth <= 0 || image.ActualHeight <= 0)
                return;
            var point = args.GetPosition(image);
            int x = (int)Math.Round(point.X * paintSize.Width / image.ActualWidth);
            int y = (int)Math.Round(point.Y * paintSize.Height / image.ActualHeight);
            Act(() => ForwardLegacyPointer(source, action, new Forms.MouseEventArgs(button, clicks, x, y, delta)));
            // Uncaptured hover can update tooltips without repainting a large track.
            if (action != "OnMouseMove" || activeGesture) stale = true;
        }

        image.MouseDown += (_, args) =>
        {
            image.Focus();
            activeGesture = image.CaptureMouse();
            Pointer("OnMouseDown", args, MouseButton(args.ChangedButton), args.ClickCount);
        };
        image.MouseMove += (_, args) => Pointer("OnMouseMove", args,
            args.LeftButton == MouseButtonState.Pressed ? Forms.MouseButtons.Left :
            args.MiddleButton == MouseButtonState.Pressed ? Forms.MouseButtons.Middle : Forms.MouseButtons.None);
        image.MouseUp += (_, args) =>
        {
            Pointer("OnMouseUp", args, MouseButton(args.ChangedButton), args.ClickCount);
            Pointer("OnMouseClick", args, MouseButton(args.ChangedButton), args.ClickCount);
            activeGesture = false;
            image.ReleaseMouseCapture();
        };
        image.MouseWheel += (_, args) => { Pointer("OnMouseWheel", args, Forms.MouseButtons.None, delta: args.Delta); args.Handled = true; };
        image.MouseLeave += (_, _) => Act(() => ForwardLegacyPointer(source, "OnMouseLeave", EventArgs.Empty));
        image.LostMouseCapture += (_, _) =>
        {
            if (!activeGesture) return;
            activeGesture = false;
            Act(() => ForwardLegacyPointer(source, "OnMouseCaptureChanged", EventArgs.Empty));
        };
        image.PreviewKeyDown += (_, args) =>
        {
            var key = (Forms.Keys)KeyInterop.VirtualKeyFromKey(args.Key);
            var forwarded = new Forms.KeyEventArgs(key);
            Act(() => ForwardLegacyPointer(source, "OnKeyDown", forwarded));
            args.Handled = forwarded.Handled;
        };
        if (source.ContextMenuStrip is { } legacyMenu)
        {
            var contextMenu = new Wpf.ContextMenu();
            contextMenu.Opened += (_, _) =>
            {
                contextMenu.Items.Clear();
                PopulateMenu(contextMenu.Items, legacyMenu.Items);
            };
            image.ContextMenu = contextMenu;
        }

        return new(border, () =>
        {
            int width = Math.Clamp((int)border.ActualWidth - 2, 280, 2400);
            int height = Math.Clamp((int)border.ActualHeight - 2, 180, 1800);
            if (!stale && paintSize.Width == width && paintSize.Height == height) return;
            if (!image.IsLoaded || !image.IsVisible || source.IsDisposed) return;
            painting = true;
            try
            {
                var container = source.Parent;
                container?.SuspendLayout();
                try { source.Size = new Drawing.Size(width, height); }
                finally { container?.ResumeLayout(false); }
                _ = source.Handle;
                paintSize = source.ClientSize;
                if (paintSize.Width < 1 || paintSize.Height < 1) return;
                using var bitmap = new Drawing.Bitmap(paintSize.Width, paintSize.Height, Imaging.PixelFormat.Format32bppPArgb);
                using var graphics = Drawing.Graphics.FromImage(bitmap);
                graphics.Clear(source.BackColor.A == 0 ? Drawing.Color.White : source.BackColor);
                using var aperture = new Forms.PaintEventArgs(graphics, new Drawing.Rectangle(Drawing.Point.Empty, paintSize));
                InvokeHook(source, "OnPaint", aperture);
                image.Source = BitmapFor(bitmap);
                stale = false;
            }
            finally { painting = false; }
        });
    }

    [ThreadStatic] private static Forms.Control? forwardingPointer;

    internal static bool OwnsLegacyPointer(Forms.Control control) => ReferenceEquals(forwardingPointer, control);

    private static void ForwardLegacyPointer(Forms.Control target, string action, EventArgs args)
    {
        var prior = forwardingPointer;
        forwardingPointer = target;
        try { InvokeHook(target, action, args); }
        finally { forwardingPointer = prior; }
    }

    private static Forms.MouseButtons MouseButton(WpfInput.MouseButton button) => button switch
    {
        WpfInput.MouseButton.Left => Forms.MouseButtons.Left, WpfInput.MouseButton.Right => Forms.MouseButtons.Right,
        WpfInput.MouseButton.Middle => Forms.MouseButtons.Middle, _ => Forms.MouseButtons.None
    };

    private static BitmapSource BitmapFor(Drawing.Bitmap original)
    {
        using var bitmap = original.PixelFormat == Imaging.PixelFormat.Format32bppPArgb
            ? null : original.Clone(new Drawing.Rectangle(0, 0, original.Width, original.Height), Imaging.PixelFormat.Format32bppPArgb);
        var drawing = bitmap ?? original;
        var data = drawing.LockBits(new Drawing.Rectangle(0, 0, drawing.Width, drawing.Height),
            Imaging.ImageLockMode.ReadOnly, Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            var image = BitmapSource.Create(drawing.Width, drawing.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32,
                null, data.Scan0, data.Stride * drawing.Height, data.Stride);
            image.Freeze();
            return image;
        }
        finally { drawing.UnlockBits(data); }
    }
}
