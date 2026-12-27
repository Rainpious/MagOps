using System.Globalization;
using System.Text;
using MagOps.Core.Processing;
using Microsoft.VisualBasic.FileIO;

namespace MagOps.Infrastructure.Services;

/// <summary>Identifiers are local to the verified source. SourceRow excludes the header.
/// A missing correction means no comparable pair. Zero means verified unchanged.</summary>
public readonly record struct ProcessingScopeRow(int RecordId, long SourceRow, int SegmentId, string Line,
    CleaningFlags ProcessingFlags, CleaningFlags StepFlags, bool Masked, bool Protected,
    double? BeforeNt, double? AfterNt, double? CorrectionNt)
{
    public bool Held => ProcessingFlags.HasFlag(CleaningFlags.Holdout);
    public bool StepHeld => StepFlags.HasFlag(CleaningFlags.Holdout);
    public bool HistoryOnly => Held && !StepHeld;
    public bool HistoryChanged => HistoryOnly && Changed;
    public bool Changed => CorrectionNt is double delta && delta != 0;
    public bool HeldEstimated => StepFlags.HasFlag(CleaningFlags.Holdout | CleaningFlags.Estimated);
    public bool StepMasked => StepFlags.HasFlag(CleaningFlags.Masked);
}

public readonly record struct ProcessingScopeCounts(int Total, int Held, int StepHeld, int HistoryOnly,
    int HistoryChanged, int Protected, int ProtectedChanged, int Changed, int Masked, int StepMasked,
    int HeldEstimated, int StepHeldChanged)
{
    internal ProcessingScopeCounts Add(in ProcessingScopeRow row) => new(Total + 1,
        Held + (row.Held ? 1 : 0), StepHeld + (row.StepHeld ? 1 : 0), HistoryOnly + (row.HistoryOnly ? 1 : 0),
        HistoryChanged + (row.HistoryChanged ? 1 : 0), Protected + (row.Protected ? 1 : 0),
        ProtectedChanged + (row.Protected && row.Changed ? 1 : 0), Changed + (row.Changed ? 1 : 0),
        Masked + (row.Masked ? 1 : 0), StepMasked + (row.StepMasked ? 1 : 0),
        HeldEstimated + (row.HeldEstimated ? 1 : 0), StepHeldChanged + (row.StepHeld && row.Changed ? 1 : 0));

    internal ProcessingScopeCounts Merge(ProcessingScopeCounts v) => new(Total + v.Total,
        Held + v.Held, StepHeld + v.StepHeld, HistoryOnly + v.HistoryOnly, HistoryChanged + v.HistoryChanged,
        Protected + v.Protected, ProtectedChanged + v.ProtectedChanged, Changed + v.Changed, Masked + v.Masked,
        StepMasked + v.StepMasked, HeldEstimated + v.HeldEstimated, StepHeldChanged + v.StepHeldChanged);
}

public sealed record ProcessingScopeSegment(int SegmentId, string Line, int FirstRecord, int LastRecord,
    long FirstRow, long LastRow, ProcessingScopeCounts Counts);
public sealed record ProcessingScopeLine(string Line, int SegmentCount, ProcessingScopeCounts Counts);

/// <summary>An immutable snapshot of one archived point stage. StepFlags come from that stage's
/// own audit suffix. Historical flags do not imply a holdout was set in this step.</summary>
public sealed record ProcessingScopeReview(string SourceHash, string ProjectionKey, string StepId, string StepKey,
    string Tool, string Channel, string? ParentStepId, string? ParentChannel, bool Comparable,
    ProcessingScopeCounts Totals, IReadOnlyList<ProcessingScopeSegment> Segments,
    IReadOnlyList<ProcessingScopeLine> Lines, IReadOnlyList<ProcessingScopeRow> Rows, IReadOnlyList<string> Warnings)
{
    public ProcessingTripletSeries? Triplets { get; init; }
}

public sealed partial class ProcessingSession
{
    public ProcessingScopeReview OpenScopeReview(ProcessingRun run, string stepId, CancellationToken token = default) =>
        ReadScopeReview(run,stepId,false,token);

    private ProcessingScopeReview ReadScopeReview(ProcessingRun run, string stepId, bool replay, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(run);
        if (string.IsNullOrWhiteSpace(stepId) || !run.Artifacts.TryGetValue(stepId, out var candidate) ||
            candidate.IsGrid || candidate.ReviewOnly || candidate.Unit != "nT")
            throw new InvalidDataException("作用范围复核仅支持已执行的测点步骤，不支持网格或网格回采。");
        var input = rows;
        var source = Source;
        var version = SeamVersion(run, stepId, token);
        var stage = version.Artifact;
        var parent = stage.SourceId is { } id ? SeamVersion(run, id, token) : null;
        if (parent != null && (parent.Manifest != version.Manifest || parent.Artifact.Key != stage.ParentKey ||
            parent.Header.Field != version.Header.Field))
            throw new InvalidDataException("本步和上游输入不属于同一已核验批次。");

        // Direct microlevelling changes the stage of a magnetic anomaly. IGRF subtraction
        // changes the quantity itself and must not be counted as a point correction.
        bool comparable = parent != null && stage.Tool != "igrf" &&
            (parent.Header.Quantity == version.Header.Quantity || stage.Tool == "microlevel" &&
                parent.Header.Quantity == "调平前异常" && version.Header.Quantity == "已调平异常");
        var current = ReadFrame(stage, token);
        var previous = parent == null ? null : ReadFrame(parent.Artifact, token);
        if (input.Length != current.Points.Length || previous != null && previous.Points.Length != input.Length)
            throw new InvalidDataException("测点数量与源表不一致。");

        using var reader = new TextFieldParser(stage.CsvPath!, Encoding.UTF8, true) { TrimWhiteSpace = false };
        reader.SetDelimiters(",");
        var header = reader.ReadFields() ?? throw new InvalidDataException("缺少测点审计表头。");
        int start = source.Columns.Length;
        if (header.Length <= start || header[start] != "MagOpsAuditVersion" ||
            !header.AsSpan(0, start).SequenceEqual(source.Columns))
            throw new InvalidDataException("测点审计表的原始列或版本字段与输入不符。");
        // Source columns may themselves be named StepFlags or RecordId. Only fields
        // after the verified audit marker belong to this version.
        int Column(string label)
        {
            int index = Array.IndexOf(header, label, start + 1);
            if (index < 0 || Array.LastIndexOf(header, label) != index)
                throw new InvalidDataException($"测点审计字段 {label} 缺失或重复。");
            return index;
        }
        int record = Column("RecordId"), number = Column("SourceRow"), segment = Column("SegmentId");
        int masked = Column("MagneticMasked"), guarded = Column("Protected");
        int history = Column("ProcessingFlags"), flags = Column("StepFlags");
        int change = Column(SignedChannel(stage.Tool)), field = Column("Working_" + stage.Channel);

        var points = new ProcessingScopeRow[input.Length];
        var segments = new List<ProcessingScopeSegment>();
        var lines = new Dictionary<string, ProcessingScopeLine>(StringComparer.OrdinalIgnoreCase);
        ProcessingScopeCounts total = default, part = default;
        for (int i = 0; i < input.Length; i++)
        {
            if ((i & 255) == 0) token.ThrowIfCancellationRequested();
            var original = input[i];
            var p = current.Points[i];
            var q = previous == null ? p : previous.Points[i];
            var values = reader.ReadFields();
            if (values == null || values.Length != header.Length || values[start] != "1" ||
                !values.AsSpan(0, start).SequenceEqual(original.Values) ||
                !int.TryParse(values[record], out int rowId) || rowId != i + 1 ||
                !long.TryParse(values[number], out long sourceRow) || sourceRow != original.Number ||
                !int.TryParse(values[segment], out int leg) || leg != original.Point.Line ||
                values[masked] != (p.Masked ? "1" : "0") || values[guarded] != (p.Protected ? "1" : "0"))
                throw new InvalidDataException($"数据记录 {i + 1} 的原行、分段或掩膜与已核验版本不符。");
            if (!Enum.TryParse<CleaningFlags>(values[history], out var cumulative) ||
                !Enum.TryParse<CleaningFlags>(values[flags], out var step) ||
                cumulative != current.Flags[i] || (step & cumulative) != step ||
                previous != null && (previous.Flags[i] | step) != cumulative)
                throw new InvalidDataException($"数据记录 {rowId} 的本步和累计标记无法核实。");

            double delta = p.Field - q.Field;
            if (!Matches(values[field], p.Field) || !Matches(values[change], delta))
                throw new InvalidDataException($"数据记录 {rowId} 的磁场值或改正量与测点版本不符。");
            bool hasAfter = !p.Masked && double.IsFinite(p.Field);
            bool hasBefore = comparable && !q.Masked && double.IsFinite(q.Field);
            ref var row = ref points[i];
            row = new(rowId, sourceRow - 1, leg, p.LineName!, cumulative, step, p.Masked,
                p.Protected || cumulative.HasFlag(CleaningFlags.Protected), hasBefore ? q.Field : null,
                hasAfter ? p.Field : null, hasBefore && hasAfter && double.IsFinite(delta) ? delta : null);
            part = part.Add(row);
            if (i + 1 < input.Length && input[i + 1].Point.Line == leg) continue;
            var first = points[i + 1 - part.Total];
            segments.Add(new(leg, row.Line, first.RecordId, rowId, first.SourceRow, row.SourceRow, part));
            lines.TryGetValue(row.Line, out var old);
            lines[row.Line] = new(old?.Line ?? row.Line, (old?.SegmentCount ?? 0) + 1,
                old == null ? part : old.Counts.Merge(part));
            total = total.Merge(part);
            part = default;
        }
        if (!reader.EndOfData) throw new InvalidDataException("测点审计表含有多余记录。");
        token.ThrowIfCancellationRequested();
        ProcessingTripletSeries? support=null;
        if (replay)
        {
            if (previous==null || !comparable)throw new InvalidDataException("三线复核需要有效的同类上游测点。");
            var plan=Load<ProcessingRun>(Path.Combine(version.Directory,"run.json")).Plan;
            var recorded=plan.Steps.Single(s=>s.Id==stepId);
            support=VerifyTriplets(recorded,stage,previous,current,points,token);
        }
        if (!ReferenceEquals(opened, source) || !ReferenceEquals(rows, input))
            throw new InvalidDataException("已切换输入，请重新选择测点步骤。");
        CheckSource(token);
        VerifySeamVersion(version, token);
        if (parent != null) VerifySeamVersion(parent, token);

        var notes = new List<string>();
        if (!comparable) notes.Add("输入或物理量转换没有同类前值，不评价本步磁场改正。");
        if (total.HistoryOnly > 0)
            notes.Add($"历史留出中有 {total.HistoryOnly:N0} 点本步未设留出。" +
                (comparable ? $"其中 {total.HistoryChanged:N0} 点本步发生磁场变化。" : ""));
        if (total.HeldEstimated > 0)
            notes.Add("留出与 Estimated 可同时出现。该标记也用于验证候选，不能据此判定参加拟合。");
        if (stage.Tool == "heading" && (total.ProtectedChanged > 0 || total.StepHeldChanged > 0))
            notes.Add("已确认的方向组常量可作用于保护点和留出点。请另核方向拟合的实际支持。");
        if (total.Masked > 0 || total.StepMasked > 0)
            notes.Add("掩膜指当前磁场状态，本步屏蔽按 StepFlags 统计。改值只计前后均有效的测点。");
        return new(source.Sha256, stage.ProjectionKey, stepId, stage.Key, stage.Tool, stage.Channel,
            stage.SourceId, parent?.Artifact.Channel, comparable, total, segments.AsReadOnly(),
            Array.AsReadOnly(lines.Values.ToArray()), Array.AsReadOnly(points), notes.AsReadOnly()) { Triplets=support };

        static bool Matches(string text, double expected) => !double.IsFinite(expected) ? text.Length == 0 :
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value == expected;
    }
}
