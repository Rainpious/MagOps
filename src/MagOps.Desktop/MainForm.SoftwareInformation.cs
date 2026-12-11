using System.Diagnostics;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private void BuildSoftwareInformationTab()
    {
        const string releases = "https://github.com/Rainpious/MagOps/releases";
        const string mail163 = "waverlyde@163.com";
        const string gmail = "rainpious@gmail.com";

        var page = new TabPage { AutoScroll = true, Padding = UiTheme.PagePadding };
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, MaximumSize = new Size(760, 0), Margin = Padding.Empty
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.Controls.Add(UiComponents.PageHeader("软件信息"), 0, 0);

        var releaseContent = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Margin = Padding.Empty
        };
        releaseContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        releaseContent.Controls.Add(Link(releases, releases, "GitHub 发布页"), 0, 0);
        var accessHint = UiComponents.HelpLabel(
            "国内访问 GitHub 通常需要网络代理。\r\n" +
            "也可以把发布链接发给豆包、WorkBuddy 等助手，请其协助下载发行包。");
        releaseContent.Controls.Add(accessHint, 0, 1);
        var release = UiComponents.WorkspaceSection("公开发布入口", releaseContent);
        UiComponents.WrapDialogText(releaseContent, accessHint);
        release.Margin = new Padding(0, 8, 0, 0);
        content.Controls.Add(release, 0, 1);

        var feedback = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Margin = Padding.Empty
        };
        feedback.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        feedback.Controls.Add(UiComponents.HelpLabel("欢迎通过以下邮箱联系我，反馈使用问题或提出改进建议。"), 0, 0);
        feedback.Controls.Add(Link(mail163, "mailto:" + mail163, "163 邮箱"), 0, 1);
        feedback.Controls.Add(Link(gmail, "mailto:" + gmail, "Gmail"), 0, 2);
        var contact = UiComponents.WorkspaceSection("联系与反馈", feedback);
        contact.Margin = new Padding(0, 12, 0, 0);
        content.Controls.Add(contact, 0, 2);
        page.Controls.Add(content);
        RegisterFeaturePage(FeatureIds.SoftwareInformation, page);

        LinkLabel Link(string text, string address, string label)
        {
            var link = new LinkLabel
            {
                Text = text, AccessibleName = label + " " + text, AutoSize = true, TabStop = true,
                LinkColor = SystemInformation.HighContrast ? SystemColors.HotTrack : UiTheme.Accent,
                Margin = new Padding(4, 4, 4, 8)
            };
            link.Links.Clear();
            link.Links.Add(0, text.Length, new Uri(address));
            link.LinkClicked += (_, args) =>
            {
                if (args.Link?.LinkData is Uri uri)
                    RunUi(label, () => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }));
            };
            return link;
        }
    }
}
