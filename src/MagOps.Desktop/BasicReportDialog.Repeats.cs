using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private async Task ImportPairs()
    {
        var d = Read();
        using var dialog = new OpenFileDialog { Title = "选择已完成同位置配对的重复线明细（CSV）", Filter = "点对明细|*.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string file = dialog.FileName;
        var batch = await Background("正在逐对核对里程、采用标记与剔除理由…", () => new BasicRepeatBatch(file));
        batch.ApplyTo(d);
        if (!Confirm($"{Path.GetFileName(file)}\n{BasicRepeatReview.Summary(d)}\n\n" +
            "将替换重复线表，保留同名配对的公里数与设计线 ID。空白条数和总误差会填入试算值。" +
            "刷新自动对比图，保留手选图待核。请核实原测与复测已按同一位置和处理版本配对。\n\n引用为计算参考吗？")) return;
        await Background("正在绘制原测与重复测量对比图…", () =>
        {
            var folder = Path.Combine(_store.DirectoryPath, "引用记录", "点对_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(folder);
            bool combined = d.Plates.Any(p => p.Role == ReportPlate.Repeat && p.Block.Trim() == "全部重复线");
            int number = 0;
            foreach (var series in batch.Series)
            {
                if (combined || d.Plates.Any(p => p.Role == ReportPlate.Repeat && (p.Block == series.Name ||
                    p.Block == "" && batch.Series.Count == 1))) continue;
                string path = Path.Combine(folder, $"原测复测_{++number:D3}.png");
                File.WriteAllBytes(path, BasicRepeatDrawing.Render(series));
                var plate = new ReportPlate
                {
                    Role = ReportPlate.Repeat,
                    Path = path,
                    Block = series.Name,
                    Sha256 = ReportSnapshotBuilder.Hash(path),
                    Batch = Path.GetFileName(folder)
                };
                BasicReportAdoption.BindComputedPlate(d, plate);
                d.Plates.Add(plate);
            }
            return true;
        });
        Adopt(d, "已采用点对明细作为参考。请核对逐线公里数、工作量、通道和剔除依据，并逐张核图。", Repeats);
    }

    private async Task CheckPairs()
    {
        var d = Read();
        string summary = BasicRepeatReview.Summary(d);
        if (d.RepeatSelection is not { } selected)
        {
            MessageBox.Show(this, summary, "重复线汇总对照", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (selected.Confirmed(d))
        {
            if (!Confirm(summary + "\n\n已核定。是否撤销本批核定并恢复参考标记？")) return;
            selected.Withdraw(d);
            Adopt(d, "已撤回重复线精度核定，明细及当前采用值仍保留。", Repeats);
            return;
        }
        if (d["RepeatBasis"].Length == 0)
        {
            _navigation.SelectedItem = BasicFields.Quality;
            _text["RepeatBasis"].Focus();
            Status("请先填写实际处理通道、改正版本、配对及剔除依据，再核定点对试算。");
            return;
        }
        if (!Confirm(summary + "\n\n已确认本批点对的处理版本、参加范围、剔除理由和计算分母符合本项目要求，继续核定吗？")) return;
        string? reason = Ask("本次采用点对明细及计算口径的依据", selected.Basis);
        if (reason == null) return;
        await Background("正在复验来源、点对数和合算误差…", () => { selected.Review(d, reason); return true; });
        Adopt(d, "已核定该批点对。图件仍需在图件页单独核对。", Repeats);
    }

    private Task DetachPairs()
    {
        var d = Read();
        if (d.RepeatSelection is not { } batch) throw new InvalidDataException("当前未引用重复线点对明细。");
        if (Confirm("撤下点对明细来源、对应的自动图和未修改的试算总误差吗？保留逐行结果作为参考，原文件不变。"))
        {
            batch.Withdraw(d, true);
            Adopt(d, "已撤下点对引用。按其他口径采用时，请复核逐线记录、误差和统计依据。", Repeats);
        }
        return Task.CompletedTask;
    }
}
