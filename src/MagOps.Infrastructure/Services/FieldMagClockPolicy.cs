using System.Collections.Immutable;

namespace MagOps.Infrastructure.Services;

public enum FieldMagClockTarget { Session, DevicePeriod }

public enum FieldMagClockStatus
{
    Unconfirmed,
    SessionSelected,
    DevicePeriod,
    Withdrawn,
    UnknownInstrument,
    PeriodNotFullyCovered,
    DateReviewRequired,
    SourceMismatch
}

/// <summary>Append-only audit entry. A null offset withdraws exactly the previous active choice for this target.</summary>
public sealed record FieldMagClockDecision(
    int Revision, string DecisionId, FieldMagClockTarget Target,
    string? AcquisitionSessionId, string? SourceFileStableId, string InstrumentSerialNumber,
    DateOnly From, DateOnly Through, int? OffsetMinutes, string? PreviousDecisionId,
    DateTimeOffset RecordedAtUtc, string Reason)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsWithdrawal => OffsetMinutes == null;
}

public sealed record FieldMagClockResolution(
    FieldMagClockStatus Status, int? OffsetMinutes, string Explanation, string? DecisionId)
{
    public bool CanApply => OffsetMinutes.HasValue &&
        Status is FieldMagClockStatus.SessionSelected or FieldMagClockStatus.DevicePeriod;
    public bool UsesDefault => !CanApply && Status is not
        (FieldMagClockStatus.DateReviewRequired or FieldMagClockStatus.SourceMismatch);
    public int? PreviewOffsetMinutes => CanApply ? OffsetMinutes : UsesDefault ? 0 : null;
}

/// <summary>
/// An immutable manual 19T clock policy for one exact project/workarea pair. No UTC timestamps or source
/// clocks are edited. Selection, replacement and withdrawal only produce snapshots until Save is called.
/// </summary>
public sealed partial class FieldMagClockPolicy
{
    private readonly record struct Key(string? Session, string? Serial, DateOnly From, DateOnly Through)
    {
        public static Key ForSession(string id) => new(id, null, default, default);
        public static Key Period(string serial, DateOnly from, DateOnly through) => new(null, serial, from, through);
        public static Key Of(FieldMagClockDecision d) => d.Target == FieldMagClockTarget.Session
            ? ForSession(d.AcquisitionSessionId!) : Period(d.InstrumentSerialNumber, d.From, d.Through);
    }

    private readonly ImmutableArray<FieldMagClockDecision> _history;
    private readonly ImmutableDictionary<Key, FieldMagClockDecision> _latest;
    private readonly string? _path;
    private readonly int _storedRevision;

    public string ProjectKey { get; }
    public string WorkareaKey { get; }
    public int Revision => _history.Length;
    /// <summary>Exact saved file identity. Empty means an absent file, including an unsaved first preview.</summary>
    public string Version { get; }
    public bool IsDirty => Revision != _storedRevision;
    public IReadOnlyList<FieldMagClockDecision> History => _history;
    public IReadOnlyList<FieldMagClockDecision> Active => _latest.Values
        .Where(d => !d.IsWithdrawal).OrderBy(d => d.Revision).ToImmutableArray();

    private FieldMagClockPolicy(string projectKey, string workareaKey, string? path, string version, int storedRevision,
        ImmutableArray<FieldMagClockDecision> history, ImmutableDictionary<Key, FieldMagClockDecision> latest)
    {
        ProjectKey = projectKey;
        WorkareaKey = workareaKey;
        _path = path;
        Version = version;
        _storedRevision = storedRevision;
        _history = history;
        _latest = latest;
    }

    public static FieldMagClockPolicy Empty(string projectKey, string workareaKey)
    {
        if (!ValidKey(projectKey) || !ValidKey(workareaKey))
            throw new ArgumentException("项目键及工区键必须为不含首尾空白和控制字符的稳定标识。");
        return new(projectKey, workareaKey, null, "", 0, [], ImmutableDictionary<Key, FieldMagClockDecision>.Empty);
    }

    public FieldMagClockPolicy WithSession(GsmAcquisitionSession session, int offsetMinutes, string reason = "")
    {
        var (from, through) = RequireSession(session);
        return Choose(FieldMagClockTarget.Session, session.AcquisitionSessionId, session.SourceFileStableId,
            Serial(session), from, through, offsetMinutes, reason);
    }

    public FieldMagClockPolicy WithDevicePeriod(GsmAcquisitionSession session, DateOnly from, DateOnly through,
        int offsetMinutes, string reason = "")
    {
        var days = RequireSession(session);
        string serial = Serial(session);
        if (serial.Length == 0)
            throw new InvalidOperationException("未识别 19T 仪器序列号，只允许按会话选择。");
        if (from > through || from > days.From || through < days.Through)
            throw new ArgumentException("日期期间须包含所选会话的全部设备自然日，包含首日和末日。");
        return Choose(FieldMagClockTarget.DevicePeriod, null, null, serial, from, through, offsetMinutes, reason);
    }

    public FieldMagClockPolicy Withdraw(string decisionId, string reason = "")
    {
        var current = _latest.Values.SingleOrDefault(d => d.DecisionId == decisionId && !d.IsWithdrawal)
            ?? throw new InvalidOperationException("只能撤回当前有效的时区决定，请刷新后核对。");
        return Choose(current.Target, current.AcquisitionSessionId, current.SourceFileStableId,
            current.InstrumentSerialNumber, current.From, current.Through, null, reason);
    }

    public FieldMagClockResolution Resolve(GsmAcquisitionSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!TryDays(session, out var from, out var through))
            return new(FieldMagClockStatus.DateReviewRequired, null, "设备采集日期或时钟顺序待核，不应用偏移。", null);
        if (!ValidSource(session))
            return new(FieldMagClockStatus.SourceMismatch, null, "缺少稳定的 19T 会话或来源标识，请重新扫描。", null);
        if (_latest.TryGetValue(Key.ForSession(session.AcquisitionSessionId), out var exact))
        {
            if (exact.SourceFileStableId != session.SourceFileStableId || exact.InstrumentSerialNumber != Serial(session) ||
                exact.From != from || exact.Through != through)
                return new(FieldMagClockStatus.SourceMismatch, null, "会话与原来源、设备或采集日不一致，请重新核实。", null);
            // A withdrawn session remains a tombstone. Even a remembered device setting must not reactivate it.
            return exact.IsWithdrawal
                ? Default(FieldMagClockStatus.Withdrawn, "本会话选择已撤回，不恢复历史值或套用设备期间", exact.DecisionId)
                : new(FieldMagClockStatus.SessionSelected, exact.OffsetMinutes, "已按本次采集会话人工确认。", exact.DecisionId);
        }

        string serial = Serial(session);
        if (serial.Length == 0)
            return Default(FieldMagClockStatus.UnknownInstrument, "仪器序列号未知，不能套用设备期间");
        FieldMagClockDecision? withdrawn = null;
        bool partial = false;
        foreach (var d in _latest.Values)
        {
            if (d.Target != FieldMagClockTarget.DevicePeriod || d.InstrumentSerialNumber != serial ||
                d.From > through || from > d.Through) continue;
            if (d.IsWithdrawal)
            {
                if (d.From <= from && through <= d.Through && (withdrawn == null || withdrawn.Revision < d.Revision))
                    withdrawn = d;
                continue;
            }
            if (d.From <= from && through <= d.Through)
                return new(FieldMagClockStatus.DevicePeriod, d.OffsetMinutes,
                    FormattableString.Invariant($"已匹配仪器 {serial} 的设备日期期间 {d.From:yyyy-MM-dd} 至 {d.Through:yyyy-MM-dd}。"),
                    d.DecisionId);
            partial = true;
        }
        if (partial)
            return Default(FieldMagClockStatus.PeriodNotFullyCovered, "会话未完整落在同一个已确认的设备日期期间内");
        return withdrawn == null
            ? Default(FieldMagClockStatus.Unconfirmed, "未找到适用的人工时区决定")
            : Default(FieldMagClockStatus.Withdrawn, "适用的设备期间已撤回，不恢复更早的决定", withdrawn.DecisionId);
    }

    private static FieldMagClockResolution Default(FieldMagClockStatus status, string text, string? id = null) =>
        new(status, null, text + "。沿用原 UTC+0 默认值，时区尚未确认。", id);

    private (DateOnly From, DateOnly Through) RequireSession(GsmAcquisitionSession session)
    {
        var result = Resolve(session);
        if (result.Status is FieldMagClockStatus.DateReviewRequired or FieldMagClockStatus.SourceMismatch)
            throw new InvalidOperationException(result.Explanation);
        TryDays(session, out var from, out var through);
        return (from, through);
    }

    private static bool TryDays(GsmAcquisitionSession session, out DateOnly from, out DateOnly through)
    {
        from = through = default;
        if (session.RequiresDateReview || session.RecordCount <= 0 ||
            session.FirstSourceDateTime is not { } start || session.LastSourceDateTime is not { } end || end < start)
            return false;
        // These are the device's own calendar fields. A timezone change cannot move this matching window.
        from = DateOnly.FromDateTime(start);
        through = DateOnly.FromDateTime(end);
        return true;
    }

    private static bool ValidKey(string? key) => !string.IsNullOrWhiteSpace(key) && key == key.Trim() && !key.Any(char.IsControl);
    private static bool ValidSource(GsmAcquisitionSession s) =>
        string.Equals(s.InstrumentModel, s.ScalarTgBase ? "GSM-19TG" : "GSM-19T", StringComparison.OrdinalIgnoreCase) &&
        ValidKey(s.AcquisitionSessionId) && ValidKey(s.SourceFileStableId);

    // The 19T banner parser supplies digits only. A title, survey ID or unknown placeholder is not a serial.
    private static bool KnownSerial(string? serial) => !string.IsNullOrEmpty(serial) &&
        serial.All(char.IsAsciiDigit) && serial.Any(c => c != '0');
    private static string Serial(GsmAcquisitionSession session) =>
        KnownSerial(session.InstrumentSerialNumber) ? session.InstrumentSerialNumber : "";

    private FieldMagClockPolicy Choose(FieldMagClockTarget target, string? session, string? file, string serial,
        DateOnly from, DateOnly through, int? offset, string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        if (offset is < -840 or > 840)
            throw new ArgumentOutOfRangeException(nameof(offset), "时区偏移按整分钟指定，范围为 UTC−14 至 UTC+14。");
        Key key = session == null ? Key.Period(serial, from, through) : Key.ForSession(session);
        _latest.TryGetValue(key, out var old);
        var change = new FieldMagClockDecision(Revision + 1, Guid.NewGuid().ToString("N"), target, session, file,
            serial, from, through, offset, old?.DecisionId, DateTimeOffset.UtcNow, reason);
        ValidateTransition(_latest, change);
        return new(ProjectKey, WorkareaKey, _path, Version, _storedRevision,
            _history.Add(change), _latest.SetItem(key, change));
    }

    private static void ValidateTransition(IReadOnlyDictionary<Key, FieldMagClockDecision> latest, FieldMagClockDecision d)
    {
        if (!Guid.TryParseExact(d.DecisionId, "N", out _) || d.OffsetMinutes is < -840 or > 840 ||
            d.From > d.Through || d.RecordedAtUtc.Offset != TimeSpan.Zero || d.RecordedAtUtc == default ||
            d.Reason == null || d.InstrumentSerialNumber == null ||
            (d.InstrumentSerialNumber.Length > 0 && !KnownSerial(d.InstrumentSerialNumber)))
            throw new InvalidOperationException("时区履历包含无效字段。");
        if (d.Target == FieldMagClockTarget.Session)
        {
            if (!ValidKey(d.AcquisitionSessionId) || !ValidKey(d.SourceFileStableId))
                throw new InvalidOperationException("会话决定缺少稳定来源标识。");
        }
        else if (d.Target != FieldMagClockTarget.DevicePeriod || d.AcquisitionSessionId != null ||
            d.SourceFileStableId != null || !KnownSerial(d.InstrumentSerialNumber))
            throw new InvalidOperationException("设备期间缺少有效序列号或混入会话键。");

        Key key = Key.Of(d);
        latest.TryGetValue(key, out var old);
        if (old?.DecisionId != d.PreviousDecisionId || (d.IsWithdrawal && (old == null || old.IsWithdrawal)) ||
            (old != null && (d.SourceFileStableId != old.SourceFileStableId || d.InstrumentSerialNumber != old.InstrumentSerialNumber ||
                d.From != old.From || d.Through != old.Through)))
            throw new InvalidOperationException("时区履历与上一条有效决定不符。");
        if (d.Target == FieldMagClockTarget.DevicePeriod && !d.IsWithdrawal &&
            latest.Values.Any(p => !p.IsWithdrawal && p.Target == d.Target && p.InstrumentSerialNumber == d.InstrumentSerialNumber &&
                Key.Of(p) != key && p.From <= d.Through && d.From <= p.Through))
            throw new InvalidOperationException("同一仪器的有效日期期间重叠。请明确重选原期间，或先撤回冲突的期间。");
    }
}
