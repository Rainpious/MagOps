using MagOps.Core.Processing;

namespace MagOps.Infrastructure.Services;

/// <summary>SegmentId is the original input leg number, not the designed survey-line group.
/// Records are one-based data indices. Rows count physical source lines after the header.</summary>
public sealed record ProcessingSeamSegment(int SegmentId, string Line, int FirstRecord, int LastRecord,
    long FirstRow, long LastRow, string? Day, string? Flight, string? Device, int Valid,
    int Protected, int Holdout, double? Azimuth);

/// <summary>Bound to the verified point artifacts and the source opened by the session.
/// Without a baseline, only AfterNt represents a value, and Increased is not applicable.</summary>
public sealed partial class ProcessingSeamReview
{
    private readonly SeamSample[] samples;
    private readonly Action<CancellationToken> verify;
    public IReadOnlyList<ProcessingSeamSegment> Segments { get; }
    public string SourceHash { get; }
    public string Projection { get; }
    public string ProjectionKey { get; }
    public string CurrentStepId { get; }
    public string? BaselineStepId { get; }
    public string CurrentKey { get; }
    public string? BaselineKey { get; }
    public string CurrentChannel { get; }
    public string? BaselineChannel { get; }
    public bool HasBaseline => BaselineStepId != null;
    public bool HasHeight { get; }
    public IReadOnlyList<string> Warnings { get; }

    internal ProcessingSeamReview(ProcessingSource source, ProcessingArtifact current, ProcessingArtifact? baseline,
        List<ProcessingSeamSegment> segments, SeamSample[] samples, bool height, List<string> warnings,
        Action<CancellationToken> verify)
    {
        SourceHash = source.Sha256;
        Projection = source.Projection.ShortLabel;
        ProjectionKey = current.ProjectionKey;
        CurrentStepId = current.StepId;
        BaselineStepId = baseline?.StepId;
        CurrentKey = current.Key;
        BaselineKey = baseline?.Key;
        CurrentChannel = current.Channel;
        BaselineChannel = baseline?.Channel;
        Segments = segments.AsReadOnly();
        HasHeight = height;
        Warnings = warnings.AsReadOnly();
        this.samples = samples;
        this.verify = verify;
    }

    public SeamResult Evaluate(int firstSegmentId, int secondSegmentId, SeamMode mode, double azimuth,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (firstSegmentId == secondSegmentId) throw new InvalidDataException("请选取两个不同的原始测段。");
        ProcessingSeamSegment Segment(int id) => id > 0 && id <= Segments.Count && Segments[id - 1].SegmentId == id
            ? Segments[id - 1] : throw new InvalidDataException("所选原始测段不属于当前版本。");
        var first = Segment(firstSegmentId);
        var second = Segment(secondSegmentId);
        bool differentDevices = first.Device != second.Device;
        SeamLeg Leg(ProcessingSeamSegment segment)
        {
            int start = segment.FirstRecord - 1;
            var slice = new ArraySegment<SeamSample>(samples, start, segment.LastRecord - start);
            if (!differentDevices) return new(SourceHash, segment.SegmentId, segment.Line, slice, segment.Day, segment.Flight);
            var noHeight = new SeamSample[slice.Count];
            for (int i = 0; i < slice.Count; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                noHeight[i] = slice[i] with { AltitudeM = double.NaN };
            }
            return new(SourceHash, segment.SegmentId, segment.Line, noHeight, segment.Day, segment.Flight);
        }
        var result = SeamEngine.Evaluate(Leg(first), Leg(second), mode, azimuth, token);
        var warnings = new List<string>(result.Warnings);
        if (differentDevices) warnings.Add("两段设备信息不同，未确认高程基准，不列高差。");
        else if (first.Device == null) warnings.Add("源表未提供设备号，不能据此判断是否换机。");
        if (!HasBaseline)
        {
            var items = new SeamComparison[result.Details.Count];
            for (int i = 0; i < items.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                items[i] = result.Details[i] with { BeforeNt = null };
            }
            result = result with { Details = items, BeforeNt = null, MedianAbsBeforeNt = null };
        }
        // Only the immutable snapshot above is used in the calculation. Reject it before
        // presentation if any of its persisted dependencies or the active session changed.
        verify(token);
        return result with { Warnings = warnings.AsReadOnly() };
    }
}

public sealed partial class ProcessingSession
{
    public ProcessingSeamReview OpenSeamReview(ProcessingRun run, string stepId, ProcessingRun? baselineRun = null,
        string? baselineStepId = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(run);
        if ((baselineRun == null) != (baselineStepId == null))
            throw new InvalidDataException("请同时指定对照批次和测点步骤，或只复核当前值。");
        var source = Source;
        var original = rows;
        var now = SeamVersion(run, stepId, token);
        var prior = baselineRun == null ? null : SeamVersion(baselineRun, baselineStepId!, token);
        if (prior != null && prior.Ancestors.Contains(now.Artifact.Key))
            throw new InvalidDataException("对照步骤位于当前步骤下游，请选择上一步或同源试算基准。");
        if (prior != null && (now.Artifact.Key == prior.Artifact.Key ||
            now.Origin != prior.Origin || now.FieldModel != prior.FieldModel ||
            now.Header.Quantity != prior.Header.Quantity || now.Header.Field != prior.Header.Field ||
            now.Header.Derivation != prior.Header.Derivation))
            throw new InvalidDataException("请选择不同的同源测点步骤，并确保输入磁场、物理量和主场处理基准一致。");

        var current = ReadFrame(now.Artifact, token);
        var before = prior == null ? current : ReadFrame(prior.Artifact, token);
        var segments = new List<ProcessingSeamSegment>();
        var samples = new SeamSample[original.Length];
        var warnings = new List<string>();
        if (prior == null) warnings.Add("仅复核当前值，未选择对照版本，不评价前后变化。");
        if (source.Columns.Contains("MagOpsSourceRow", StringComparer.OrdinalIgnoreCase))
            warnings.Add("原行与记录号指本次打开的输入表，不反推上游文件的行号。");

        string? alt = current.AltitudeField ?? source.Channels.GetValueOrDefault("Altitude");
        bool commonAltitude = alt != null && alt == (before.AltitudeField ?? source.Channels.GetValueOrDefault("Altitude"))
            && SurveyTableChannels.Altitude.Contains(alt, StringComparer.OrdinalIgnoreCase)
            && source.Columns.Count(c => c.Equals(alt, StringComparison.OrdinalIgnoreCase)) == 1;
        bool hasHeight = false, hasFlags = false;
        // Opening validates the default channel's unmasked points. Check the rest too
        // when masks or input channels could expose previously unverified positions.
        OasisProjection? projection = source.Projection.PointCount == original.Length
            ? null : new(source.Projection.Mode, includeUtm: true);
        int start = 0, valid = 0, protect = 0, held = 0;
        for (int i = 0; i < original.Length; i++)
        {
            if ((i & 2047) == 0) token.ThrowIfCancellationRequested();
            var row = original[i];
            var p = current.Points[i];
            var q = before.Points[i];
            if (p.Line != segments.Count + 1 || p.Line != q.Line || p.X != q.X || p.Y != q.Y ||
                row.Number <= 1 || i > 0 && row.Number <= original[i - 1].Number)
                throw new InvalidDataException("原始测段、记录顺序或位置不一致。");
            projection?.Check(row.Lon, row.Lat, p.X, p.Y, row.Number, null);
            var flags = current.Flags[i] | before.Flags[i];
            bool masked = p.Masked || q.Masked;
            bool kept = !masked && double.IsFinite(p.Field) && double.IsFinite(q.Field);
            bool guarded = p.Protected || q.Protected || flags.HasFlag(CleaningFlags.Protected);
            bool holdout = flags.HasFlag(CleaningFlags.Holdout);
            bool height = commonAltitude && !p.AltitudeMasked && !q.AltitudeMasked &&
                !flags.HasFlag(CleaningFlags.AltitudeMasked) && double.IsFinite(p.Altitude) && p.Altitude == q.Altitude;
            samples[i] = new(i + 1, row.Number - 1, p.X, p.Y, q.Field, p.Field,
                height ? p.Altitude : double.NaN, guarded, holdout, masked);
            if (kept) valid++;
            if (guarded) protect++;
            if (holdout) held++;
            hasHeight |= kept && height;
            hasFlags |= guarded || holdout;

            if (i + 1 < original.Length && original[i + 1].Point.Line == p.Line) continue;
            var first = original[start].Point;
            double dx = p.X - first.X, dy = p.Y - first.Y;
            double? bearing = dx == 0 && dy == 0 ? null : (Math.Atan2(dx, dy) * 180 / Math.PI + 360) % 360;
            segments.Add(new(p.Line, p.LineName!, start + 1, i + 1, samples[start].SourceRow,
                samples[i].SourceRow, Optional(p.Day), Optional(p.Flight), Optional(p.Device), valid, protect, held, bearing));
            start = i + 1;
            valid = protect = held = 0;
        }
        if (projection != null && projection.Result().Check.Parameters != source.Projection.Parameters)
            throw new InvalidDataException("原始测段投影与当前源表不一致。");
        if (!hasHeight) warnings.Add("没有可核实的共同海拔列或高度值，不列高差。");
        if (hasFlags) warnings.Add("保护和留出按版本累计标记汇总，测段统计含被屏蔽记录，窗口只统计可比点。");
        void Verify(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(source, opened)) throw new InvalidDataException("已切换输入，请重新打开接缝复核。");
            CheckSource(ct);
            VerifySeamVersion(now, ct);
            if (prior != null) VerifySeamVersion(prior, ct);
        }
        Verify(token);
        return new(source, now.Artifact, prior?.Artifact, segments, samples, hasHeight, warnings, Verify);

        static string? Optional(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
