using System.Diagnostics;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private void BuildManualsTab()
    {
        var page = new TabPage { AutoScroll = true, Padding = UiTheme.PagePadding };
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, MaximumSize = new Size(760, 0), Margin = Padding.Empty
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.Controls.Add(UiComponents.PageHeader("说明书"), 0, 0);
        var guide = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
        guide.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        guide.Controls.Add(UiComponents.HelpLabel("航磁地面基站 · 精简版　｜　作业流程、时间设置、数据下载与故障排查"), 0, 0);
        var open = UiComponents.Button("打开互动指南", (_, _) => RunUi("打开 GSM-19T 说明书", () =>
        {
            string path = PrepareGsmManual(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MagOps", "Manuals"));
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }));
        open.Name = "openGsmManual";
        guide.Controls.Add(open, 0, 1);
        guide.Controls.Add(UiComponents.HelpLabel("在默认浏览器中离线阅读。勾选进度保存在当前浏览器中。"), 0, 2);
        var section = UiComponents.WorkspaceSection("GSM-19T V7 外业操作互动指南", guide);
        section.Margin = new Padding(0, 8, 0, 0);
        content.Controls.Add(section, 0, 1);
        page.Controls.Add(content);
        RegisterFeaturePage(FeatureIds.Manuals, page);
    }

    private static string PrepareGsmManual(string directory)
    {
        const string file = "GSM-19T-V7.html";
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("MagOps.Manuals." + file)
            ?? throw new FileNotFoundException("未找到内置 GSM-19T V7 说明书。");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        byte[] html = buffer.ToArray();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, file);
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(html)) return path;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, html);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
        return path;
    }
}
