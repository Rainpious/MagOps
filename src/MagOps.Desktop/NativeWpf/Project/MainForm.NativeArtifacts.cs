using System.Windows;
using MagOps.Core.Domain;
using MagOps.Desktop.NativeWpf;
using MagOps.Infrastructure.Storage;
using Wpf = System.Windows.Controls;
using UI = MagOps.Desktop.NativeWpf.Project.NativeProjectUi;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private Action? _nativeArtifactLedgerChanged;

    internal NativePage CreateNativeArtifactsPage()
    {
        Action? refreshView = null;
        Action<bool>? setEnabledView = null;
        var page = UI.Page("资料与归档");
        var search = UI.TextBox("搜索文件名、路径或备注", 190);
        var scope = UI.Combo("资料工区", 132);
        var roles = UI.Combo("资料类型", 118);
        roles.DisplayMemberPath = nameof(UiChoice.Label);
        roles.ItemsSource = new[] { new UiChoice("", "全部类型") }.Concat(new[]
        {
            "raw", "registry", "coordinate", "route", "route_result", "field", "processing", "derived", "figure",
            "report", "external_software", "project_management", "workarea", "other", "unclassified"
        }.Select(UiText.Choice));
        roles.SelectedIndex = 0;
        var extensions = UI.Combo("扩展名", 97);
        extensions.IsEditable = true;
        var missing = new Wpf.CheckBox { Content = "仅显示缺失", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 5) };
        var details = UI.Details("资料详情", 120);
        var count = UI.Text("");
        var importHealth = UI.Text("");
        var importing = false;
        var refreshing = false;
        string? observedRoot = null;
        var table = UI.Table("资料台账", ("文件名", nameof(ArtifactRecord.Name), 1.7),
            ("路径", nameof(ArtifactRecord.Path), 2.4), ("资料类型", "Role", 1),
            ("阶段", "ProcessingStage", .85), ("质量", nameof(ArtifactRecord.QualityStatus), .9),
            ("变更", nameof(ArtifactRecord.ChangeStatus), .8), ("备注", "Notes", 1.2));
        table.Height = 302;

        var filters = UI.Commands(UI.Text("搜索"), search, scope, roles, extensions, missing,
            UI.Button("清除筛选", ClearFilters));
        var scopedActions = UI.Commands(UI.Button("将所选工区设为当前", SetWorkingScope),
            UI.Button("刷新台账", () => Act("刷新资料台账", RefreshArtifacts)));
        page.Children.Add(filters);
        page.Children.Add(scopedActions);

        var intake = UI.Commands(UI.Button("添加原始资料", () => _ = ChooseNativeFiles(), true),
            UI.Button("打开最近归档", () => Act("打开最近归档", OpenLastRawImportFolder)),
            UI.Button("检查未完成导入", () => Act("检查未完成导入", InspectAndCleanupPartialImports)),
            UI.Button("目录规则", () => Act("打开目录规则", OpenFolderLayoutConfiguration)));
        var dropZone = UI.Card(UI.Text("拖入文件或文件夹，复制归档并校验 SHA-256。", 12));
        dropZone.AllowDrop = true;
        dropZone.PreviewDragOver += (_, args) =>
        {
            args.Effects = !importing && args.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
            args.Handled = true;
        };
        dropZone.Drop += async (_, args) =>
        {
            args.Handled = true;
            if (args.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths && paths.Length > 0)
                await Import(paths);
        };
        page.Children.Add(intake);
        page.Children.Add(dropZone);
        page.Children.Add(importHealth);

        var operations = UI.Commands(
            UI.Button("编辑资料", () => ApplyToSelection("编辑资料", EditArtifact)),
            UI.Button("编辑备注", () => ApplyToSelection("编辑备注", row => EditArtifactProperty(row, nameof(ArtifactRecord.Notes)))),
            UI.Button("切换选用", () => ApplyToSelection("切换选用", ToggleArtifactSelected)),
            UI.Button("设置工区归属", () => ApplyToSelection("设置工区归属", AssignArtifactWorkarea)),
            UI.Button("定位文件", () => ApplyToSelection("定位文件", RevealArtifactInExplorer)),
            UI.Button("查看详情", () =>
            {
                if (table.SelectedItem is ArtifactRecord row)
                    UI.ShowText(page, row.Name, BuildArtifactDetailText(row));
            }),
            UI.Button("归档结果", () => UI.ShowText(page, "归档结果", _artifactWorkspace.NativeImportResultText)));
        page.Children.Add(operations);
        page.Children.Add(count);
        page.Children.Add(UI.Card(table));
        page.Children.Add(UI.Card(details));

        table.SelectionChanged += (_, _) => ShowSelected();
        table.MouseDoubleClick += (_, _) => ApplyToSelection("定位文件", RevealArtifactInExplorer);
        search.TextChanged += (_, _) => Filter();
        scope.SelectionChanged += (_, _) => Filter();
        roles.SelectionChanged += (_, _) => Filter();
        extensions.SelectionChanged += (_, _) => Filter();
        extensions.KeyDown += (_, args) =>
        {
            if (args.Key == System.Windows.Input.Key.Enter) Filter();
        };
        missing.Checked += (_, _) => Filter();
        missing.Unchecked += (_, _) => Filter();

        void ShowSelected()
        {
            details.Text = table.SelectedItem is ArtifactRecord row
                ? BuildArtifactDetailText(row)
                : "选中资料后可核对文件路径、来源、版本和哈希。";
        }

        void Refresh()
        {
            var active = ProjectPaths.HasProject(Root);
            sideEnabled(active);
            var records = active ? _artifactCache : [];
            refreshing = true;
            try
            {
                bool changed = !string.Equals(observedRoot, Root, StringComparison.OrdinalIgnoreCase);
                var selectedScope = changed ? "" : (scope.SelectedItem as ArtifactScopeItem)?.Key;
                var ext = changed ? "" : extensions.Text;
                observedRoot = Root;
                if (changed)
                {
                    search.Text = "";
                    roles.SelectedIndex = 0;
                    missing.IsChecked = false;
                }
                var scopes = new List<ArtifactScopeItem> { new("", "全部资料", records.Count) };
                if (active)
                {
                    var projectCount = records.Count(x => x.WorkareaAssignmentStatus == "PROJECT");
                    var reviewCount = records.Count(x => x.WorkareaAssignmentStatus == "REVIEW_REQUIRED");
                    if (projectCount > 0) scopes.Add(new("__PROJECT__", "项目级", projectCount));
                    if (reviewCount > 0) scopes.Add(new("__REVIEW__", "待确认归属", reviewCount));
                    var assigned = records.Where(row => row.WorkareaAssignmentStatus == "ASSIGNED")
                        .GroupBy(row => row.WorkareaRef, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
                    foreach (var workarea in _workspace.GetWorkareas(Root))
                    {
                        if (assigned.TryGetValue(workarea.WorkareaId, out int assignedCount))
                            scopes.Add(new(workarea.WorkareaId, workarea.DisplayName, assignedCount, workarea.WorkareaId, workarea.Path));
                    }
                }
                scope.ItemsSource = scopes;
                scope.SelectedItem = scopes.FirstOrDefault(item => item.Key == selectedScope) ?? scopes[0];
                var extChoices = new[] { "全部扩展名" }.Concat(records.Select(row => Path.GetExtension(row.Path))
                    .Where(extension => !string.IsNullOrWhiteSpace(extension))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)).ToArray();
                extensions.ItemsSource = extChoices;
                extensions.Text = string.IsNullOrWhiteSpace(ext) ? extChoices[0] : ext;
                importHealth.Text = active ? _artifactWorkspace.NativeImportHealthText : "请先打开项目。";
            }
            finally { refreshing = false; }
            Filter();
        }

        void sideEnabled(bool enabled)
        {
            filters.IsEnabled = scopedActions.IsEnabled = operations.IsEnabled = enabled;
            intake.IsEnabled = dropZone.IsEnabled = enabled && !importing;
        }

        void Filter()
        {
            if (refreshing) return;
            string activeScope = (scope.SelectedItem as ArtifactScopeItem)?.Key ?? "";
            string role = (roles.SelectedItem as UiChoice)?.Value ?? "";
            var selectedId = (table.SelectedItem as ArtifactRecord)?.ArtifactId;
            var rows = FilterArtifactRecords(ProjectPaths.HasProject(Root) ? _artifactCache : [],
                activeScope, search.Text.Trim(), role, extensions.Text, missing.IsChecked == true);
            table.ItemsSource = rows;
            table.SelectedItem = rows.FirstOrDefault(row => row.ArtifactId == selectedId);
            count.Text = $"显示 {rows.Count} 条资料";
            ShowSelected();
        }

        void ClearFilters()
        {
            refreshing = true;
            try
            {
                search.Text = "";
                roles.SelectedIndex = 0;
                scope.SelectedIndex = 0;
                extensions.SelectedIndex = 0;
                missing.IsChecked = false;
            }
            finally { refreshing = false; }
            Filter();
        }

        void ApplyToSelection(string operation, Action<ArtifactRecord> handler)
        {
            if (table.SelectedItem is ArtifactRecord row)
                Act(operation, () => handler(row));
        }

        void Act(string operation, Action callback)
        {
            RunUi(operation, callback);
            refreshView?.Invoke();
        }

        void SetWorkingScope()
        {
            if (scope.SelectedItem is not ArtifactScopeItem { IsWorkarea: true } item)
                return;
            Act("设为当前工作工区", () =>
            {
                if (item.WorkareaPath is { Length: > 0 } path && SetCurrentWorkareaRelativePath(path))
                    SetStatus($"当前工作工区已设为：{item.Label}");
            });
        }

        async Task ChooseNativeFiles()
        {
            if (importing) return;
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要复制归档的原始资料",
                InitialDirectory = FileInteractions.For(this, "raw-intake").Initial(),
                Multiselect = true,
                CheckFileExists = true,
            };
            var owner = Window.GetWindow(page);
            bool? result = owner is null ? picker.ShowDialog() : picker.ShowDialog(owner);
            if (result == true) await Import(picker.FileNames);
        }

        async Task Import(string[] paths)
        {
            if (importing) return;
            importing = true;
            setEnabledView?.Invoke(true);
            try { await RunUiAsync("原始资料归档", () => ImportRawMaterialPathsAsync(paths)); }
            finally
            {
                importing = false;
                refreshView?.Invoke();
            }
        }

        refreshView = Refresh;
        setEnabledView = sideEnabled;
        _nativeArtifactLedgerChanged = () =>
        {
            if (IsFeatureActive(FeatureIds.ArtifactWorkspace)) Refresh();
        };
        return new(UI.Scroll(page), Refresh);
    }
}
