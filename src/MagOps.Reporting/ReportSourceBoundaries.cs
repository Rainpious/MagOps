using System.Globalization;
using MagOps.Infrastructure.Services;

namespace MagOps.Reporting;

/// <summary>
/// Additional breaks in a historical CSV without a production trace. Only row
/// boundaries are passed to formal statistics. These are not verified source IDs.
/// </summary>
internal sealed class ReportSourceBoundaries
{
    private readonly int legColumn, recordColumn;
    private readonly HashSet<long> starts = [];
    private readonly HashSet<int> seen = [];
    private (string Task, string Pass, string Leg)? previous;
    private int lastRecord, legChanges, skips, reversals;

    private ReportSourceBoundaries(int leg, int record) => (legColumn, recordColumn) = (leg, record);

    public static ReportSourceBoundaries? From(FormalSurveyColumns columns)
    {
        int leg = columns.IndexOf("SourceLeg"), record = columns.IndexOf("Record");
        return leg >= 0 && record >= 0 ? new(leg, record) : null;
    }

    public void Read(string[] row, long csvRow, string task, string pass)
    {
        string leg = row[legColumn].Trim();
        if (leg.Length == 0)
            throw new InvalidDataException($"CSV 第 {csvRow} 行 SourceLeg 为空。请核对 SourceLeg 与 Record 后重试。");
        if (!int.TryParse(row[recordColumn].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int record))
            throw new InvalidDataException($"CSV 第 {csvRow} 行 Record 须为 0 至 {int.MaxValue} 的整数。请核对源记录号。");

        bool samePass = previous is { } p && p.Task == task && p.Pass == pass;
        bool sameLeg = samePass && previous!.Value.Leg == leg;
        if (!sameLeg) seen.Clear();
        if (!seen.Add(record))
            throw new InvalidDataException($"CSV 第 {csvRow} 行 Record 在连续的同一任务、Pass 及 SourceLeg 内重复。请核对源记录号。");

        if (samePass && (!sameLeg || record - lastRecord != 1))
        {
            starts.Add(csvRow);
            if (!sameLeg) legChanges++;
            else if (record < lastRecord) reversals++;
            else skips++;
        }
        previous = (task, pass, leg);
        lastRecord = record;
    }

    public bool StartsAt(long csvRow) => starts.Contains(csvRow);

    public void Describe(int mappedPoints, int applied, List<ReportFact> facts, List<string> warnings)
    {
        void Count(string id, int value, string method) => facts.Add(new(id,
            value.ToString(CultureInfo.InvariantCulture), "处", "REFERENCE_ONLY", "production-csv", method));
        Count("source_leg_changes", legChanges, "CSV 相邻同任务、同 Pass 的 SourceLeg 变化次数，未经生产追溯核定");
        Count("source_record_skips", skips, "CSV 相邻同任务、同 Pass、同 SourceLeg 的 Record 正向跳号次数，每个断口计一处");
        Count("source_record_reversals", reversals, "CSV 相邻同任务、同 Pass、同 SourceLeg 的 Record 逆序次数，保留原行序");
        Count("source_boundary_breaks", applied, mappedPoints == 0
            ? "没有点进入正式母线统计，未应用来源边界"
            : "正式母线内仅因 SourceLeg 或 Record 额外断开的相邻点，不重复计入已有时空和方向断口");
        warnings.Add($"未核定逐点来源。CSV 相邻同任务、同 Pass 中 SourceLeg 变化 {legChanges} 处，同段 Record 正向跳号 {skips} 处、逆序 {reversals} 处。"
            + (mappedPoints == 0 ? "尚无正式母线点，未应用这些边界。" : $"仅据此对正式母线保守断段，额外断开 {applied} 处，未更改原行序。")
            + "任务/Pass 附表和概览轨迹仍按原 CSV 时间断续统计，长度可能与正式母线不同。");
    }
}
