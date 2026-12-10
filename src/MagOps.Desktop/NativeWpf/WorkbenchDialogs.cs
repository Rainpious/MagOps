using MagOps.Infrastructure.Services;
using Wpf = System.Windows;
using Controls = System.Windows.Controls;

namespace MagOps.Desktop.NativeWpf;

internal static class WorkbenchDialogs
{
    internal static Wpf.Window? ActiveOwner
    {
        get
        {
            if (Wpf.Application.Current?.MainWindow is not WorkbenchWindow workbench)
                return null;
            return Wpf.Application.Current.Windows.OfType<Wpf.Window>().FirstOrDefault(window => window.IsActive) ?? workbench;
        }
    }

    internal static DialogResult ShowProjected(Form state, IWin32Window fallbackOwner) =>
        NativeSpatialDialog.Show(state, fallbackOwner, closeControllerOnWindowClose: true);

    internal static T RunBusy<T>(Wpf.Window owner, string title, string message,
        Func<IProgress<string>, CancellationToken, T> work, CancellationTokenSource? cancellation)
    {
        var window = CreateWindow(owner, title, 510);
        var detail = new Controls.TextBlock { Text = message, TextWrapping = Wpf.TextWrapping.Wrap };
        var body = new Controls.StackPanel();
        body.Children.Add(detail);
        body.Children.Add(new Controls.ProgressBar
        {
            IsIndeterminate = true, Height = 6, Margin = new Wpf.Thickness(0, 10, 0, 4)
        });
        var panel = BuildBody(window, title, body, null);
        T result = default!;
        Exception? failure = null;
        bool completed = false;
        Controls.Button? cancel = null;
        if (cancellation is not null)
            cancel = AddButton(ActionRow(panel), "取消", RequestCancellation);

        window.Content = panel;
        window.Closing += (_, args) =>
        {
            if (completed) return;
            args.Cancel = true;
            RequestCancellation();
        };
        var token = cancellation?.Token ?? CancellationToken.None;
        window.Loaded += async (_, _) =>
        {
            IProgress<string> progress = new Progress<string>(value =>
            {
                if (!completed && !token.IsCancellationRequested)
                    detail.Text = value;
            });
            try { result = await Task.Run(() => work(progress, token)); }
            catch (Exception exception) { failure = exception; }
            finally { completed = true; window.Close(); }
        };
        window.ShowDialog();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return result;

        void RequestCancellation()
        {
            if (cancellation is null || cancellation.IsCancellationRequested) return;
            if (cancel is not null) cancel.IsEnabled = false;
            detail.Text = "正在取消并清理临时成果…";
            cancellation.Cancel();
        }
    }

    internal static void Notify(Wpf.Window owner, string title, string message, int durationMs)
    {
        var window = CreateWindow(owner, title, 510);
        window.ShowActivated = false;
        window.WindowStyle = Wpf.WindowStyle.ToolWindow;
        window.Content = BuildBody(window, title, new Controls.TextBlock
        {
            Text = message, TextWrapping = Wpf.TextWrapping.Wrap
        }, null);
        var timer = new Wpf.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Clamp(durationMs, 250, 5000)) };
        timer.Tick += (_, _) => window.Close();
        window.Closed += (_, _) => timer.Stop();
        window.Show();
        timer.Start();
    }

    public static Dictionary<string, string>? Prompt(Wpf.Window owner, string title,
        IEnumerable<PromptField> fields, int width, int height, string? note)
    {
        var window = CreateWindow(owner, title, Math.Clamp(width, 440, 900));
        window.MaxHeight = Math.Max(280, Math.Min(height + 130, 690));
        var grid = new Controls.Grid();
        grid.ColumnDefinitions.Add(new() { Width = new Wpf.GridLength(155) });
        grid.ColumnDefinitions.Add(new() { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        var values = new List<(PromptField Field, Controls.Control Input, Func<string> Read)>();
        foreach (var field in fields)
        {
            if (field.Choices is { Count: > 0 } choices)
            {
                var combo = new Controls.ComboBox
                {
                    ItemsSource = choices.Select(UiText.Choice).ToArray(),
                    DisplayMemberPath = nameof(UiChoice.Label)
                };
                var items = combo.Items.OfType<UiChoice>().ToArray();
                combo.SelectedIndex = Math.Max(0, Array.FindIndex(items,
                    choice => choice.Value.Equals(field.Value, StringComparison.OrdinalIgnoreCase)));
                AddInput(field, combo, () => ((UiChoice?)combo.SelectedItem)?.Value ?? "");
            }
            else
            {
                var text = new Controls.TextBox
                {
                    Text = field.Value, AcceptsReturn = field.Multiline,
                    TextWrapping = field.Multiline ? Wpf.TextWrapping.Wrap : Wpf.TextWrapping.NoWrap,
                    MinHeight = field.Multiline ? 65 : 27,
                    VerticalScrollBarVisibility = Controls.ScrollBarVisibility.Auto
                };
                AddInput(field, text, () => text.Text.Trim());
            }
        }

        Dictionary<string, string>? result = null;
        var panel = BuildBody(window, title, grid, note);
        var error = AddError(panel);
        var buttons = ActionRow(panel);
        AddButton(buttons, "确定", () =>
        {
            foreach (var field in values)
            {
                if (field.Field.Required && string.IsNullOrWhiteSpace(field.Read()))
                {
                    error.Text = $"请填写{field.Field.Label}。";
                    field.Input.Focus();
                    return;
                }
            }
            result = values.ToDictionary(row => row.Field.Key, row => row.Read(), StringComparer.OrdinalIgnoreCase);
            window.DialogResult = true;
        }, primary: true);
        AddCancel(window, buttons);
        window.Content = panel;
        window.Loaded += (_, _) => values.FirstOrDefault().Input?.Focus();
        window.ShowDialog();
        return result;

        void AddInput(PromptField field, Controls.Control input, Func<string> read)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new() { Height = Wpf.GridLength.Auto });
            var label = new Controls.Label
            {
                Content = field.Required ? field.Label + " *" : field.Label,
                Target = input, VerticalContentAlignment = Wpf.VerticalAlignment.Center,
                Padding = new Wpf.Thickness(0, 2, 8, 2)
            };
            input.Margin = new Wpf.Thickness(0, 3, 0, 3);
            Controls.Grid.SetRow(label, row);
            Controls.Grid.SetRow(input, row);
            Controls.Grid.SetColumn(input, 1);
            grid.Children.Add(label);
            grid.Children.Add(input);
            values.Add((field, input, read));
        }
    }

    public static bool Settings(Wpf.Window? owner)
    {
        var service = new GlobalWorkspaceService();
        var initial = service.Load();
        var window = CreateWindow(owner, "工作目录设置", 700);
        var fields = new Controls.StackPanel();
        var root = AddPath("全局工作目录", initial.Root.Length == 0 ? GlobalWorkspaceService.DefaultRoot : initial.Root,
            GlobalWorkspaceService.DefaultRoot);
        var projects = AddPath("项目目录（可选）", initial.ProjectsDirectory, "");
        var standalone = AddPath("独立工具目录（可选）", initial.StandaloneDirectory, "");
        var auto = new Controls.CheckBox
        {
            Content = "自动保存到对应目录", IsChecked = initial.AutomaticOutput,
            Margin = new Wpf.Thickness(0, 8, 0, 3)
        };
        fields.Children.Add(auto);
        var panel = BuildBody(window, "工作目录设置", fields, "可沿用全局目录的默认结构。");
        var error = AddError(panel);
        var buttons = ActionRow(panel);
        AddButton(buttons, initial.Root.Length == 0 ? "开始使用" : "保存设置", Save, primary: true);
        AddCancel(window, buttons);
        window.Content = panel;
        return window.ShowDialog() == true;

        void Save()
        {
            try
            {
                service.Save(new GlobalWorkspaceSettings
                {
                    Root = root.Text.Trim(), ProjectsDirectory = projects.Text.Trim(),
                    StandaloneDirectory = standalone.Text.Trim(), AutomaticOutput = auto.IsChecked == true
                });
                service.EnsureDefaultLibrary();
                window.DialogResult = true;
            }
            catch (Exception exception) { error.Text = exception.Message; }
        }

        Controls.TextBox AddPath(string label, string value, string defaultPath)
        {
            fields.Children.Add(new Controls.TextBlock
            {
                Text = label, Margin = new Wpf.Thickness(0, 5, 0, 3),
                FontWeight = Wpf.FontWeights.SemiBold
            });
            var row = new Controls.DockPanel();
            var text = new Controls.TextBox { Text = value, VerticalAlignment = Wpf.VerticalAlignment.Center };
            var actions = new Controls.StackPanel { Orientation = Controls.Orientation.Horizontal, Margin = new Wpf.Thickness(6, 0, 0, 0) };
            Controls.DockPanel.SetDock(actions, Controls.Dock.Right);
            row.Children.Add(actions);
            row.Children.Add(text);
            fields.Children.Add(row);
            AddButton(actions, "选择…", () =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = label };
                if (Directory.Exists(text.Text))
                    dialog.InitialDirectory = text.Text;
                if (dialog.ShowDialog(window) == true)
                    text.Text = dialog.FolderName;
            });
            AddButton(actions, defaultPath.Length > 0 ? "使用默认" : "沿用全局", () => text.Text = defaultPath);
            return text;
        }
    }

    public static DirtyStateDecision AskDirty(Wpf.Window owner, IReadOnlyList<DirtyFeatureSnapshot> dirty, string target)
    {
        var decision = DirtyStateDecision.Cancel;
        var window = CreateWindow(owner, "未保存内容", 575);
        var details = new Controls.TextBlock
        {
            Text = string.Join(Environment.NewLine, dirty.Select(state => $"{state.DisplayName}　{state.Reason}")),
            TextWrapping = Wpf.TextWrapping.Wrap, LineHeight = 22
        };
        var panel = BuildBody(window, $"准备{target}", details, "请处理当前的未保存内容。");
        var buttons = ActionRow(panel);
        var save = AddButton(buttons, "保存后继续", () => Finish(DirtyStateDecision.SaveAndContinue), primary: true);
        save.IsEnabled = dirty.All(state => state.CanSave);
        AddButton(buttons, "放弃并继续", () => Finish(DirtyStateDecision.DiscardAndContinue));
        AddCancel(window, buttons);
        window.Content = panel;
        window.ShowDialog();
        return decision;

        void Finish(DirtyStateDecision value)
        {
            decision = value;
            window.DialogResult = true;
        }
    }

    private static Wpf.Window CreateWindow(Wpf.Window? owner, string title, double width)
    {
        var window = new Wpf.Window
        {
            Title = title, Width = width, SizeToContent = Wpf.SizeToContent.Height,
            MaxHeight = 700, ShowInTaskbar = false, ResizeMode = Wpf.ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? Wpf.WindowStartupLocation.CenterScreen : Wpf.WindowStartupLocation.CenterOwner,
            FontFamily = new Wpf.Media.FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 13, Background = Wpf.Media.Brushes.White,
            UseLayoutRounding = true
        };
        if (owner is not null)
            window.Owner = owner;
        window.Resources.MergedDictionaries.Add(new Wpf.ResourceDictionary
        {
            Source = new Uri("/MagOps;component/NativeWpf/WorkbenchTheme.xaml", UriKind.Relative)
        });
        return window;
    }

    private static Controls.StackPanel BuildBody(Wpf.Window window, string heading, Wpf.FrameworkElement body, string? note)
    {
        var panel = new Controls.StackPanel { Margin = new Wpf.Thickness(21, 15, 21, 16) };
        panel.Children.Add(new Controls.TextBlock
        {
            Text = heading, FontSize = 21, FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = (Wpf.Media.Brush)window.FindResource("MagOpsText"), Margin = new Wpf.Thickness(0, 0, 0, 11)
        });
        if (!string.IsNullOrWhiteSpace(note))
            panel.Children.Add(new Controls.TextBlock
            {
                Text = note, TextWrapping = Wpf.TextWrapping.Wrap,
                Foreground = (Wpf.Media.Brush)window.FindResource("MagOpsMuted"), Margin = new Wpf.Thickness(0, 0, 0, 9)
            });
        panel.Children.Add(new Controls.ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = Controls.ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(120, window.MaxHeight - 185)
        });
        return panel;
    }

    private static Controls.TextBlock AddError(Controls.Panel panel)
    {
        var label = new Controls.TextBlock
        {
            Foreground = Wpf.Media.Brushes.Firebrick, TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 4, 0, 0)
        };
        panel.Children.Add(label);
        return label;
    }

    private static Controls.StackPanel ActionRow(Controls.Panel panel)
    {
        var buttons = new Controls.StackPanel
        {
            Orientation = Controls.Orientation.Horizontal, HorizontalAlignment = Wpf.HorizontalAlignment.Right,
            Margin = new Wpf.Thickness(0, 10, 0, 0)
        };
        panel.Children.Add(buttons);
        return buttons;
    }

    private static Controls.Button AddButton(Controls.Panel panel, string label, Action action, bool primary = false)
    {
        var button = new Controls.Button { Content = label, IsDefault = primary };
        if (primary)
            button.SetResourceReference(Wpf.FrameworkElement.StyleProperty, "MagOpsPrimaryButton");
        button.Click += (_, _) => action();
        panel.Children.Add(button);
        return button;
    }

    private static void AddCancel(Wpf.Window window, Controls.Panel panel)
    {
        var button = new Controls.Button { Content = "取消", IsCancel = true };
        button.Click += (_, _) => window.DialogResult = false;
        panel.Children.Add(button);
    }
}
