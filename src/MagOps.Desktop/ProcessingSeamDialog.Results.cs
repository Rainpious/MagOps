using System.Globalization;
using MagOps.Core.Processing;
using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

internal sealed partial class ProcessingSeamDialog
{
    private static string Number(double? value, string format = "0.###") =>
        value?.ToString(format, CultureInfo.InvariantCulture) ?? "—";
    private static string Nt(double? value) => Number(value,"0.#####");

    private void AddColumns()
    {
        (string Title, int Width)[] columns =
        [
            ("窗宽 m",68), ("沿线 m",105), ("对照差 nT",102), ("当前差 nT",102), ("绝对差变化 nT",116),
            ("高差 m",79), ("点数 1 / 2",80), ("累计保护 1 / 2",98), ("累计留出 1 / 2",98),
            ("原数据行 1",146), ("原数据行 2",146), ("外推 1 m",86), ("外推 2 m",86), ("箱数 1 / 2",80),
            ("记录号 1",137), ("记录号 2",137), ("沿线范围 1 m",183), ("沿线范围 2 m",183)
        ];
        foreach (var (text,width) in columns)
        {
            var column = new DataGridViewTextBoxColumn { Name = text, HeaderText = text,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.NotSortable };
            table.Columns.Add(column);
            column.Width = Math.Max(TextRenderer.MeasureText(text,UiTheme.BodyBoldFont).Width + LogicalToDeviceUnits(22),
                LogicalToDeviceUnits(width));
        }
        table.RowTemplate.Height = Math.Max(table.Font.Height + 9, LogicalToDeviceUnits(26));
        table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;
        table.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
    }

    private void ShowValue(object? sender, DataGridViewCellValueEventArgs e)
    {
        if ((uint)e.RowIndex >= shown.Count) return;
        var row = shown[e.RowIndex];
        var a = row.First;
        var b = row.Second;
        string Range(SeamSupport r) => $"{Number(r.MinAlongM)} – {Number(r.MaxAlongM)}";
        e.Value = e.ColumnIndex switch
        {
            0 => row.WindowM?.ToString() ?? "10",
            1 => Number(row.AlongM), 2 => Nt(row.BeforeNt), 3 => Nt(row.AfterNt),
            4 => row.BeforeNt is double p && row.AfterNt is double q ? Nt(Math.Abs(q)-Math.Abs(p)) : "—",
            5 => Number(row.HeightDifferenceM), 6 => $"{a.Count} / {b.Count}",
            7 => $"{a.Protected} / {b.Protected}", 8 => $"{a.Holdout} / {b.Holdout}",
            9 => a.SourceRows, 10 => b.SourceRows, 11 => Number(a.ExtrapolationM), 12 => Number(b.ExtrapolationM),
            13 => $"{a.Bins} / {b.Bins}", 14 => a.RecordIds, 15 => b.RecordIds,
            16 => Range(a), 17 => Range(b), _ => null
        };
    }

    private void FilterResults()
    {
        shown = [];
        table.RowCount = 0;
        if (result == null) return;
        shown = increases.Checked ? result.Details.Where(d => d.BeforeNt is double p && d.AfterNt is double q &&
            Math.Abs(q) > Math.Abs(p) + 1e-8).ToArray() : result.Details;
        table.RowCount = shown.Count;
        table.ClearSelection();
    }

    private string DescribeSource()
    {
        if (review is not { } data) return "";
        var lines = new List<string>();
        string Leg(string name, ProcessingSeamSegment s) =>
            $"{name}  #{s.SegmentId}  {s.Line}    {s.Day ?? "测日未知"}    {s.Flight ?? "架次未知"}    {s.Device ?? "设备未知"}"
            + $"    航迹 {Number(s.Azimuth)}°    原数据行 {s.FirstRow}–{s.LastRow}    可比 {s.Valid:N0}    累计保护 {s.Protected:N0}    累计留出 {s.Holdout:N0}";
        if (first.SelectedItem is LineItem a) lines.Add(Leg("第一段",a.Leg));
        if (second.SelectedItem is LineItem b) lines.Add(Leg("第二段",b.Leg));
        lines.Add($"{data.Projection}    当前 {data.CurrentChannel}    对照 {data.BaselineChannel ?? "无"}    行号自表头后第 1 行起。");
        if (other is { } separate && basis.SelectedItem is SeamReference { Pair: { } pair })
        {
            lines.Add($"第一表 {Path.GetFileName(session.Source.Csv)}   {data.CrossField}    第二表 {Path.GetFileName(pair.File)}   {separate.CrossField}");
            lines.Add("两个原始总场均未扣日变和主场。行号和段号在每张表内独立编号，跨表不比较高程。");
            lines.Add($"第二表 SHA-256    {separate.SourceHash}");
            lines.Add($"第二表批次    {pair.Entry.Created:yyyy-MM-dd HH:mm:ss}    {separate.CurrentKey}");
        }
        else
        {
            lines.AddRange(data.Warnings);
            if (data.Segments.Any(s => s.Holdout > 0 || s.Protected > 0))
                lines.Add("累计标记包含前序步骤。核对本步是否改值请查 StepFlags 和本步改正量。");
        }
        lines.Add($"原表 SHA-256    {data.SourceHash}");
        lines.Add($"当前批次    {current.Created:yyyy-MM-dd HH:mm:ss}    {data.CurrentKey}");
        if (basis.SelectedItem is SeamReference { Run: { } reference })
            lines.Add($"对照批次    {reference.Created:yyyy-MM-dd HH:mm:ss}    {data.BaselineKey}");
        return string.Join(Environment.NewLine,lines);
    }

    private void Present()
    {
        var data = review!;
        var values = result!;
        bool windows = values.Mode == SeamMode.Continuation;
        string unit = windows ? "窗" : "箱";
        status.Text = $"可比 {values.Comparable:N0} / {values.Details.Count:N0} {unit}    横距 {Number(values.CrossSpacingM)} m"
            + (data.HasBaseline
                ? $"    绝对差中位 {Nt(values.MedianAbsBeforeNt)} → {Nt(values.MedianAbsAfterNt)} nT    增大 {values.Increased:N0} {unit}"
                : $"    绝对差中位 {Nt(values.MedianAbsAfterNt)} nT    {(Cross ? "原始总场跨表差" : "未选对照")}");
        string summary = windows ? "端部拟合" : "10 m 箱内中位数之差，沿线列为箱起点";
        summary += $"    方位 {Number(values.Azimuth)}°    有符号差中位    "
            + (data.HasBaseline ? $"对照 {Nt(values.BeforeNt)} nT    " : "") + $"当前 {Nt(values.AfterNt)} nT";
        if (windows)
        {
            string gap = values.GapM switch
            {
                > 0 => $"原始间隙 {Number(values.GapM)} m",
                < 0 => $"原始重叠 {Number(-values.GapM)} m",
                _ => "原始投影相接"
            };
            summary += Environment.NewLine + $"{gap}    端箱间距 {Number(values.BinGapM)} m（负值重叠）    拟合参考点 X {Number(values.JoinX)}  Y {Number(values.JoinY)} m";
        }
        memo.Text = string.Join(Environment.NewLine, new[] { summary }.Concat(values.Warnings).Append(DescribeSource()));
        table.Columns[0].HeaderText = windows ? "窗宽 m" : "箱宽 m";
        table.Columns[2].Visible = table.Columns[4].Visible = data.HasBaseline;
        table.Columns[5].Visible = other == null;
        table.Columns[11].Visible = table.Columns[12].Visible = table.Columns[13].Visible = windows;
        increases.Enabled = data.HasBaseline && values.Increased > 0;
        FilterResults();
    }
}
