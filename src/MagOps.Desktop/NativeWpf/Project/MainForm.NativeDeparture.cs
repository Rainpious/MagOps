using System.Windows;
using MagOps.Core;
using MagOps.Core.Domain;
using MagOps.Desktop.NativeWpf;
using MagOps.Desktop.NativeWpf.Project;
using MagOps.Infrastructure.Services;
using Wpf = System.Windows.Controls;
using UI = MagOps.Desktop.NativeWpf.Project.NativeProjectUi;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    internal NativePage CreateNativeDeparturePage()
    {
        Action? refreshView = null;
        var page = UI.Page("出发整备", "核对设备、清点与测试，查看是否满足放行条件。");
        var table = UI.Table("设备与放行",
            ("设备编号", nameof(EquipmentGridRow.EquipmentId), .9), ("型号", nameof(EquipmentGridRow.Model), 1.2),
            ("类型", nameof(EquipmentGridRow.EquipmentType), .9), ("序列号", nameof(EquipmentGridRow.SerialNo), .9),
            ("清点", nameof(EquipmentGridRow.ChecklistStatus), .8), ("测试", nameof(EquipmentGridRow.TestStatus), .8),
            ("放行", nameof(EquipmentGridRow.ReleaseStatus), .8), ("最后测试", nameof(EquipmentGridRow.LatestTestAt), 1.3),
            ("阻断原因", nameof(EquipmentGridRow.BlockReason), 1.5), ("备注", nameof(EquipmentGridRow.Notes), 1));
        table.MinHeight = 270;
        var tools = UI.Commands(UI.Button("新增设备", () => Act("新增设备", () =>
        {
            EnsureInitialized();
            var catalog = _catalog.Load(Root);
            if (NativeRegisterEquipment(page, catalog) is { } values)
                RegisterEquipment(values);
        }), true),
            UI.Button("删除设备", () =>
            {
                if (table.SelectedItem is EquipmentGridRow row)
                    Act("删除设备", () => DeleteNativeEquipment(page, row));
            }),
            UI.Button("打开设备清点", Checklist),
            UI.Button("报告资料字典", () => Act("报告资料字典", () => EditNativeProjectProfile(page))));
        page.Children.Add(tools);
        page.Children.Add(UI.Card(table));
        table.MouseDoubleClick += (_, _) => Checklist();

        void Checklist()
        {
            if (table.SelectedItem is EquipmentGridRow row)
                Act("设备清点", () => EditNativeEquipmentChecklist(page, row));
        }

        void Act(string operation, Action callback)
        {
            RunUi(operation, callback);
            refreshView?.Invoke();
        }

        void Refresh()
        {
            var selected = (table.SelectedItem as EquipmentGridRow)?.EquipmentRef;
            bool active = IsProjectInitialized();
            tools.IsEnabled = active;
            var rows = active ? _equipmentGrid.DataSource as IEnumerable<EquipmentGridRow> : null;
            string current = CurrentWorkareaId;
            rows = rows?.Where(row => string.IsNullOrEmpty(current) || string.IsNullOrEmpty(row.WorkareaRef) || row.WorkareaRef == current).ToArray();
            table.ItemsSource = rows;
            table.SelectedItem = rows?.FirstOrDefault(x => x.EquipmentRef == selected);
        }

        refreshView = Refresh;
        return new(UI.Scroll(page), Refresh);
    }

    private static EquipmentRegistrationValues? NativeRegisterEquipment(FrameworkElement source, EquipmentCatalog catalog)
    {
        var fields = new Wpf.StackPanel();
        var category = UI.Combo("设备类别");
        var model = UI.Combo("设备型号");
        var id = UI.TextBox("设备编号");
        var type = UI.TextBox("设备类型");
        var serial = UI.TextBox("序列号");
        var notes = UI.TextBox("备注");
        notes.AcceptsReturn = true;
        notes.Height = 72;
        var feedback = UI.Text("");
        foreach (var field in new (string Label, UIElement Editor)[]
        {
            ("设备类别", category), ("设备型号", model), ("设备编号", id),
            ("设备类型", type), ("序列号", serial), ("备注", notes)
        })
        {
            fields.Children.Add(UI.Text(field.Label, 12, true));
            fields.Children.Add(field.Editor);
        }
        category.ItemsSource = catalog.Categories;
        category.SelectionChanged += (_, _) =>
        {
            var key = EquipmentCatalogService.NormalizeCategory(category.SelectedItem?.ToString());
            var options = catalog.ModelsByCategory.GetValueOrDefault(key)?.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray() ?? [];
            model.ItemsSource = options;
            model.IsEditable = options.Length == 0;
            model.SelectedIndex = options.Length == 0 ? -1 : 0;
            if (options.Length == 0) model.Text = "";
        };
        category.SelectedIndex = category.Items.Count > 0 ? 0 : -1;
        fields.Children.Add(feedback);
        var shell = new Wpf.DockPanel { Margin = new Thickness(15) };
        var window = UI.CreateDialog(source, "新增设备", shell, 560, 485);
        EquipmentRegistrationValues? result = null;
        var accept = UI.Button("确定", () =>
        {
            string kind = EquipmentCatalogService.NormalizeCategory(category.SelectedItem?.ToString());
            string modelName = (model.IsEditable ? model.Text : model.SelectedItem as string)?.Trim() ?? "";
            if (kind.Length == 0 || modelName.Length == 0)
            {
                feedback.Text = kind.Length == 0 ? "请选择设备类别。" : "请选择或输入设备型号。";
                (kind.Length == 0 ? category : model).Focus();
                return;
            }
            result = new(kind, modelName, id.Text.Trim(), type.Text.Trim(), serial.Text.Trim(), notes.Text.Trim());
            window.DialogResult = true;
        }, true);
        accept.IsDefault = true;
        var cancel = UI.Button("取消", () => window.Close());
        cancel.IsCancel = true;
        var actions = UI.Commands(accept, cancel);
        actions.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        Wpf.DockPanel.SetDock(actions, Wpf.Dock.Bottom);
        shell.Children.Add(actions);
        shell.Children.Add(UI.Scroll(fields));
        return window.ShowDialog() == true ? result : null;
    }

    private void DeleteNativeEquipment(FrameworkElement source, EquipmentGridRow row)
    {
        EnsureInitialized();
        var owner = Window.GetWindow(source);
        if (owner is null) return;
        if (System.Windows.MessageBox.Show(owner, $"确定删除设备 {row.Model} {row.EquipmentId} 及其清点/测试记录？",
            "删除设备", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        CommitEquipmentDeletion(row);
    }

    private void EditNativeEquipmentChecklist(FrameworkElement source, EquipmentGridRow row)
    {
        EnsureInitialized();
        string projectRoot = Root;
        var view = _fieldwork.GetChecklist(projectRoot, row.EquipmentRef);
        var tests = EquipmentTestProfiles.For(view.Equipment);
        var priorTests = _fieldwork.ListEquipmentTests(projectRoot, row.EquipmentRef)
            .GroupBy(test => test.TestType, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
        var checks = new List<(EquipmentChecklistItem Item, Wpf.CheckBox Ticked, Wpf.TextBox? Quantity)>();
        var editors = new List<(EquipmentTestDefinition Test, Wpf.ComboBox Status, Wpf.TextBox Notes, EquipmentTestRecord? Prior)>();
        var checklistDirty = false;
        var forcedTests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var notice = UI.Text("");
        var head = UI.Text("", 15, true);
        var mandatory = new Wpf.StackPanel { Margin = new Thickness(6) };
        var optional = new Wpf.StackPanel { Margin = new Thickness(6) };
        var testCards = new Wpf.StackPanel { Margin = new Thickness(6) };
        var tabs = new Wpf.TabControl();
        tabs.Items.Add(new Wpf.TabItem { Header = "必备项", Content = UI.Scroll(mandatory) });
        tabs.Items.Add(new Wpf.TabItem { Header = "可选项", Content = UI.Scroll(optional) });
        tabs.Items.Add(new Wpf.TabItem { Header = "设备测试", Content = UI.Scroll(testCards) });
        tabs.SelectedIndex = 0;
        var editorWindow = new Wpf.DockPanel { Margin = new Thickness(12) };
        Wpf.DockPanel.SetDock(head, Wpf.Dock.Top);
        editorWindow.Children.Add(head);
        var dialog = UI.CreateDialog(source, $"设备清点与测试 · {view.Equipment.Model} {view.Equipment.EquipmentId}", editorWindow, 930, 690);
        var navigation = new NativeChecklistNavigation(tabs, dialog);
        var actions = UI.Commands(UI.Button("保存", () => dialog.Close()),
            UI.Button("添加自定义项", () => Run("添加自定义项", AddCustom)),
            UI.Button("导出清单 CSV", () => Run("导出设备清点 CSV", Export)));
        var foot = new Wpf.StackPanel();
        foot.Children.Add(notice);
        foot.Children.Add(actions);
        foot.Children.Add(navigation.Buttons);
        Wpf.DockPanel.SetDock(foot, Wpf.Dock.Bottom);
        editorWindow.Children.Add(foot);
        editorWindow.Children.Add(tabs);

        RenderChecklist();
        RenderTests();
        UpdateHeader();
        dialog.Closing += (_, args) =>
        {
            try
            {
                SaveChecklist();
                SaveTests(writeSummary: true);
            }
            catch (Exception exception)
            {
                args.Cancel = true;
                notice.Text = $"保存失败：{exception.Message}";
            }
        };
        dialog.ShowDialog();
        RefreshFieldwork();

        void UpdateHeader()
        {
            int requiredDone = checks.Count(e => e.Item.Requirement == EquipmentTemplates.Required && IsSatisfied(e.Item, e.Ticked, e.Quantity));
            int requiredTotal = checks.Count(e => e.Item.Requirement == EquipmentTemplates.Required);
            int optionalDone = checks.Count(e => e.Item.Requirement != EquipmentTemplates.Required && IsSatisfied(e.Item, e.Ticked, e.Quantity));
            int optionalTotal = checks.Count - requiredTotal;
            int testsDone = editors.Count(e => (e.Status.SelectedItem as UiChoice)?.Value == "PASSED");
            ((Wpf.TabItem)tabs.Items[0]).Header = $"必备项  {requiredDone}/{requiredTotal}";
            ((Wpf.TabItem)tabs.Items[1]).Header = $"可选项  {optionalDone}/{optionalTotal}";
            ((Wpf.TabItem)tabs.Items[2]).Header = $"设备测试  {testsDone}/{tests.Count}";
            head.Text = $"{view.Template?.Title ?? "设备清点"}  ·  必备 {requiredDone}/{requiredTotal}  ·  可选 {optionalDone}/{optionalTotal}  ·  测试 {testsDone}/{tests.Count}";
        }

        static bool IsSatisfied(EquipmentChecklistItem item, Wpf.CheckBox ticked, Wpf.TextBox? quantity) =>
            ticked.IsChecked == true && (quantity is null
                || int.TryParse(quantity.Text, out int count) && count >= Math.Max(item.MinQuantity, 1));

        void RenderChecklist()
        {
            checks.Clear();
            mandatory.Children.Clear();
            optional.Children.Clear();
            foreach (var section in view.Items.GroupBy(x => (x.Item.Requirement, x.Item.Section)))
            {
                var container = section.Key.Requirement == EquipmentTemplates.Required ? mandatory : optional;
                container.Children.Add(UI.Text(section.Key.Section, 14, true));
                foreach (var itemView in section)
                {
                    var item = itemView.Item;
                    var pill = new Wpf.CheckBox
                    {
                        Content = UI.Text(item.Name, 13, true),
                        IsChecked = itemView.Checked,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0)
                    };
                    pill.Checked += (_, _) => { checklistDirty = true; UpdateHeader(); };
                    pill.Unchecked += (_, _) => { checklistDirty = true; UpdateHeader(); };
                    Wpf.TextBox? quantity = null;
                    var wrapper = new Wpf.StackPanel();
                    if (item.QuantityEditable)
                    {
                        quantity = UI.TextBox(item.Name + "数量", 64);
                        quantity.Text = (itemView.Quantity ?? item.DefaultQuantity).ToString();
                        quantity.TextChanged += (_, _) => { checklistDirty = true; UpdateHeader(); };
                        wrapper.Children.Add(UI.Commands(pill, quantity, UI.Text(item.QuantityUnit, 11)));
                    }
                    else
                    {
                        wrapper.Children.Add(pill);
                    }
                    var description = string.Join(" · ", new[] { item.Expected, item.Check }.Where(value => value.Length > 0));
                    if (description.Length > 0) wrapper.Children.Add(UI.Text(description, 12));
                    checks.Add((item, pill, quantity));
                    container.Children.Add(UI.Card(wrapper));
                }
            }
            if (mandatory.Children.Count == 0) mandatory.Children.Add(UI.Text("当前设备没有必备清点项。"));
            if (optional.Children.Count == 0) optional.Children.Add(UI.Text("当前设备没有可选清点项。"));
            for (int index = 0; index < 2; index++)
            {
                string requirement = index == 0 ? EquipmentTemplates.Required : EquipmentTemplates.Optional;
                navigation.SetItems(index, checks.Where(x => x.Item.Requirement == requirement).Select(x =>
                    new NativeChecklistNavigation.Item(x.Ticked, () => IsSatisfied(x.Item, x.Ticked, x.Quantity), () =>
                    {
                        int minimum = Math.Max(x.Item.MinQuantity, 1);
                        if (x.Quantity is { } quantity && (!int.TryParse(quantity.Text, out int actual) || actual < minimum))
                            quantity.Text = minimum.ToString();
                        x.Ticked.IsChecked = true;
                    }, x.Quantity)));
            }
            UpdateHeader();
        }

        void RenderTests()
        {
            editors.Clear();
            testCards.Children.Clear();
            var values = AppConstants.EquipmentTestStatuses.Select(UiText.Choice).ToArray();
            foreach (var test in tests)
            {
                priorTests.TryGetValue(test.TestType, out var prior);
                var status = UI.Combo(test.TestType + "状态", 125);
                status.DisplayMemberPath = nameof(UiChoice.Label);
                status.ItemsSource = values;
                status.SelectedItem = values.FirstOrDefault(x => x.Value == prior?.Status || prior is null && x.Value == "PENDING") ?? values[0];
                status.SelectionChanged += (_, _) => UpdateHeader();
                var note = UI.TextBox(test.TestType + "说明");
                note.Text = prior?.Note ?? "";
                var card = new Wpf.StackPanel();
                card.Children.Add(UI.Text(test.TestType, 14, true));
                card.Children.Add(UI.Text(test.Check, 12));
                card.Children.Add(UI.Commands(status, UI.Text($"上次测试：{FormatUiTime(prior?.TestedAt)}", 11)));
                card.Children.Add(UI.Text("现场说明 / 异常记录", 12));
                card.Children.Add(note);
                editors.Add((test, status, note, prior));
                testCards.Children.Add(UI.Card(card));
            }
            if (testCards.Children.Count == 0) testCards.Children.Add(UI.Text("当前设备没有定义测试项目。"));
            navigation.SetItems(2, editors.Select(x => new NativeChecklistNavigation.Item(x.Status,
                () => (x.Status.SelectedItem as UiChoice)?.Value == "PASSED", () =>
                {
                    x.Status.SelectedItem = values.First(choice => choice.Value == "PASSED");
                    forcedTests.Add(x.Test.TestType);
                }, x.Notes)));
        }

        void SaveChecklist()
        {
            if (!checklistDirty) return;
            var quantities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in checks)
            {
                if (item.Quantity is null) continue;
                if (!int.TryParse(item.Quantity.Text, out var value) || value < 0)
                    throw new InvalidDataException($"“{item.Item.Name}”的数量须为非负整数。");
                quantities.Add(item.Item.ItemId, value);
            }
            view = _fieldwork.SaveChecklist(projectRoot, row.EquipmentRef,
                checks.Where(item => item.Ticked.IsChecked == true).Select(item => item.Item.ItemId), quantities);
            checklistDirty = false;
        }

        void SaveTests(bool writeSummary)
        {
            var changed = false;
            for (var i = 0; i < editors.Count; i++)
            {
                var e = editors[i];
                string status = (e.Status.SelectedItem as UiChoice)?.Value ?? "PENDING";
                if (!forcedTests.Contains(e.Test.TestType) && status == (e.Prior?.Status ?? "PENDING") &&
                    e.Notes.Text == (e.Prior?.Note ?? "")) continue;
                var saved = _fieldwork.RecordEquipmentTest(projectRoot, row.EquipmentRef,
                    e.Test.TestType, status, e.Notes.Text);
                editors[i] = (e.Test, e.Status, e.Notes, saved);
                forcedTests.Remove(e.Test.TestType);
                changed = true;
            }
            if (!changed || !writeSummary) return;
            string dir = EnsureManagedOutputDirectory("equipment_test_export", "保存设备测试报告");
            string file = EquipmentOutput(dir, "设备测试", ".md");
            var latest = editors.Select(e => e.Prior).OfType<EquipmentTestRecord>().ToArray();
            FieldworkDocumentExportService.WriteEquipmentTestSummary(file, view.Equipment, latest);
            RegisterGeneratedBusinessFile(file, "fieldwork_export");
        }

        void AddCustom()
        {
            SaveChecklist();
            var values = WorkbenchDialogs.Prompt(dialog, "添加自定义项",
            [
                new("section", "分区", "自定义"),
                new("category", "类型", "工具"),
                new("name", "名称", Required: true),
                new("check", "清点内容", "确认数量、状态和可用性。", Multiline: true),
                new("requirement", "等级", EquipmentTemplates.Optional, [EquipmentTemplates.Required, EquipmentTemplates.Optional]),
                new("quantity", "默认数量", "1")
            ], 650, 510, null);
            if (values is null) return;
            if (!int.TryParse(values["quantity"], out int quantity)) quantity = 1;
            view = _fieldwork.AddCustomChecklistItem(projectRoot, row.EquipmentRef, values["name"], values["category"],
                values["requirement"], quantity, values["section"], values["check"]);
            RenderChecklist();
            tabs.SelectedIndex = values["requirement"] == EquipmentTemplates.Required ? 0 : 1;
            navigation.ActivateTab();
        }

        void Export()
        {
            SaveChecklist();
            SaveTests(writeSummary: false);
            string dir = EnsureManagedOutputDirectory("equipment_checklist_export", "导出设备清点 CSV");
            string file = EquipmentOutput(dir, "设备清点", ".csv");
            _fieldwork.ExportEquipmentChecklistCsv(projectRoot, row.EquipmentRef, file);
            RegisterGeneratedBusinessFile(file, "fieldwork_export");
            notice.Text = $"已导出 {Path.GetFileName(file)}";
        }

        string EquipmentOutput(string directory, string prefix, string extension)
        {
            string name = $"{prefix}_{view.Equipment.Model}_{view.Equipment.EquipmentId}_{DateTime.Now:yyyyMMdd_HHmmss}{extension}";
            var invalid = Path.GetInvalidFileNameChars();
            return Path.Combine(directory, string.Concat(name.Select(ch => invalid.Contains(ch) ? '_' : ch)));
        }

        void Run(string title, Action operation)
        {
            try { operation(); }
            catch (OperationCanceledException) { notice.Text = "操作已取消。"; }
            catch (Exception exception) { notice.Text = $"{title}未完成：{exception.Message}"; }
        }
    }
}
