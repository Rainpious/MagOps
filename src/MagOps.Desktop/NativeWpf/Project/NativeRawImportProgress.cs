using System.Windows;
using MagOps.Infrastructure.Services;
using Wpf = System.Windows.Controls;

namespace MagOps.Desktop.NativeWpf.Project;

internal sealed class NativeRawImportProgress : IDisposable
{
    private readonly Window owner;
    private readonly Window progressWindow;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Wpf.TextBlock stage = NativeProjectUi.Text("正在准备导入…", 15, true);
    private readonly Wpf.TextBlock file = NativeProjectUi.Text("", 12);
    private readonly Wpf.TextBlock detail = NativeProjectUi.Text("", 12);
    private readonly Wpf.ProgressBar indicator = new() { Height = 9, Maximum = 1, Margin = new Thickness(0, 8, 0, 8) };
    private readonly Wpf.Button cancel;
    private readonly bool ownerWasEnabled;
    private bool closed;

    internal NativeRawImportProgress(Window owner)
    {
        this.owner = owner;
        ownerWasEnabled = owner.IsEnabled;
        cancel = NativeProjectUi.Button("取消", Cancel);
        var panel = new Wpf.StackPanel { Margin = new Thickness(17) };
        panel.Children.Add(stage);
        panel.Children.Add(file);
        panel.Children.Add(indicator);
        panel.Children.Add(detail);
        panel.Children.Add(NativeProjectUi.Commands(cancel));
        progressWindow = NativeProjectUi.CreateDialog(owner, "原始资料归档", panel, 650, 242);
        progressWindow.Closing += (_, args) =>
        {
            if (closed) return;
            args.Cancel = true;
            Cancel();
        };
    }

    internal CancellationToken Token => cancellation.Token;

    internal void Show()
    {
        progressWindow.Show();
        owner.IsEnabled = false;
    }

    internal void Report(RawImportProgress value)
    {
        if (closed) return;
        var name = value.Phase switch
        {
            "PREPARING" => "准备",
            "HASHING" => "计算 SHA-256",
            "COPYING" => "复制",
            "VERIFIED" => "校验完成",
            "SKIPPED_DUPLICATE" => "重复文件已跳过",
            "FAILED" => "文件失败",
            "CANCELLED" => "已取消",
            "PARTIAL" => "部分完成",
            "COMPLETED" => "完成",
            _ => value.Phase,
        };
        stage.Text = value.TotalFiles > 0
            ? $"文件 {Math.Min(value.CurrentIndex, value.TotalFiles)} / {value.TotalFiles}  ·  {name}"
            : name;
        file.Text = value.CurrentFile;
        detail.Text = value.Message;
        double ratio = value.CurrentTotalBytes > 0
            ? value.CurrentBytes / (double)value.CurrentTotalBytes
            : value.TotalFiles > 0 ? (value.CurrentIndex - 1d) / value.TotalFiles : 0;
        indicator.Value = Math.Clamp(ratio, 0, 1);
    }

    private void Cancel()
    {
        if (cancellation.IsCancellationRequested) return;
        cancel.IsEnabled = false;
        cancel.Content = "正在取消…";
        cancellation.Cancel();
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        progressWindow.Close();
        owner.IsEnabled = ownerWasEnabled;
        cancellation.Dispose();
    }
}
