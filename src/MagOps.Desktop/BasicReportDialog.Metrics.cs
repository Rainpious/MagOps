using MagOps.Reporting;

namespace MagOps.Desktop;

internal sealed partial class BasicReportDialog
{
    private async Task ImportQuality()
    {
        var d = Read();
        using var dialog = new OpenFileDialog
        {
            Title = "选用 MagOps 独立质量验算结果",
            Filter = "质量验算结果|质量验算结果.json|JSON 文件|*.json",
            Multiselect = true
        };
        if (File.Exists(_input.QualityCheckResultPath)) dialog.FileName = _input.QualityCheckResultPath;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string? block = Ask("填写区块名，单区可留空", "");
        if (block == null) return;
        string[] paths = dialog.FileNames;
        var summary = await Background("正在核对验算结果、参考设计和原始资料…",
            () => BasicReportAdoption.FromQualityResults(d, paths, block));
        if (Confirm(summary + "\n\n仅有效指标登记为待核定，其他指标及正文保留。确认引用吗？"))
            Adopt(d, "已载入独立验算结果。请复核逐线记录，并在统计批次中核定各指标。", Metrics);
    }

    private void RefreshMetrics()
    {
        if (!_tables.TryGetValue(Metrics, out var grid)) return;
        try
        {
            var current = Read();
            for (int i = 0; i < current.Metrics.Count; i++)
                grid["Status", i].Value = current.Metrics[i].State(current);
        }
        catch (InvalidDataException error) { Status(error.Message); }
    }

    private async Task ReviewMetric(bool withdraw)
    {
        var data = Read();
        int index = _tables[Metrics].CurrentRow?.Index ?? -1;
        if (index < 0 || index >= data.Metrics.Count) throw new InvalidDataException("请先选中需要核定的指标。");
        var record = data.Metrics[index];
        if (withdraw)
        {
            if (!Confirm($"将{record.Subject}恢复为计算参考吗？逐线记录继续保留。")) return;
            record.Withdraw(data);
        }
        else
        {
            bool modified = record.Changed(data);
            bool diff = data.Metrics.Any(m => record.InputHash.Length > 0 && m.Block == record.Block &&
                m.InputHash.Length > 0 && !record.InputHash.Equals(m.InputHash, StringComparison.OrdinalIgnoreCase));
            string text = $"{record.Subject}　导入范围 {record.Scope}\n{record.Method}\n来源文件　{record.Path}\n" +
                (modified ? "逐线值或范围已不同于导入时的数据，请在核定依据中说明修订。\n" : "") +
                (diff ? "本区块各指标的原始输入指纹不完全相同，请逐项核对线号、测量批次与范围。\n" : "") +
                "已核对原始数据、测线范围、通道、统计方法及单位，准备采用当前这一列的值吗？";
            if (!Confirm(text)) return;
            string? basis = Ask("填写本次资料复核与采用依据", modified ? "" : record.Basis);
            if (basis == null) return;
            await Background("正在校验指标来源…", () => { record.Confirm(data, basis); return true; });
        }
        Adopt(data, withdraw ? "已撤回这项核定。" : "已记录采用依据。只对当前版本和逐线数值有效。", Metrics);
        _tables[Metrics].CurrentCell = _tables[Metrics][0, index];
    }

    private Task RemoveMetric()
    {
        var data = Read();
        int index = _tables[Metrics].CurrentRow?.Index ?? -1;
        if (index < 0 || index >= data.Metrics.Count) throw new InvalidDataException("请先选中需要移除的指标。");
        var record = data.Metrics[index];
        if (Confirm($"撤下{record.Subject}的统计批次、复核记录和该列各线数值吗？其他指标、线号及原始文件保留。"))
        {
            record.Remove(data);
            Adopt(data, "已撤下该指标及对应数值，线号保留。", Metrics);
        }
        return Task.CompletedTask;
    }
}
