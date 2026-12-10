using System.Collections.ObjectModel;
using System.Windows;
using MagOps.Desktop.NativeWpf.Project;
using MagOps.Infrastructure.Services;
using MagOps.Reporting;
using Wpf = System.Windows.Controls;
using WpfBinding = System.Windows.Data.Binding;
using UI = MagOps.Desktop.NativeWpf.Project.NativeProjectUi;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private sealed class NativeProfileRow(string id)
    {
        public string Id { get; } = id;
        private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
        public string this[string key]
        {
            get => values.GetValueOrDefault(key, "");
            set => values[key] = value;
        }
    }

    internal void EditNativeProjectProfile(FrameworkElement source)
    {
        EnsureInitialized();
        string projectRoot = Root;
        var (current, revision) = ProjectReportProfile.Load(projectRoot);
        var panes = new Dictionary<string, Wpf.DataGrid>();
        var drafts = new Dictionary<string, ObservableCollection<NativeProfileRow>>();
        var suggestions = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var catalog = _catalog.Load(projectRoot);
        AddOptions("platform", catalog.ModelsByCategory.GetValueOrDefault("无人机") ?? []);
        AddOptions("baseStation", catalog.ModelsByCategory.GetValueOrDefault("日变基站") ?? []);
        AddOptions("probe", catalog.ModelsByCategory.GetValueOrDefault(EquipmentCatalogService.MagnetometerSensorCategory) ?? []);
        foreach (var device in _fieldwork.ListEquipment(projectRoot))
        {
            switch (EquipmentCatalogService.NormalizeCategory(device.Category))
            {
                case "无人机": AddOptions("platform", [device.Model]); break;
                case "日变基站": AddOptions("baseStation", [device.Model]); break;
                case EquipmentCatalogService.MagnetometerSensorCategory: AddOptions("probe", [device.Model]); break;
            }
        }
        AddOptions("signature", ["编写人", "项目负责人", "单位负责人"]);
        var tabs = new Wpf.TabControl();
        var status = UI.Text("按型号记录标称参数，保留单位和规格来源。");
        var dirty = false;

        foreach (var section in ProjectReportProfile.Sections)
        {
            var grid = UI.Table(section.Name);
            grid.IsReadOnly = false;
            foreach (var col in section.Columns)
            {
                string group = col.Key switch
                {
                    "unit" or "organization" or "client" => "units",
                    "model" => section.Key,
                    _ => col.Key,
                };
                bool canSuggest = group is "units" or "platform" or "baseStation" or "probe" or "signature";
                Wpf.DataGridBoundColumn column = canSuggest
                    ? new NativeProfileSuggestionColumn(() => Choices(group))
                    : new Wpf.DataGridTextColumn();
                column.Header = col.Unit.Length == 0 ? col.Name : $"{col.Name}（{col.Unit}）";
                column.Binding = new WpfBinding($"[{col.Key}]")
                {
                    Mode = System.Windows.Data.BindingMode.TwoWay,
                    UpdateSourceTrigger = canSuggest
                        ? System.Windows.Data.UpdateSourceTrigger.Explicit
                        : System.Windows.Data.UpdateSourceTrigger.Default,
                };
                column.Width = section.Key == "project" ? new Wpf.DataGridLength(1, Wpf.DataGridLengthUnitType.Star) : 145;
                grid.Columns.Add(column);
            }
            var records = new ObservableCollection<NativeProfileRow>();
            drafts.Add(section.Key, records);
            panes.Add(section.Key, grid);
            grid.ItemsSource = records;
            grid.CellEditEnding += (_, args) =>
            {
                if (args.EditAction == Wpf.DataGridEditAction.Commit) dirty = true;
            };

            var content = new Wpf.DockPanel { Margin = new Thickness(7) };
            if (section.Key != "project")
            {
                var buttons = UI.Commands(UI.Button("新增记录", () =>
                {
                    var record = new NativeProfileRow(Guid.NewGuid().ToString("N"));
                    records.Add(record);
                    dirty = true;
                    grid.SelectedItem = record;
                    grid.ScrollIntoView(record);
                    grid.Focus();
                }),
                UI.Button("移除所选记录", () =>
                {
                    if (grid.SelectedItem is not NativeProfileRow record) return;
                    records.Remove(record);
                    dirty = true;
                }));
                Wpf.DockPanel.SetDock(buttons, Wpf.Dock.Top);
                content.Children.Add(buttons);
            }
            content.Children.Add(grid);
            tabs.Items.Add(new Wpf.TabItem { Header = section.Name, Content = content });
        }

        Populate(current);
        var shell = new Wpf.DockPanel { Margin = new Thickness(12) };
        var dialog = UI.CreateDialog(source, "报告资料字典", shell, 1120, 570);
        var saved = false;
        var save = UI.Button("保存", () => Run(() =>
        {
            Collect().Save(projectRoot, revision);
            saved = true;
            SetStatus("报告资料字典已保存，可在报告编写中引用。");
            dialog.DialogResult = true;
        }), true);
        var reuse = UI.Button("复用其他项目资料", () => Run(() =>
        {
            var folder = new Microsoft.Win32.OpenFolderDialog { Title = "选择提供名册和型号的 MagOps 项目" };
            if (folder.ShowDialog(dialog) != true) return;
            var (reference, _) = ProjectReportProfile.Load(folder.FolderName);
            var candidate = Collect();
            int before = candidate.Entries.Count;
            candidate.Reuse(reference);
            foreach (var unit in reference.Entries.Where(entry => entry.Section == "project"))
                AddOptions("units", [unit.Get("client"), unit.Get("organization")]);
            Populate(candidate);
            dirty |= candidate.Entries.Count != before;
            status.Text = $"已复用 {candidate.Entries.Count - before} 条人员或型号记录，请核对本项目岗位后保存。";
        }));
        var controls = new Wpf.StackPanel();
        controls.Children.Add(status);
        controls.Children.Add(UI.Commands(save, reuse));
        Wpf.DockPanel.SetDock(controls, Wpf.Dock.Bottom);
        shell.Children.Add(controls);
        shell.Children.Add(tabs);
        dialog.Closing += (_, args) =>
        {
            foreach (var grid in panes.Values)
                grid.CommitEdit(Wpf.DataGridEditingUnit.Cell, true);
            if (dirty && !saved && System.Windows.MessageBox.Show(dialog, "放弃本次未保存的修改？", "报告资料字典",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                args.Cancel = true;
        };
        dialog.ShowDialog();

        void AddOptions(string group, IEnumerable<string> values)
        {
            if (!suggestions.TryGetValue(group, out var choices))
                suggestions[group] = choices = new(StringComparer.OrdinalIgnoreCase);
            foreach (var value in values)
                if (!string.IsNullOrWhiteSpace(value)) choices.Add(value);
        }

        IEnumerable<string> Choices(string group) => suggestions.TryGetValue(group, out var choices)
            ? choices.Order(StringComparer.CurrentCultureIgnoreCase).ToArray()
            : [];

        void Populate(ProjectReportProfile profile)
        {
            foreach (var section in ProjectReportProfile.Sections)
            {
                var rows = drafts[section.Key];
                rows.Clear();
                foreach (var entry in profile.Entries.Where(e => e.Section == section.Key))
                {
                    var draft = new NativeProfileRow(entry.Id);
                    foreach (var col in section.Columns)
                        draft[col.Key] = entry.Get(col.Key);
                    AddOptions("units", [entry.Get("unit"), entry.Get("client"), entry.Get("organization")]);
                    rows.Add(draft);
                }
                if (section.Key == "project" && rows.Count == 0)
                    rows.Add(new(Guid.NewGuid().ToString("N")));
            }
        }

        ProjectReportProfile Collect()
        {
            var profile = new ProjectReportProfile();
            foreach (var section in ProjectReportProfile.Sections)
            {
                var grid = panes[section.Key];
                if (!grid.CommitEdit(Wpf.DataGridEditingUnit.Cell, true) ||
                    !grid.CommitEdit(Wpf.DataGridEditingUnit.Row, true))
                    throw new InvalidDataException("请先完成当前单元格的编辑。");
                foreach (var row in drafts[section.Key])
                {
                    var entry = new ProfileEntry { Id = row.Id, Section = section.Key };
                    foreach (var col in section.Columns)
                    {
                        string value = row[col.Key].Trim();
                        if (value.Length > 0) entry.Values.Add(col.Key, value);
                    }
                    if (entry.Values.Count > 0) profile.Entries.Add(entry);
                }
            }
            return profile;
        }

        void Run(Action operation)
        {
            try { operation(); }
            catch (Exception exception) { status.Text = exception.Message; }
        }
    }
}
