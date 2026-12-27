using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private const string Attachments = "随附资料";

    private void AttachmentActions(FlowLayoutPanel bar)
    {
        var options = ReportAttachment.Tables.Select(kind =>
            (kind, (Action)(() => Run(() => AddAttachmentTable(kind))))).ToArray();
        bar.Controls.Add(UiComponents.ActionMenu("添加附表 ▾", options));
        bar.Controls.Add(UiComponents.Button("选用文件…", (_, _) => Run(AddAttachmentFiles)));
    }

    private Task AddAttachmentTable(string kind)
    {
        var data = Read();
        var item = ReportAttachment.Table(kind);
        CheckNewAttachment(data, item);
        data.Attachments.Add(item);
        Adopt(data, "已选用 " + item.Name + "。每次装配时按当前采用明细生成。", Attachments);
        return Task.CompletedTask;
    }

    private static void CheckNewAttachment(BasicReportData data, ReportAttachment item)
    {
        if (data.Attachments.Any(a => a.Name.Normalize().Equals(item.Name.Normalize(), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("已列入同名附件。请先移除旧项，或为不同资料另存不同文件名。" + item.Name);
    }

    private async Task AddAttachmentFiles()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "选择约定随报告提供的独立文件",
            Filter = "随附文件|*.pdf;*.csv;*.png;*.jpg;*.jpeg",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string[] paths = dialog.FileNames;
        var data = Read();
        var selected = await Background("正在检查文件类型及附件指纹…", () =>
        {
            foreach (string file in paths)
            {
                var item = ReportAttachment.SelectFile(file);
                CheckNewAttachment(data, item);
                data.Attachments.Add(item);
            }
            return data;
        });
        if (!Confirm("附件会原样进入装配批次及独立包。仅选择可以交给报告接收方的文件，个人信息和文件内的链接请另行核实。\n\n" +
            string.Join("\n", paths) + "\n\n列入这批随附资料吗？")) return;
        Adopt(selected, "已选用随附文件。若来源改变，请移除旧项并重新选用。", Attachments);
    }
}
