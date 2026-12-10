using MagOps.Infrastructure.Services;
using Wpf = System.Windows;
using Wc = System.Windows.Controls;
using Wa = System.Windows.Automation;

namespace MagOps.Desktop.NativeWpf.Oasis;

internal sealed class NativeOasisWorkspace : Wc.UserControl
{
    private readonly Func<ProjectWorkareaContextSnapshot> context;
    private readonly Func<ProjectWorkareaContextSnapshot, CancellationToken, Task<string>> search;
    private readonly Func<string, string> initialDirectory;
    private readonly Action<string, bool> draw;
    private readonly Wc.TextBox input = new() { MinHeight = 32, Padding = new Wpf.Thickness(7,4,7,4) };
    private readonly Wc.TextBlock explanation = NativeOwnedUi.Text("", subdued: true);
    private readonly Wc.Button generate;
    private CancellationTokenSource? lookup;
    private long revision = -1;
    private bool manual;
    private bool filling;

    internal NativeOasisWorkspace(Func<ProjectWorkareaContextSnapshot> context,
        Func<ProjectWorkareaContextSnapshot, CancellationToken, Task<string>> search,
        Func<string, string> initialDirectory, Action<string, bool> draw)
    {
        this.context = context;
        this.search = search;
        this.initialDirectory = initialDirectory;
        this.draw = draw;
        var root = new Wc.StackPanel { Margin = new Wpf.Thickness(16), MaxWidth = 1080,
            HorizontalAlignment = Wpf.HorizontalAlignment.Stretch };
        root.Children.Add(NativeOwnedUi.Text("Oasis 成图", 24));
        root.Children.Add(NativeOwnedUi.Text("分线成果", 14));
        var row = new Wc.DockPanel { Margin = new Wpf.Thickness(0, 8, 0, 8) };
        generate = NativeOwnedUi.Button("生成图件与 KMZ…", () => this.draw(InputPath, manual), true);
        generate.IsEnabled = false;
        Wc.DockPanel.SetDock(generate, Wc.Dock.Right);
        row.Children.Add(generate);
        var browse = NativeOwnedUi.Button("浏览…", Browse);
        Wc.DockPanel.SetDock(browse, Wc.Dock.Right);
        row.Children.Add(browse);
        Wa.AutomationProperties.SetName(input, "分线成果文件");
        input.AllowDrop = true;
        input.ToolTip = "拖入分线成果 CSV 或 CSV.GZ，或粘贴路径";
        input.PreviewDragOver += (_, e) =>
        {
            e.Effects = DropPath(e) is not null ? Wpf.DragDropEffects.Copy : Wpf.DragDropEffects.None;
            e.Handled = true;
        };
        input.PreviewDrop += (_, e) =>
        {
            if (DropPath(e) is { } accepted) input.Text = accepted;
            else explanation.Text = "请拖入一份分线成果 .csv 或 .csv.gz 文件。";
            e.Handled = true;
        };
        input.TextChanged += (_, _) =>
        {
            if (!filling)
            {
                CancelLookup();
                manual = InputPath.Length > 0;
                explanation.Text = manual ? "使用手动选择的分线成果。" : "";
            }
            UpdateButton();
        };
        row.Children.Add(input);
        root.Children.Add(row);
        root.Children.Add(explanation);
        Content = root;
        Unloaded += (_, _) => Deactivate();
    }

    private string InputPath => input.Text.Trim().Trim('"');

    private bool active;

    internal async void RefreshInput()
    {
        var current = context();
        if (active && revision == current.Revision) return;
        active = true;
        CancelLookup();
        if (revision != current.Revision)
        {
            revision = current.Revision;
            manual = false;
            Fill("");
        }
        if (!current.HasProject || !current.HasWorkarea)
        {
            explanation.Text = "可手动选择分线成果，或切换至已登记工区。";
            return;
        }
        if (manual && File.Exists(InputPath)) return;
        manual = false;
        Fill("");
        explanation.Text = "正在查找当前工区的处理用 CSV…";
        using var pending = new CancellationTokenSource();
        lookup = pending;
        try
        {
            string found = await search(current, pending.Token);
            if (pending.IsCancellationRequested || context().Revision != current.Revision) return;
            Fill(found);
            explanation.Text = found.Length > 0
                ? "已识别当前工区的处理用 CSV。"
                : "当前工区尚无处理用 CSV。可从分线与处理生成，或手动选择已有成果。";
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!pending.IsCancellationRequested)
                explanation.Text = "查找工区处理用 CSV 失败：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(lookup, pending)) lookup = null;
        }
    }

    internal void Deactivate()
    {
        active = false;
        CancelLookup();
    }

    private void CancelLookup() => lookup?.Cancel();

    private void Fill(string path)
    {
        filling = true;
        try { input.Text = path; }
        finally { filling = false; }
        UpdateButton();
    }

    private void Browse()
    {
        var picker = NativeOwnedUi.OpenFile("选择分线后的 dTgz 或 dT 成果", "航磁测点 CSV|*.csv;*.csv.gz");
        NativeOwnedUi.SetInitialDirectory(picker, initialDirectory(InputPath));
        if (NativeOwnedUi.ShowFile(this, picker)) input.Text = picker.FileName;
    }

    private void UpdateButton() => generate.IsEnabled = OasisSurveyInput.IsSurveyFile(InputPath) && File.Exists(InputPath);

    private static string? DropPath(Wpf.DragEventArgs e) =>
        e.Data.GetData(Wpf.DataFormats.FileDrop) is string[] { Length: 1 } paths && OasisSurveyInput.IsSurveyFile(paths[0])
            && File.Exists(paths[0]) ? paths[0] : null;
}
