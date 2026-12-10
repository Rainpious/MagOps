using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using Forms = System.Windows.Forms;
using Wpf = System.Windows.Controls;
using Media = System.Windows.Media;

namespace MagOps.Desktop.NativeWpf;

internal sealed partial class NativeSpatialProjection
{
    private NativeNode BuildLabel(Forms.Label source)
    {
        var label = new Wpf.TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = NativeInk.Muted, Margin = new Thickness(4, 2, 7, 2) };
        if (source.Font.Bold) { label.FontWeight = FontWeights.SemiBold; label.Foreground = NativeInk.Text; }
        if (source.Font.Size >= 12) label.FontSize = Math.Min(23, source.Font.Size * 1.25);
        if (source is Forms.LinkLabel link)
        {
            var hyperlink = new System.Windows.Documents.Hyperlink();
            var text = new System.Windows.Documents.Run();
            hyperlink.Inlines.Add(text);
            hyperlink.Click += (_, _) => Act(() => InvokeHook(link, "OnClick", EventArgs.Empty));
            label.Inlines.Add(hyperlink);
            return new(label, () => text.Text = source.Text);
        }
        return new(label, () => label.Text = source.Text);
    }

    private NativeNode BuildText(Forms.TextBoxBase source)
    {
        if (source is Forms.TextBox password && (password.UseSystemPasswordChar || password.PasswordChar != '\0'))
            return BuildPassword(password);
        var text = new Wpf.TextBox
        {
            Padding = new Thickness(5, 3, 5, 3), BorderBrush = NativeInk.Line, BorderThickness = new Thickness(1),
            Margin = new Thickness(2), MinHeight = source.Multiline ? 68 : 26,
            AcceptsReturn = source.Multiline, TextWrapping = source.WordWrap && source.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = source.Multiline ? Wpf.ScrollBarVisibility.Auto : Wpf.ScrollBarVisibility.Hidden
        };
        if (source is Forms.TextBox edit)
        {
            text.MaxLength = Math.Max(0, edit.MaxLength);
            if (!string.IsNullOrWhiteSpace(edit.PlaceholderText)) text.ToolTip = edit.PlaceholderText;
        }
        if (source.Dock == Forms.DockStyle.None && source.Width is >= 75 and <= 360)
            text.MinWidth = Math.Min(source.Width * .90, 270);
        text.TextChanged += (_, _) => Act(() => { if (source.Text != text.Text) source.Text = text.Text; });
        return new(text, () =>
        {
            text.IsReadOnly = source.ReadOnly;
            text.IsEnabled = source.Enabled;
            if (source.Tag is string path && Path.IsPathFullyQualified(path))
                text.ToolTip = path;
            if (source.Text != text.Text) text.Text = source.Text;
        });
    }

    private NativeNode BuildPassword(Forms.TextBox source)
    {
        var field = new Wpf.PasswordBox { Padding = new Thickness(5, 3, 5, 3), Width = 150, Margin = new Thickness(2) };
        field.PasswordChanged += (_, _) => Act(() => source.Text = field.Password);
        return new(field, () =>
        {
            field.IsEnabled = source.Enabled && !source.ReadOnly;
            if (field.Password != source.Text) field.Password = source.Text;
        });
    }

    internal static void PressDialogButton(Forms.Button source)
    {
        if (!source.Enabled) return;
        InvokeHook(source, "OnClick", EventArgs.Empty);
        NativeSpatialDialog.CompleteButton(source);
    }

    private NativeNode BuildButton(Forms.Button source)
    {
        var button = Button(source.Text);
        button.Click += (_, _) => Act(() =>
        {
            if (!source.Enabled) return;
            if (source.ContextMenuStrip is { } menu && source.Text.TrimEnd().EndsWith('▾'))
            {
                var wpfMenu = new Wpf.ContextMenu { PlacementTarget = button };
                PopulateMenu(wpfMenu.Items, menu.Items);
                wpfMenu.IsOpen = true;
            }
            else
                PressDialogButton(source);
        });
        return new(button, () =>
        {
            button.Content = source.Text;
            button.IsEnabled = source.Enabled;
        });
    }

    private static Wpf.Button Button(string title)
    {
        return new Wpf.Button
        {
            Content = title, Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(2),
            MinHeight = 27, BorderBrush = NativeInk.Line, Background = Media.Brushes.White,
            Foreground = NativeInk.Text, Cursor = System.Windows.Input.Cursors.Hand
        };
    }

    private void PopulateMenu(Wpf.ItemCollection destination, Forms.ToolStripItemCollection source)
    {
        foreach (Forms.ToolStripItem item in source)
        {
            if (!item.Available) continue;
            if (item is Forms.ToolStripSeparator)
            {
                destination.Add(new Wpf.Separator());
                continue;
            }
            var menu = new Wpf.MenuItem { Header = item.Text, IsEnabled = item.Enabled };
            if (item is Forms.ToolStripDropDownItem dropdown && dropdown.HasDropDownItems)
                PopulateMenu(menu.Items, dropdown.DropDownItems);
            else
                menu.Click += (_, _) => Act(item.PerformClick);
            destination.Add(menu);
        }
    }

    private NativeNode BuildCheck(Forms.CheckBox source)
    {
        var check = new Wpf.CheckBox { Margin = new Thickness(5, 4, 5, 4), IsThreeState = source.ThreeState };
        check.Click += (_, _) => Act(() => source.CheckState = check.IsChecked switch
        {
            true => Forms.CheckState.Checked, false => Forms.CheckState.Unchecked, _ => Forms.CheckState.Indeterminate
        });
        return new(check, () =>
        {
            check.Content = source.Text;
            check.IsEnabled = source.Enabled;
            check.IsChecked = source.CheckState switch { Forms.CheckState.Checked => true, Forms.CheckState.Unchecked => false, _ => null };
        });
    }

    private NativeNode BuildRadio(Forms.RadioButton source)
    {
        var radio = new Wpf.RadioButton { Margin = new Thickness(5, 4, 5, 4) };
        if (source.Parent is { } container)
            radio.GroupName = $"spatial:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(container)}";
        radio.Click += (_, _) => Act(() => source.Checked = radio.IsChecked == true);
        return new(radio, () =>
        {
            radio.Content = source.Text;
            radio.IsEnabled = source.Enabled;
            radio.IsChecked = source.Checked;
        });
    }

    private NativeNode BuildCombo(Forms.ComboBox source)
    {
        var combo = new Wpf.ComboBox
        {
            IsEditable = source.DropDownStyle != Forms.ComboBoxStyle.DropDownList, Margin = new Thickness(2),
            Padding = new Thickness(4, 2, 4, 2), MinHeight = 26, MinWidth = Math.Clamp(source.Width * .78, 80, 235),
            BorderBrush = NativeInk.Line
        };
        string[] prior = [];
        combo.SelectionChanged += (_, _) => Act(() =>
        {
            if (combo.SelectedIndex != source.SelectedIndex && combo.SelectedIndex < source.Items.Count)
                source.SelectedIndex = combo.SelectedIndex;
        });
        if (combo.IsEditable)
            combo.AddHandler(Wpf.TextBox.TextChangedEvent, new Wpf.TextChangedEventHandler((_, _) => Act(() =>
            {
                if (combo.Text != source.Text) source.Text = combo.Text;
            })));
        return new(combo, () =>
        {
            var items = source.Items.Cast<object>().Select(item => source.GetItemText(item) ?? string.Empty).ToArray();
            if (!prior.SequenceEqual(items))
            {
                prior = items;
                combo.ItemsSource = items;
            }
            combo.IsEnabled = source.Enabled;
            combo.SelectedIndex = source.SelectedIndex;
            if (combo.IsEditable && !combo.IsKeyboardFocusWithin) combo.Text = source.Text;
        });
    }

    private NativeNode BuildNumber(Forms.NumericUpDown source)
    {
        var panel = new Wpf.DockPanel { Margin = new Thickness(2) };
        var buttons = new Wpf.StackPanel { Orientation = Wpf.Orientation.Horizontal };
        Wpf.DockPanel.SetDock(buttons, Wpf.Dock.Right);
        panel.Children.Add(buttons);
        foreach (var (mark, sign) in new[] { ("−", -1), ("+", 1) })
        {
            var button = Button(mark);
            button.Margin = new Thickness(1, 0, 0, 0);
            button.Padding = new Thickness(4, 1, 4, 1);
            button.Click += (_, _) => Act(() => source.Value = Math.Clamp(source.Value + sign * source.Increment, source.Minimum, source.Maximum));
            buttons.Children.Add(button);
        }
        var entry = new Wpf.TextBox
        {
            MinWidth = 52, Padding = new Thickness(4, 3, 4, 3), BorderBrush = NativeInk.Line,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(entry);
        entry.TextChanged += (_, _) => Act(() =>
        {
            if (decimal.TryParse(entry.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out decimal value)
                && value >= source.Minimum && value <= source.Maximum && source.Value != value)
                source.Value = value;
        });
        return new(panel, () =>
        {
            panel.IsEnabled = source.Enabled;
            if (!entry.IsKeyboardFocusWithin)
                entry.Text = source.Value.ToString($"F{source.DecimalPlaces}", CultureInfo.CurrentCulture);
        });
    }

    private NativeNode BuildDate(Forms.DateTimePicker source)
    {
        var date = new Wpf.DatePicker { Margin = new Thickness(2), MinWidth = 120 };
        date.SelectedDateChanged += (_, _) => Act(() =>
        {
            if (date.SelectedDate is DateTime day)
            {
                var value = day.Date + source.Value.TimeOfDay;
                if (value >= source.MinDate && value <= source.MaxDate) source.Value = value;
            }
        });
        return new(date, () => { date.IsEnabled = source.Enabled; date.SelectedDate = source.Value.Date; });
    }

    private NativeNode BuildProgress(Forms.ProgressBar source)
    {
        var progress = new Wpf.ProgressBar { Height = 12, MinWidth = 100, Margin = new Thickness(3) };
        return new(progress, () =>
        {
            progress.Minimum = source.Minimum;
            progress.Maximum = source.Maximum;
            progress.Value = source.Value;
            progress.IsIndeterminate = source.Style == Forms.ProgressBarStyle.Marquee;
        });
    }

    private NativeNode BuildToolStrip(Forms.ToolStrip source)
    {
        var bar = new Wpf.ToolBar();
        PopulateMenu(bar.Items, source.Items);
        return new(bar, () => bar.IsEnabled = source.Enabled);
    }

    private void WireDrop(Forms.Control source, FrameworkElement view)
    {
        if (!source.AllowDrop) return;
        view.AllowDrop = true;
        Forms.DragEventArgs Transfer(System.Windows.DragEventArgs args)
        {
            var payload = new Forms.DataObject();
            if (args.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
                payload.SetData(Forms.DataFormats.FileDrop, files);
            return new Forms.DragEventArgs(payload, 0, 0, 0,
                (Forms.DragDropEffects)(int)args.AllowedEffects, Forms.DragDropEffects.None);
        }
        view.PreviewDragOver += (_, args) =>
        {
            var data = Transfer(args);
            InvokeHook(source, "OnDragEnter", data);
            args.Effects = (System.Windows.DragDropEffects)(int)data.Effect;
            args.Handled = true;
        };
        view.Drop += (_, args) =>
        {
            var data = Transfer(args);
            Act(() => InvokeHook(source, "OnDragDrop", data));
            args.Effects = (System.Windows.DragDropEffects)(int)data.Effect;
            args.Handled = true;
        };
    }
}
