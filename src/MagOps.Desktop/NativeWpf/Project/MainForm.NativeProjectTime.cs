using System.Windows;
using Wpf = System.Windows.Controls;
using UI = MagOps.Desktop.NativeWpf.Project.NativeProjectUi;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private void EditNativeProjectTimeZone(Window owner)
    {
        var content = new Wpf.StackPanel { Margin = new Thickness(16) };
        content.Children.Add(UI.Text("工区继承项目时区。作业时间和业务日报按项目时区分组，日变及 T0 的 UTC 计算保持一致。"));
        var timeZones = TimeZoneInfo.GetSystemTimeZones();
        var choice = UI.Combo("项目时区");
        choice.ItemsSource = timeZones;
        choice.DisplayMemberPath = nameof(TimeZoneInfo.DisplayName);
        choice.SelectedItem = timeZones.FirstOrDefault(zone => zone.Id == _projectTimeZone.Id)
            ?? timeZones.FirstOrDefault(zone => zone.BaseUtcOffset == _projectTimeZone.BaseUtcOffset && !zone.SupportsDaylightSavingTime);
        choice.Margin = new Thickness(0, 12, 0, 7);
        content.Children.Add(choice);
        var dialog = UI.CreateDialog(owner, "项目时区", content, 590, 208);
        var caption = UI.Text("");
        var save = UI.Button("保存项目时区", () =>
        {
            if (choice.SelectedItem is not TimeZoneInfo zone)
            {
                caption.Text = "请选择项目时区。";
                return;
            }
            try
            {
                CommitProjectTimeZone(zone);
                dialog.DialogResult = true;
            }
            catch (Exception exception)
            {
                caption.Text = exception.Message;
            }
        }, true);
        save.IsDefault = true;
        var cancel = UI.Button("取消", () => dialog.Close());
        cancel.IsCancel = true;
        content.Children.Add(UI.Commands(save, cancel));
        content.Children.Add(caption);
        if (dialog.ShowDialog() == true) ApplyProjectTimeZoneChange();
    }
}
