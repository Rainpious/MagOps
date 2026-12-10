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
    internal NativePage CreateNativeProjectPage()
    {
        Action? reloadView = null;
        var overview = UI.Page("项目看板");
        var tabs = new Wpf.TabControl();
        var title = UI.Text("未载入项目", 19, true);
        var root = UI.Text("", 12);
        var meta = UI.Text("");
        var status = new Wpf.StackPanel();
        var stats = new Wpf.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 7, 0, 3) };
        var counts = new Dictionary<string, Wpf.TextBlock>();
        foreach (string label in new[] { "工区", "未完成任务", "资料", "未解决问题" })
        {
            var metric = new Wpf.StackPanel { Margin = new Thickness(8, 2, 8, 1) };
            counts[label] = UI.Text("0", 19, true);
            metric.Children.Add(counts[label]);
            metric.Children.Add(UI.Text(label, 11));
            stats.Children.Add(metric);
        }
        var gates = new Wpf.WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
        var gateButtons = new Dictionary<string, Wpf.Button>();
        foreach (string gate in AppConstants.GateNames)
        {
            string currentGate = gate;
            gateButtons[gate] = UI.Button(UiText.Display(gate), () => Act("查看门禁详情", () => ShowGateDetail(currentGate)));
            gates.Children.Add(gateButtons[gate]);
        }
        var next = UI.Text("");
        next.Margin = new Thickness(0, 7, 0, 3);
        status.Children.Add(title);
        status.Children.Add(root);
        status.Children.Add(meta);
        status.Children.Add(stats);
        status.Children.Add(gates);
        status.Children.Add(next);
        overview.Children.Add(UI.Card(status));

        var areaGrid = UI.Table("工区", ("工区", nameof(WorkareaRecord.DisplayName), 1.2),
            ("状态", nameof(WorkareaRecord.Status), .8), ("路径", nameof(WorkareaRecord.Path), 1.7),
            ("备注", nameof(WorkareaRecord.Notes), 1), ("更新时间", nameof(WorkareaRecord.UpdatedAt), 1));
        var taskGrid = UI.Table("任务", ("任务", nameof(TaskRecord.Title), 1.7),
            ("工区", nameof(TaskRecord.Workarea), .8), ("负责人", nameof(TaskRecord.Owner), .7),
            ("优先级", nameof(TaskRecord.Priority), .6), ("状态", nameof(TaskRecord.Status), .8),
            ("截止", nameof(TaskRecord.Due), .9), ("备注", nameof(TaskRecord.Notes), .8));
        areaGrid.Height = 190;
        taskGrid.Height = 190;
        void AreaStatus()
        {
            if (areaGrid.SelectedItem is WorkareaRecord row)
                Act("修改工区状态", () => ChangeWorkareaStatus(row));
        }
        void TaskEdit()
        {
            if (taskGrid.SelectedItem is TaskRecord row)
                Act("编辑任务", () => EditTask(row));
        }

        areaGrid.MouseDoubleClick += (_, _) => AreaStatus();
        taskGrid.MouseDoubleClick += (_, _) => TaskEdit();
        var areas = new Wpf.StackPanel();
        areas.Children.Add(UI.Text("工区", 15, true));
        var areaActions = UI.Commands(UI.Button("工区状态", AreaStatus, true),
            UI.Button("同步工区", () => Act("同步工区", SynchronizeNativeWorkareas)),
            UI.Button("项目状态", () => Act("项目状态", ChangeProjectStatus)),
            UI.Button("门禁状态", () => Act("门禁状态", ChangeGate)),
            UI.Button("项目时区", () => Act("项目时区", EditProjectTimeZone)),
            UI.Button("数据校验", () => Act("管理数据校验", ValidateManagementData)),
            UI.Button("创建快照", () => Act("创建管理快照", CreateManagementSnapshot)),
            UI.Button("目录布局规则", () => Act("打开目录布局规则", OpenFolderLayoutConfiguration)),
            UI.Button("更新 IGRF 系数", () => Act("更新 IGRF 系数", UpdateIgrfConfiguration)),
            UI.Button("恢复内置 IGRF", () => Act("恢复内置 IGRF", RestoreEmbeddedIgrfConfiguration)));
        areas.Children.Add(areaActions);
        areas.Children.Add(areaGrid);
        overview.Children.Add(UI.Card(areas));

        var tasks = new Wpf.StackPanel();
        tasks.Children.Add(UI.Text("任务", 15, true));
        var taskActions = UI.Commands(UI.Button("新增任务", () => Act("新增任务", AddTask), true),
            UI.Button("编辑任务", TaskEdit), UI.Button("查看任务锁", () => Act("查看任务锁", ShowTaskLock)));
        tasks.Children.Add(taskActions);
        tasks.Children.Add(taskGrid);
        overview.Children.Add(UI.Card(tasks));

        var overviewTab = new Wpf.TabItem { Header = "概览", Content = UI.Scroll(overview) };
        var directory = BuildNativeDirectoryView();
        var directoryTab = new Wpf.TabItem { Header = "目录管理", Content = directory.View };
        tabs.Items.Add(overviewTab);
        tabs.Items.Add(directoryTab);
        tabs.SelectionChanged += (sender, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, sender) && ReferenceEquals(tabs.SelectedItem, directoryTab))
                directory.RefreshList();
        };

        void Reload()
        {
            bool active = IsProjectInitialized();
            title.Text = active ? _projectNameValue.Text : "未载入项目";
            root.Text = active ? Root : "";
            meta.Text = active
                ? $"{_projectStatusValue.Text}  ·  当前工区 {_projectCurrentWorkareaValue.Text}  ·  中央子午线 {_projectCentralMeridianValue.Text}  ·  {ProjectTime.Label(_projectTimeZone)}"
                : "打开或新建项目后可查看工区、任务和作业门禁。";
            counts["工区"].Text = active ? _projectWorkareaCountValue.Text : "0";
            counts["未完成任务"].Text = active ? _projectOpenTaskCountValue.Text : "0";
            counts["资料"].Text = active ? _projectArtifactCountValue.Text : "0";
            counts["未解决问题"].Text = active ? _projectIssueCountValue.Text : "0";
            next.Text = active ? _projectNextActionValue.Text : "";
            foreach (var gate in gateButtons)
            {
                gate.Value.Content = _projectGateLabels.TryGetValue(gate.Key, out var label)
                    ? label.Text : UiText.Display(gate.Key);
                gate.Value.IsEnabled = active;
            }
            areaActions.IsEnabled = taskActions.IsEnabled = active;
            directoryTab.IsEnabled = active;
            var areaId = (areaGrid.SelectedItem as WorkareaRecord)?.WorkareaId ?? CurrentWorkareaId;
            var taskId = (taskGrid.SelectedItem as TaskRecord)?.TaskId;
            var areaRows = active ? _workareaGrid.DataSource as IEnumerable<WorkareaRecord> : null;
            var taskRows = active ? _taskGrid.DataSource as IEnumerable<TaskRecord> : null;
            areaGrid.ItemsSource = areaRows;
            taskGrid.ItemsSource = taskRows;
            areaGrid.SelectedItem = areaRows?.FirstOrDefault(row => row.WorkareaId == areaId);
            taskGrid.SelectedItem = taskRows?.FirstOrDefault(row => row.TaskId == taskId);
            directory.RefreshState();
        }

        void Act(string operation, Action callback)
        {
            RunUi(operation, callback);
            reloadView?.Invoke();
        }

        reloadView = Reload;
        return new(tabs, Reload);
    }

    private void ShowProjectInformation(string message, string title, bool warning = false)
    {
        if (NativeOwner is { } owner)
        {
            System.Windows.MessageBox.Show(owner, message, title, MessageBoxButton.OK,
                warning ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        else
        {
            System.Windows.Forms.MessageBox.Show(this, message, title, MessageBoxButtons.OK,
                warning ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
    }

    private void SynchronizeNativeWorkareas()
    {
        _workspace.SyncWorkareas(Root);
        _artifactPreparedRoot = "";
        RefreshProject();
        RefreshArtifacts();
        RefreshWorkareaContextSelectors();
    }

    private (FrameworkElement View, Action RefreshList, Action RefreshState) BuildNativeDirectoryView()
    {
        var page = UI.Page("工区目录", "先预览更名与受影响的路径引用，再确认执行。");
        var area = UI.Combo("所选工区", 290);
        var name = UI.TextBox("新的文件夹名称", 170);
        var journals = UI.Combo("待恢复事务", 290);
        var previewText = UI.Details("更名影响", 156);
        var consent = new Wpf.CheckBox { Content = _directoryConsent.Text, Margin = new Thickness(0, 6, 0, 7) };
        var recoveryConsent = new Wpf.CheckBox { Content = _directoryRecoveryConsent.Text, Margin = new Thickness(0, 6, 0, 7) };
        var isSyncing = false;
        Action? refreshView = null;

        var preview = UI.Button("预览更名影响", () => _ = RunDirectoryCommand(PreviewDirectoryRenameAsync), true);
        var apply = UI.Button("执行已预览的更名", () => _ = RunDirectoryCommand(ApplyDirectoryRenameAsync));
        var recover = UI.Button("恢复到更名前", () => _ = RunDirectoryCommand(RecoverDirectoryRenameAsync));
        var refresh = UI.Button("刷新目录", RefreshList);
        var open = UI.Button("打开所选目录", () => RunUi("打开目录", () =>
        {
            if (_directoryWorkarea.SelectedItem is not DirectoryAreaChoice choice) return;
            string path = Path.GetFullPath(Path.Combine(Root, choice.Path));
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }));
        page.Children.Add(UI.Text("已登记工区"));
        page.Children.Add(area);
        page.Children.Add(UI.Text("新的文件夹名称"));
        page.Children.Add(name);
        page.Children.Add(UI.Commands(preview, refresh, open));
        page.Children.Add(previewText);
        page.Children.Add(consent);
        page.Children.Add(apply);
        page.Children.Add(UI.Text("未完成事务恢复", 15, true));
        page.Children.Add(journals);
        page.Children.Add(recoveryConsent);
        page.Children.Add(recover);

        area.SelectionChanged += (_, _) =>
        {
            if (isSyncing) return;
            _directoryWorkarea.SelectedItem = area.SelectedItem;
            RefreshState();
        };
        name.TextChanged += (_, _) =>
        {
            if (isSyncing) return;
            _directoryName.Text = name.Text;
            RefreshState();
        };
        journals.SelectionChanged += (_, _) =>
        {
            if (isSyncing) return;
            _directoryRecovery.SelectedItem = journals.SelectedItem;
            RefreshState();
        };
        consent.Checked += (_, _) => SyncConsent();
        consent.Unchecked += (_, _) => SyncConsent();
        recoveryConsent.Checked += (_, _) => SyncConsent();
        recoveryConsent.Unchecked += (_, _) => SyncConsent();

        void SyncConsent()
        {
            if (isSyncing) return;
            _directoryConsent.Checked = consent.IsChecked == true;
            _directoryRecoveryConsent.Checked = recoveryConsent.IsChecked == true;
            RefreshState();
        }

        void RefreshList()
        {
            RunUi("读取目录管理", RefreshDirectoryManagement);
            refreshView?.Invoke();
        }

        void RefreshState()
        {
            isSyncing = true;
            try
            {
                var availableAreas = _directoryWorkarea.Items.Cast<DirectoryAreaChoice>().ToArray();
                if (area.ItemsSource is not DirectoryAreaChoice[] priorAreas || !priorAreas.SequenceEqual(availableAreas))
                    area.ItemsSource = availableAreas;
                var availableJournals = _directoryRecovery.Items.Cast<string>().ToArray();
                if (journals.ItemsSource is not string[] priorJournals || !priorJournals.SequenceEqual(availableJournals))
                    journals.ItemsSource = availableJournals;
                area.SelectedItem = _directoryWorkarea.SelectedItem;
                journals.SelectedItem = _directoryRecovery.SelectedItem;
                if (name.Text != _directoryName.Text) name.Text = _directoryName.Text;
                previewText.Text = _directoryDetails.Text;
                consent.IsChecked = _directoryConsent.Checked;
                recoveryConsent.IsChecked = _directoryRecoveryConsent.Checked;
                apply.IsEnabled = !_directoryBusy && _directoryConsent.Checked && _directoryPlan?.CanApply == true;
                recover.IsEnabled = !_directoryBusy && _directoryRecoveryConsent.Checked && _directoryRecovery.SelectedItem is string;
                open.IsEnabled = preview.IsEnabled = !_directoryBusy && _directoryWorkarea.SelectedItem is DirectoryAreaChoice;
                refresh.IsEnabled = area.IsEnabled = name.IsEnabled = journals.IsEnabled = !_directoryBusy;
                consent.IsEnabled = !_directoryBusy && _directoryPlan?.CanApply == true;
                recoveryConsent.IsEnabled = !_directoryBusy && _directoryRecovery.SelectedItem is string;
            }
            finally { isSyncing = false; }
        }

        async Task RunDirectoryCommand(Func<Task> command)
        {
            if (_directoryBusy) return;
            var task = command();
            refreshView?.Invoke();
            await task;
            refreshView?.Invoke();
        }

        refreshView = RefreshState;
        _projectWorkareaContext.Changed += (_, _) => RefreshState();
        return (UI.Scroll(page), RefreshList, RefreshState);
    }
}
