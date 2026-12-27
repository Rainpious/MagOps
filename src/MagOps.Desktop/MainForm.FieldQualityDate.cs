using MagOps.Infrastructure.Services;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private readonly CheckBox _fieldQcForDay = new()
    {
        Name = "field.qualityDay", Text = "仅看所选作业日", Enabled = false, AutoSize = true,
        Anchor = AnchorStyles.Left, AccessibleName = "仅看所选作业日的测点质量记录"
    };

    private Control FieldQualityTitle()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        bar.Controls.Add(UiComponents.SectionLabel("", "质量记录（UTC）"));
        bar.Controls.Add(_fieldQcForDay);
        _toolTip.SetToolTip(_fieldQcForDay, "按项目时区选取原观测，时间范围保留 UTC。取消勾选可见全量结果和无法定位到测点的文件提示。");
        _fieldQcForDay.CheckedChanged += (_, _) => ShowFieldQuality(_fieldOperationsDate.Value.Date);
        return bar;
    }

    private void ShowFieldQuality(DateTime? date)
    {
        var analysis = _fieldMagDataAnalysis;
        bool canSelect = analysis != null && date.HasValue;
        _fieldQcForDay.Enabled = canSelect;
        if (!canSelect && _fieldQcForDay.Checked) _fieldQcForDay.Checked = false;
        bool selected = canSelect && _fieldQcForDay.Checked;
        _fieldQcForDay.Text = selected ? $"仅看 {date:yyyy-MM-dd}" : "仅看所选作业日";
        if (analysis is null)
        {
            _fieldDataQcGrid.DataSource = null;
            GridFactory.SetEmptyText(_fieldDataQcGrid, "暂无 QC 结果。\r\n质量规则只标记风险，不自动删除原始记录。");
            return;
        }

        // Project-day selection only limits the displayed point diagnostics.
        // UTC validity, session boundaries and the complete source stay untouched.
        var issues = selected
            ? FieldMagDataService.SliceByProjectDate(analysis, date!.Value).QualityIssues
            : analysis.QualityIssues;
        GridFactory.SetEmptyText(_fieldDataQcGrid, selected
            ? $"{date:yyyy-MM-dd} 无可定位的测点告警。\r\n取消勾选可查看全量记录及文件提示。"
            : "未见质量提示。请结合原始资料核对。");
        _fieldDataQcGrid.DataSource = null;
        _fieldDataQcGrid.DataSource = issues
            .Select(row => new FieldDataQcGridRow(row.Severity, row.Code, row.Scope, row.TimeRangeUtc, row.Message))
            .ToList();
        GridHeaders.Apply(_fieldDataQcGrid, new Dictionary<string, string>
        {
            [nameof(FieldDataQcGridRow.Severity)] = "级别",
            [nameof(FieldDataQcGridRow.Code)] = "代码",
            [nameof(FieldDataQcGridRow.Scope)] = "范围",
            [nameof(FieldDataQcGridRow.UtcRange)] = "UTC 范围",
            [nameof(FieldDataQcGridRow.Message)] = "说明"
        });
        UiLayout.ApplyFillWeights(_fieldDataQcGrid, new Dictionary<string, float>
        {
            [nameof(FieldDataQcGridRow.Severity)] = 65,
            [nameof(FieldDataQcGridRow.Code)] = 110,
            [nameof(FieldDataQcGridRow.Scope)] = 85,
            [nameof(FieldDataQcGridRow.UtcRange)] = 150,
            [nameof(FieldDataQcGridRow.Message)] = 300
        }, minimumWidth: 55);
    }
}
