using System.Windows;
using System.Windows.Threading;
using Wpf = System.Windows.Controls;
using Input = System.Windows.Input;

namespace MagOps.Desktop.NativeWpf.Project;

internal sealed class NativeChecklistNavigation
{
    internal sealed record Item(Wpf.Control Editor, Func<bool> Satisfied, Action Mark, Wpf.Control? AdditionalEditor = null);

    private readonly Wpf.TabControl tabs;
    private readonly Window window;
    private readonly List<Item>[] steps = [[], [], []];
    private readonly int[] indices = [0, 0, 0];
    private readonly Wpf.Button previous;
    private readonly Wpf.Button mark;
    private readonly Wpf.Button next;
    private bool switching;

    internal NativeChecklistNavigation(Wpf.TabControl tabs, Window window)
    {
        this.tabs = tabs;
        this.window = window;
        previous = NativeProjectUi.Button("上一步  Alt+P", Previous);
        mark = NativeProjectUi.Button("勾选并下一项  Alt+C", Mark, true);
        next = NativeProjectUi.Button("下一步  Alt+N", Next, true);
        Buttons = NativeProjectUi.Commands(previous, mark, next);
        Bind(Input.Key.P, Previous);
        Bind(Input.Key.C, Mark);
        Bind(Input.Key.N, Next);
        window.Loaded += (_, _) => ActivateTab();
        tabs.SelectionChanged += (sender, args) =>
        {
            if (!switching && ReferenceEquals(args.OriginalSource, sender)) ActivateTab();
        };
    }

    internal Wpf.WrapPanel Buttons { get; }

    internal void SetItems(int tab, IEnumerable<Item> items)
    {
        var list = steps[tab];
        list.Clear();
        list.AddRange(items);
        indices[tab] = Math.Max(0, list.FindIndex(item => !item.Satisfied()));
        for (int i = 0; i < list.Count; i++)
        {
            int itemIndex = i;
            var item = list[i];
            item.Editor.GotKeyboardFocus += (_, _) => Select();
            if (item.AdditionalEditor is { } editor) editor.GotKeyboardFocus += (_, _) => Select();
            void Select()
            {
                indices[tab] = itemIndex;
                AdjustButtons();
            }
        }
        AdjustButtons();
    }

    internal void ActivateTab()
    {
        int tab = tabs.SelectedIndex;
        if (tab is < 0 or > 2) return;
        var list = steps[tab];
        Focus(tab, Math.Max(0, list.FindIndex(item => !item.Satisfied())));
    }

    private void Bind(Input.Key key, Action action)
    {
        var command = new Input.RoutedCommand();
        window.InputBindings.Add(new Input.KeyBinding(command, key, Input.ModifierKeys.Alt));
        window.CommandBindings.Add(new Input.CommandBinding(command, (_, _) => action()));
    }

    private void Focus(int tab, int item)
    {
        var list = steps[tab];
        indices[tab] = list.Count > 0 ? Math.Clamp(item, 0, list.Count - 1) : 0;
        if (list.Count > 0)
        {
            var editor = list[indices[tab]].Editor;
            tabs.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (tabs.SelectedIndex != tab || !editor.IsVisible) return;
                editor.Focus();
                editor.BringIntoView();
            }));
        }
        AdjustButtons();
    }

    private void Switch(int tab, bool last = false)
    {
        switching = true;
        try { tabs.SelectedIndex = tab; }
        finally { switching = false; }
        if (last) Focus(tab, steps[tab].Count - 1);
        else ActivateTab();
    }

    private void Next()
    {
        int tab = tabs.SelectedIndex;
        if (tab is < 0 or > 2) return;
        int item = indices[tab];
        if (item + 1 < steps[tab].Count) Focus(tab, item + 1);
        else if (tab < 2) Switch(tab + 1);
        else window.Close();
    }

    private void Previous()
    {
        int tab = tabs.SelectedIndex;
        if (tab is < 0 or > 2) return;
        int item = indices[tab];
        if (item > 0) Focus(tab, item - 1);
        else if (tab > 0) Switch(tab - 1, last: true);
    }

    private void Mark()
    {
        int tab = tabs.SelectedIndex;
        if (tab is < 0 or > 2 || steps[tab].Count == 0) return;
        int item = indices[tab];
        steps[tab][item].Mark();
        if (tab < 2 || item + 1 < steps[tab].Count) Next();
        else Focus(tab, item);
    }

    private void AdjustButtons()
    {
        int tab = tabs.SelectedIndex;
        if (tab is < 0 or > 2) return;
        int count = steps[tab].Count;
        int item = indices[tab];
        previous.IsEnabled = tab == 1 || item > 0 || tab == 2 && steps[1].Count > 0;
        mark.IsEnabled = count > 0;
        mark.Content = tab == 2 ? "本项通过并下一项  Alt+C" : "勾选并下一项  Alt+C";
        bool end = item >= count - 1;
        next.Content = !end ? "下一步  Alt+N" : tab switch
        {
            0 => "下一步：可选项",
            1 => "下一步：设备测试",
            _ => "保存并关闭",
        };
    }
}
