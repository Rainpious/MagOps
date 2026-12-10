using System.ComponentModel;
using MagOps.Reporting;
using Wpf = System.Windows;
using Wc = System.Windows.Controls;
using Wd = System.Windows.Data;

namespace MagOps.Desktop.NativeWpf.Reports;

internal sealed record NativeWorkfileChange(string Key, string Label, string Previous, string Current,
    string Source, bool Suggested, bool CanWrite, string Reason);

internal static class NativeReportDialogs
{
    private sealed class SharedRow(ReportSharedItem item, string state, string previous, string current,
        string decision, bool use, bool sourceExists) : INotifyPropertyChanged
    {
        private bool selected = use;
        public event PropertyChangedEventHandler? PropertyChanged;
        public ReportSharedItem Item { get; } = item;
        public bool SourceExists { get; } = sourceExists;
        public string Label => Item.Label;
        public string Origin => Item.Source;
        public string State { get; } = state;
        public string Previous { get; } = previous;
        public string Current { get; } = current;
        public string Decision { get; set; } = decision;
        public bool Selected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }
    }

    internal static ReportSharedItem[]? SelectShared(Wpf.FrameworkElement anchor,
        IReadOnlyList<ReportSharedItem> live, IReadOnlyList<ReportSharedItem> saved)
    {
        var prior = saved.ToDictionary(item => item.Key);
        var liveKeys = live.Select(item => item.Key).ToHashSet();
        var ambiguous = live.GroupBy(item => item.Key).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        var rows = live.Concat(saved.Where(item => !liveKeys.Contains(item.Key))).Select(item =>
        {
            prior.TryGetValue(item.Key, out var old);
            bool missing = !liveKeys.Contains(item.Key);
            bool changed = old is not null && ((old.ReviewedValue ?? old.Value) != item.Value ||
                old.Label != item.Label || old.RetainedAfterLoss != missing);
            string state = missing ? "来源失效，可确认保留原值" : ambiguous.Contains(item.Key)
                ? "记录身份重复，需核对台账" : changed ? "来源已更新" : item.Conflict;
            string decision = changed ? "请选择" : old?.ReviewedValue is not null || old?.RetainedAfterLoss == true
                ? "保留原值" : "采用来源";
            return new SharedRow(item, state, old?.Value ?? "", missing ? "" : item.Value, decision, old is not null, !missing);
        }).ToArray();

        foreach (var row in rows)
            row.PropertyChanged += (_, _) =>
            {
                foreach (var child in rows.Where(child => child.Item.Parent == row.Item.Key))
                    if (!row.Selected || child.Item.Conflict.Length == 0 && !ambiguous.Contains(child.Item.Key))
                        child.Selected = row.Selected;
            };

        var grid = Grid(rows);
        grid.Columns.Add(new Wc.DataGridCheckBoxColumn
        {
            Header = "采用", Width = 52, Binding = new Wd.Binding(nameof(SharedRow.Selected))
            { UpdateSourceTrigger = Wd.UpdateSourceTrigger.PropertyChanged }
        });
        Column(grid, "批次或记录", nameof(SharedRow.Label), 145);
        Column(grid, "核对事项", nameof(SharedRow.State), 145);
        Column(grid, "已采用", nameof(SharedRow.Previous), 155);
        Column(grid, "来源现值", nameof(SharedRow.Current), 205);
        grid.Columns.Add(new Wc.DataGridComboBoxColumn
        {
            Header = "取值", Width = 106, ItemsSource = new[] { "采用来源", "保留原值", "请选择" },
            SelectedItemBinding = new Wd.Binding(nameof(SharedRow.Decision)) { Mode = Wd.BindingMode.TwoWay }
        });
        Column(grid, "来源", nameof(SharedRow.Origin), 190);
        var panel = new Wc.DockPanel { Margin = new Wpf.Thickness(12) };
        AddHeading(panel, "勾选采用的工作批次和相关资料。设备、基站和测试随所属批次引用。");
        var dialog = NativeOwnedUi.Dialog(anchor, "引用共用资料", 1110, 640, panel);
        ReportSharedItem[]? result = null;
        NativeOwnedUi.AddButtons(panel, dialog, "应用到报告", () =>
        {
            grid.CommitEdit(Wc.DataGridEditingUnit.Cell, true);
            grid.CommitEdit(Wc.DataGridEditingUnit.Row, true);
            var selected = new List<ReportSharedItem>();
            foreach (var row in rows.Where(row => row.Selected))
            {
                var item = row.Item;
                if ((!row.SourceExists && row.Decision != "保留原值") || ambiguous.Contains(item.Key) || row.Decision == "请选择")
                { NativeOwnedUi.Alert(panel, dialog.Title, "请处理“" + item.Label + "”的来源或取值。"); return false; }
                if (row.Decision == "保留原值")
                {
                    if (!prior.TryGetValue(item.Key, out var old))
                    { NativeOwnedUi.Alert(panel, dialog.Title, "这条记录还没有已采用的值。"); return false; }
                    item = item with { ReviewedValue = item.Value, Value = old.Value, RetainedAfterLoss = !row.SourceExists };
                }
                selected.Add(item);
            }
            var keys = selected.Select(item => item.Key).ToHashSet();
            var orphan = selected.FirstOrDefault(item => item.Parent.Length > 0 && !keys.Contains(item.Parent));
            if (orphan is not null)
            { NativeOwnedUi.Alert(panel, dialog.Title, "请同时勾选所属批次或设备：" + orphan.Label); return false; }
            var duplicate = selected.Where(item => item.Exclusive.Length > 0).GroupBy(item => item.Exclusive)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate is not null)
            { NativeOwnedUi.Alert(panel, dialog.Title, "同一批次、同一设备角色请选择一台：" + duplicate.First().Label); return false; }
            result = selected.ToArray();
            return true;
        });
        panel.Children.Add(grid);
        return dialog.ShowDialog() == true ? result : null;
    }

    internal static void ShowFieldDictionary(Wpf.FrameworkElement anchor)
    {
        var root = new Wc.DockPanel { Margin = new Wpf.Thickness(12) };
        var filters = new Wc.WrapPanel();
        var topics = new Wc.ComboBox { MinWidth = 135, ItemsSource = new[] { "全部章节" }
            .Concat(ReportFieldDictionary.Fields.Select(item => item.Chapter).Distinct()).ToArray(), SelectedIndex = 0 };
        var search = new Wc.TextBox { Width = 230, Margin = new Wpf.Thickness(8,0,8,4), ToolTip = "搜索名称、标识或标签" };
        System.Windows.Automation.AutomationProperties.SetName(search, "搜索字段");
        filters.Children.Add(topics);
        filters.Children.Add(search);
        filters.Children.Add(NativeOwnedUi.Button("校验模板…", () =>
        {
            var picker = NativeOwnedUi.OpenFile("校验 Word 模板", "Word 模板|*.docx");
            if (!NativeOwnedUi.ShowFile(root, picker)) return;
            try { ReportFieldDictionary.Validate(picker.FileName); NativeOwnedUi.Alert(root, "模板校验", "必需字段和控件检查通过。"); }
            catch (Exception ex) { NativeOwnedUi.Alert(root, "模板校验", ex.Message); }
        }));
        Wc.DockPanel.SetDock(filters, Wc.Dock.Top);
        root.Children.Add(filters);
        var grid = Grid(ReportFieldDictionary.Fields);
        grid.IsReadOnly = true;
        foreach (var (key, label, width) in new[] { ("Chapter","章节",92), ("Name","字段",155), ("Tag","标签或父表",190),
                     ("Unit","单位",55), ("Source","来源",125), ("Condition","适用条件",250), ("Missing","缺值处理",130),
                     ("Rule","模板要求",120), ("Format","格式",110), ("Kind","类型",85), ("Id","稳定标识",180) })
            Column(grid, label, key, width);
        void Filter()
        {
            string query = search.Text.Trim();
            grid.ItemsSource = ReportFieldDictionary.Fields.Where(item => (topics.SelectedIndex == 0 ||
                item.Chapter == (string?)topics.SelectedItem) && new[] { item.Id, item.Name, item.Tag, item.Chapter }
                .Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        }
        search.TextChanged += (_, _) => Filter();
        topics.SelectionChanged += (_, _) => Filter();
        root.Children.Add(grid);
        Filter();
        NativeOwnedUi.Dialog(anchor, "报告模板字段字典", 1120, 640, root).ShowDialog();
    }

    private sealed class ChangeRow(NativeWorkfileChange change)
    {
        public NativeWorkfileChange Change { get; } = change;
        public bool Selected { get; set; } = change.Suggested;
    }

    internal static string[]? ConfirmChanges(Wpf.FrameworkElement anchor, string title,
        IEnumerable<NativeWorkfileChange> changes, string? note)
    {
        var rows = changes.Select(change => new ChangeRow(change)).ToArray();
        var grid = Grid(rows);
        var column = new Wc.DataGridTemplateColumn { Header = "采用来源", Width = 85 };
        var element = new Wpf.FrameworkElementFactory(typeof(Wc.CheckBox));
        element.SetBinding(Wc.CheckBox.IsCheckedProperty, new Wd.Binding(nameof(ChangeRow.Selected)) { Mode = Wd.BindingMode.TwoWay });
        element.SetBinding(Wc.CheckBox.IsEnabledProperty, new Wd.Binding("Change.CanWrite"));
        element.SetValue(Wc.CheckBox.HorizontalAlignmentProperty, Wpf.HorizontalAlignment.Center);
        column.CellTemplate = new Wpf.DataTemplate { VisualTree = element };
        grid.Columns.Add(column);
        Column(grid, "字段", "Change.Label", 135);
        Column(grid, "上次来源", "Change.Previous", 150);
        Column(grid, "Word 当前值", "Change.Current", 170);
        Column(grid, "来源现值", "Change.Source", 185);
        Column(grid, "状态", "Change.Reason", 155);
        var panel = new Wc.DockPanel { Margin = new Wpf.Thickness(12) };
        if (!string.IsNullOrWhiteSpace(note)) AddHeading(panel, note);
        var dialog = NativeOwnedUi.Dialog(anchor, title, 1060, 510, panel);
        NativeOwnedUi.AddButtons(panel, dialog, "确认更新", () => true);
        panel.Children.Add(grid);
        return dialog.ShowDialog() == true ? rows.Where(row => row.Selected).Select(row => row.Change.Key).ToArray() : null;
    }

    private static void AddHeading(Wc.DockPanel panel, string content)
    {
        var header = NativeOwnedUi.Text(content, subdued: true);
        header.Margin = new Wpf.Thickness(0, 0, 0, 7);
        Wc.DockPanel.SetDock(header, Wc.Dock.Top);
        panel.Children.Add(header);
    }

    private static Wc.DataGrid Grid(System.Collections.IEnumerable rows) => new()
    {
        ItemsSource = rows, AutoGenerateColumns = false, HeadersVisibility = Wc.DataGridHeadersVisibility.Column,
        CanUserAddRows = false, CanUserDeleteRows = false, EnableColumnVirtualization = true, EnableRowVirtualization = true
    };

    private static void Column(Wc.DataGrid grid, string label, string property, int width)
    {
        var wrapping = new Wpf.Style(typeof(Wc.TextBlock));
        wrapping.Setters.Add(new Wpf.Setter(Wc.TextBlock.TextWrappingProperty, Wpf.TextWrapping.Wrap));
        grid.Columns.Add(new Wc.DataGridTextColumn { Header = label, Binding = new Wd.Binding(property),
            Width = width, IsReadOnly = true, ElementStyle = wrapping });
    }
}
