using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private ReportTrialRecord SelectedTrial(BasicReportData data)
    {
        int index = _tables[Trials].CurrentRow?.Index ?? -1;
        if (index < 0 || index >= data.Trials.Count) throw new InvalidDataException("请先选择一项独立静态试验。");
        return data.Trials[index];
    }

    private async Task ReviewTrial(bool withdraw)
    {
        var d = Read();
        var trial = SelectedTrial(d);
        if (withdraw)
        {
            if (!Confirm("撤回“" + trial.Name + "”的核定，仍保留统计结果和人工评价吗？")) return;
            trial.Withdraw();
        }
        else
        {
            string method = trial.Kind == "GPS" ? "重复性不能替代对控制点的绝对精度检查。" :
                "请核对原始磁通道、等效间隔、连续窗口、试验条件和差分分母。";
            if (!Confirm(trial.Description() + "\n\n" + trial.Path + "\n" + method + "\n已复核适用条件，准备重新计算本次试验后核定吗？")) return;
            string? reason = Ask("本项试验的采用依据及适用条件", trial.Basis);
            if (reason == null) return;
            await Background("正在按指定时段重算并核实记录…", () => { trial.Review(reason); return true; });
        }
        Adopt(d, withdraw ? "已撤回静态试验核定。" : "已核定试验结果。请在质量评价中填写结论，在图件中核对对应曲线。", Trials);
    }

    private Task RemoveTrial()
    {
        var d = Read();
        var trial = SelectedTrial(d);
        if (Confirm($"移除“{trial.Name}”的试验记录及关联自动图吗？原文件和人工评价均保留。"))
        {
            trial.Remove(d);
            Adopt(d, "已移除本次试验引用，请核对评价和图件。", Trials);
        }
        return Task.CompletedTask;
    }
}
