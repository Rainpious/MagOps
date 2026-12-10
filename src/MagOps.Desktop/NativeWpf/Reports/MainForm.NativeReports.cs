using MagOps.Infrastructure.Services;
using MagOps.Desktop.NativeWpf;
using MagOps.Desktop.NativeWpf.Reports;
using MagOps.Reporting;
using Wpf = System.Windows;
using Wc = System.Windows.Controls;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private NativeReportWorkspace? _nativeReportWorkspace;

    internal NativePage CreateNativeReportPage()
    {
        var view = new NativeReportWorkspace(new ReportCommands(
            () => RunNativeReportAction("保存报告资料", () => SaveReportInputs()),
            () => RunNativeReportAction("检查报告资料", () => BuildReport(false)),
            () => RunNativeReportAction("生成报告草稿", () => BuildReport(true)),
            () => RunNativeReportAction("生成审阅与交付文件", () => BuildReport(true, true)),
            () => RunNativeReportAction("重新识别已有成果", () => DiscoverReportSources(true)),
            () => RunNativeReportAction("打开报告目录", OpenReportOutputDirectory),
            () => RunNativeReportAction("另存报告模板", ExportReportTemplate),
            () => RunNativeReportAction("引用当前设计身份", ImportReportDesign),
            () => RunNativeReportAction("引用共用资料", EditReportSharedSources),
            () => NavigateFeature(FeatureIds.QualityChecks),
            label => RunNativeReportAction(label, () =>
            {
                if (label.Contains("塔尔曼", StringComparison.Ordinal)) ManageTarmanReport(label);
                else ManagePingquanReport(label);
            })));
        if (ReportState?.HasChanges == true)
            view.LoadInputs(ReportState.ReadInputs(), "当前工区：" + CurrentWorkareaRelativePath, changed: true);
        else
            _reportContextNeedsLoad = true;
        _nativeReportWorkspace = view;
        view.Changed += (_, _) => UpdateDirtyStateIndicator();
        bool active = false;
        long observedRevision = -1;
        void Refresh()
        {
            long revision = _projectWorkareaContext.Current.Revision;
            if (active && !_reportContextNeedsLoad && observedRevision == revision) return;
            active = true;
            observedRevision = revision;
            LoadReportContext();
        }
        return new NativePage(view, Refresh, () => active = false);
    }

    private void RunNativeReportAction(string title, Action action)
    {
        try
        {
            if (ResolveSiteDraft(title)) action();
        }
        catch (OperationCanceledException) { SetStatus("操作已取消。"); }
        catch (Exception ex)
        {
            string log = LogService.LogException(Directory.Exists(Root) ? Root : null, ex, title);
            SetStatus($"操作失败：{ex.Message}");
            NativeOwnedUi.Alert(_nativeReportWorkspace!, title, $"{ex.Message}\n\n{DescribeErrorLog(log)}");
        }
    }

    private T RunReportOperation<T>(string title, string message, Func<T> worker) =>
        _nativeReportWorkspace is { } native ? NativeOwnedUi.Run(native, title, message, worker) :
            BusyOperationDialog.Run(this, title, message, worker);

    private string ChooseNativeReportOutputDirectory(string operation, string title)
    {
        if (_nativeReportWorkspace is not { } view) return ChooseCustomOutputDirectory(operation, title);
        return ChooseNativeOwnedOutputDirectory(view, operation, title);
    }

    private string ChooseNativeOwnedOutputDirectory(Wpf.FrameworkElement view, string operation, string title)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = title + "（请选择输出文件夹）" };
        var history = FileInteractions.For(this, operation, "output");
        NativeOwnedUi.SetInitialDirectory(picker, history.Initial(business: GetToolOutputInitialDirectory()));
        return NativeOwnedUi.ShowFile(view, picker) ? picker.FolderName : throw new OperationCanceledException();
    }

    private string? ChooseReportInput(string title, string filter, string? initialDirectory = null)
    {
        if (_nativeReportWorkspace is { } native)
        {
            var nativeDialog = NativeOwnedUi.OpenFile(title, filter);
            NativeOwnedUi.SetInitialDirectory(nativeDialog, initialDirectory);
            return NativeOwnedUi.ShowFile(native, nativeDialog) ? nativeDialog.FileName : null;
        }

        using var legacy = new OpenFileDialog { Title = title, Filter = filter, InitialDirectory = initialDirectory ?? "" };
        return legacy.ShowDialog(this) == DialogResult.OK ? legacy.FileName : null;
    }

    private string? ChooseReportWorkfile(string directory, string name, string title)
    {
        if (_nativeReportWorkspace is not { } native)
        {
            using var legacy = NewWorkfileDialog(directory, name, title);
            return legacy.ShowDialog(this) == DialogResult.OK ? legacy.FileName : null;
        }

        var picker = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Word 文档 (*.docx)|*.docx", InitialDirectory = directory, FileName = name,
            Title = title, OverwritePrompt = false, AddExtension = true
        };
        picker.FileOk += (_, args) =>
        {
            if (!File.Exists(picker.FileName)) return;
            args.Cancel = true;
            NativeOwnedUi.Alert(native, title, "此文件已存在，请另取文件名。");
        };
        return NativeOwnedUi.ShowFile(native, picker) ? picker.FileName : null;
    }

    private Dictionary<string, string>? SelectNativePingquanEquipment(NativeReportWorkspace view, PingquanReport report,
        Dictionary<string, string> saved)
    {
        var root = new Wc.DockPanel { Margin = new Wpf.Thickness(12) };
        var choices = new Dictionary<string, Wc.ComboBox>();
        var form = new Wc.StackPanel();
        var devices = report.Equipment();
        foreach (var (key, label) in PingquanReport.Fields.Where(field => field.Key != "info.Project"))
        {
            string old = saved.GetValueOrDefault(key) ?? "";
            var items = new List<KeyValuePair<string, string>> { new("", "暂不选用") };
            items.AddRange(devices.Where(device => PingquanReport.EquipmentKey(device).Length > 0)
                .Select(device => new KeyValuePair<string, string>(PingquanReport.EquipmentKey(device),
                    $"{device.Category}　{device.Model}　{PingquanReport.EquipmentKey(device)}")));
            if (old.Length > 0 && items.All(item => item.Key != old)) items.Add(new(old, "台账中已找不到：" + old));
            form.Children.Add(NativeOwnedUi.Text(label, subdued: true));
            var combo = new Wc.ComboBox { ItemsSource = items, DisplayMemberPath = "Value", SelectedValuePath = "Key",
                SelectedValue = old, Margin = new Wpf.Thickness(0, 2, 0, 7) };
            form.Children.Add(combo);
            choices[key] = combo;
        }
        var dialog = NativeOwnedUi.Dialog(view, "选择本报告采用的台账设备", 610, 355, root);
        NativeOwnedUi.AddButtons(root, dialog, "采用选择", () => true);
        root.Children.Add(new Wc.ScrollViewer { Content = form });
        return dialog.ShowDialog() == true ? choices.ToDictionary(pair => pair.Key, pair => pair.Value.SelectedValue as string ?? "") : null;
    }

    private bool? ChooseNativeTarmanAssembly(NativeReportWorkspace view)
    {
        var root = new Wc.DockPanel { Margin = new Wpf.Thickness(12) };
        var form = new Wc.StackPanel();
        form.Children.Add(NativeOwnedUi.Text("装配位置及所需来源", 16));
        foreach (var slot in TarmanReport.AssemblySlots)
            form.Children.Add(NativeOwnedUi.Text(slot.Position + "　" + slot.Input, subdued: true));
        var dialog = NativeOwnedUi.Dialog(view, "塔尔曼第二轮装配", 700, 440, root);
        bool history = false;
        var actions = new Wc.WrapPanel { HorizontalAlignment = Wpf.HorizontalAlignment.Right };
        actions.Children.Add(NativeOwnedUi.Button("建立框架", () => dialog.DialogResult = true));
        actions.Children.Add(NativeOwnedUi.Button("从已有报告试填卷首及人员表…", () => { history = true; dialog.DialogResult = true; }, true));
        actions.Children.Add(NativeOwnedUi.Button("取消", () => dialog.DialogResult = false));
        Wc.DockPanel.SetDock(actions, Wc.Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(new Wc.ScrollViewer { Content = form });
        return dialog.ShowDialog() == true ? history : null;
    }
}
