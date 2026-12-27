using System.Security.Cryptography;
using System.Text.Json;

namespace MagOps.Infrastructure.Services;

/// <summary>Per source file and acquisition block. Counts follow canonical de-duplication and the production gate.</summary>
public sealed record FieldMagClockSessionApplication(
    string SourceFile, GsmAcquisitionSession Session, FieldMagClockResolution Resolution,
    bool IsSelectedSource, int? AppliedOffsetMinutes, DateTimeOffset? StartTimeUtc, DateTimeOffset? EndTimeUtc,
    int CanonicalCount, int EligibleCount);

public sealed record FieldMagClockApplication(
    FieldMagFolderAnalysis Analysis, IReadOnlyList<FieldMagClockSessionApplication> Sessions,
    IReadOnlyList<string> Warnings, string OriginalFingerprint, int PolicyRevision)
{
    public bool HasConfirmedOffsets => Sessions.Any(s => s.AppliedOffsetMinutes.HasValue && s.Resolution.CanApply);
    public bool HasShiftedTimes => Sessions.Any(s => s.AppliedOffsetMinutes is < 0 or > 0);
}

public sealed partial class FieldMagDataService
{
    private const string ClockAppliedCode = "BASE_CLOCK_APPLIED";

    /// <summary>
    /// Project a complete, unscreened scan into an effective 19T time axis. Always pass the original snapshot,
    /// including for a new choice or a withdrawal. Neither the input nor the incremental cache is changed.
    /// </summary>
    public static FieldMagClockApplication ApplyClockPolicy(FieldMagFolderAnalysis original,
        FieldMagClockPolicy policy, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(policy);
        token.ThrowIfCancellationRequested();
        if (original.QualityIssues.Any(i => i.Code == ClockAppliedCode) || original.Fingerprint.Contains(':'))
            throw new InvalidDataException("请使用未进行时区换算及日期筛选的原始扫描。");

        var files = original.Files.Where(f => f.SensorFamily == FieldMagSensorFamily.Gsm19T).ToArray();
        // Match BuildCanonicalBase, including raw files with only pending dates, which suppress aggregate fallback.
        bool raw = files.Any(f => f.DataRole == FieldMagDataRole.Raw &&
            (f.RecordCount > 0 || f.GsmAcquisitionSessions.Any(s => s.RequiresDateReview)));
        var selectedRole = raw ? FieldMagDataRole.Raw : FieldMagDataRole.Aggregate;
        var warnings = new List<string>();
        var choices = new Dictionary<(string Path, string SessionId), FieldMagClockSessionApplication>();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            bool selected = file.DataRole == selectedRole;
            foreach (var session in file.GsmAcquisitionSessions)
            {
                var decision = policy.Resolve(session);
                var offset = selected ? decision.PreviewOffsetMinutes : null;
                string label = $"{Path.GetFileName(file.Path)} 第 {session.Ordinal} 段";
                if (selected && (decision.Status == FieldMagClockStatus.SourceMismatch ||
                    session.SourceFileStableId != file.SourceFileStableId))
                    throw new InvalidDataException($"{label} 来源与会话不符，请重新扫描。");
                if (!selected && decision.CanApply)
                    warnings.Add($"{label} 为未纳入的汇总来源，本次不应用时区选择。");
                if (selected && decision.Status is FieldMagClockStatus.DateReviewRequired or
                    FieldMagClockStatus.PeriodNotFullyCovered or FieldMagClockStatus.Withdrawn)
                    warnings.Add($"{label}。{decision.Explanation}");
                if (!choices.TryAdd((file.Path, session.AcquisitionSessionId),
                    new(file.Path, session, decision, selected, offset, null, null, 0, 0)))
                    throw new InvalidDataException($"{label} 存在重复会话标识，请重新扫描。");
            }
        }

        var ids = choices.Keys.Select(k => k.SessionId).ToHashSet(StringComparer.Ordinal);
        int missing = policy.Active.Count(d => d.Target == FieldMagClockTarget.Session && !ids.Contains(d.AcquisitionSessionId!));
        if (missing > 0)
            warnings.Add($"当前扫描中未找到 {missing} 个已确认的原会话。请核对来源，原会话选择未迁移到其他文件。");
        if (files.Any(f => f.RecordCount > 0 && f.GsmAcquisitionSessions.Count == 0))
            warnings.Add("有基站来源缺少采集会话信息，需重新扫描后再调整时区。");

        var confirmed = choices.Values.Where(c => c.IsSelectedSource && c.Resolution.CanApply).ToArray();
        var effective = original;
        if (confirmed.Length > 0)
        {
            if (!string.Equals(ComputeFingerprint(original.Files, original.UavSamples, original.BaseSamples),
                original.Fingerprint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("扫描指纹不符。请从空间或时间筛选前的完整原始扫描调整 19T 时区。");
            effective = RebuildClockAnalysis(original, policy, confirmed, choices, selectedRole, token);
            warnings.AddRange(effective.QualityIssues.Where(i => i.Code is "BASE_TIMESTAMP_CONFLICT" or
                "BASE_SESSION_INVALID" or "BASE_DAY_OUTLIER").Select(i => i.Message));
        }

        token.ThrowIfCancellationRequested();
        var counts = new Dictionary<(string Path, string SessionId), (int Kept, int Valid)>();
        int index = 0;
        foreach (var row in effective.BaseSamples)
        {
            if ((index++ & 2047) == 0) token.ThrowIfCancellationRequested();
            var key = (row.SourceFile, row.SessionStableId);
            if (choices.TryGetValue(key, out var item) && item.AppliedOffsetMinutes == null)
                throw new InvalidDataException("待核日期或未选来源混入了有效基站数据，请重新扫描。");
            var (kept, valid) = counts.GetValueOrDefault(key);
            counts[key] = (kept + 1, valid + (DiurnalBaseValidityGate.IsEligible(row) ? 1 : 0));
        }
        var spans = effective.GsmSessions.ToDictionary(s => (s.SourceFile, s.SessionStableId));
        var details = choices.Values.Select(item =>
        {
            var key = (item.SourceFile, item.Session.AcquisitionSessionId);
            var (kept, valid) = counts.GetValueOrDefault(key);
            // Reuse the exact converted endpoints, including blocks hidden entirely by canonical de-duplication.
            var span = item.AppliedOffsetMinutes.HasValue ? spans.GetValueOrDefault(key) : null;
            return item with
            {
                StartTimeUtc = span?.StartTimeUtc, EndTimeUtc = span?.EndTimeUtc,
                CanonicalCount = kept, EligibleCount = valid
            };
        }).ToArray();
        token.ThrowIfCancellationRequested();
        return new(effective, details, warnings.ToArray(), original.Fingerprint, policy.Revision);
    }

    private static FieldMagFolderAnalysis RebuildClockAnalysis(FieldMagFolderAnalysis original, FieldMagClockPolicy policy,
        FieldMagClockSessionApplication[] confirmed,
        IReadOnlyDictionary<(string Path, string SessionId), FieldMagClockSessionApplication> choices,
        FieldMagDataRole selectedRole, CancellationToken token)
    {
        var parsed = new List<ParsedMagFile>(original.Files.Count);
        var scans = new List<FieldMagFileScan>(original.Files.Count);
        foreach (var scan in original.Files)
        {
            token.ThrowIfCancellationRequested();
            if (scan.SensorFamily != FieldMagSensorFamily.Gsm19T)
            {
                // The UAV canonical table and all non-base scans are reused, including their original diagnostics.
                parsed.Add(new(scan.Path, scan.SensorFamily, scan.DataRole, [], [], scan.FirstTimeUtc,
                    scan.LastTimeUtc, scan.Evidence, scan.Warnings, scan.RecordCount));
                scans.Add(scan);
                continue;
            }

            var source = VerifiedClockSource(scan, token);
            if (source.DataRole == selectedRole)
                source = ShiftClockSource(source, choices, token);
            parsed.Add(source);
            scans.Add(scan with { FirstTimeUtc = source.FirstTimeUtc, LastTimeUtc = source.LastTimeUtc });
        }

        // A clock choice may either create or separate duplicate rows. Never shift the already de-duplicated table.
        var rows = BuildCanonicalBase(parsed, out int duplicates, out bool fallback);
        token.ThrowIfCancellationRequested();
        var sessions = BuildGsmSessionQc(parsed.SelectMany(p => p.Sessions).ToArray(), rows);
        var issues = BuildQualityIssues(parsed, original.UavSamples, rows, 0, duplicates, false, fallback)
            .Where(q => !q.Code.StartsWith("UAV_", StringComparison.Ordinal))
            .Concat(original.QualityIssues.Where(q => q.Code.StartsWith("UAV_", StringComparison.Ordinal)))
            .Append(new FieldDataQualityIssue("INFO", ClockAppliedCode, "GSM19T", "—",
                $"本次已应用 {confirmed.Length} 个来源会话的人工时区决定，原始扫描未变。")).ToArray();
        token.ThrowIfCancellationRequested();
        var jobs = BuildGemLinkJobs(original.UavSamples, rows);
        // The original digest covers the full UAV input. Unrelated choices and file locations do not affect this key.
        var identity = new
        {
            Version = "19T-clock-v2", Original = original.Fingerprint,
            Base = ComputeFingerprint(scans, [], rows),
            Decisions = confirmed.OrderBy(d => d.Session.AcquisitionSessionId, StringComparer.Ordinal)
                .Select(d => new { d.Session.AcquisitionSessionId, d.Session.SourceFileStableId,
                    d.AppliedOffsetMinutes, d.Resolution.Status, d.Resolution.DecisionId })
        };
        string fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity)));
        return new FieldMagFolderAnalysis
        {
            SourceDirectory = original.SourceDirectory, ProjectTimeZoneId = original.ProjectTimeZoneId,
            Fingerprint = fingerprint,
            ClockTrace = new FieldMagClockTrace(identity.Version, identity.Original, fingerprint, policy, choices.Values, sessions),
            UavSamples = original.UavSamples, BaseSamples = rows, GsmSessions = sessions,
            Files = scans, QualityIssues = issues, GemLinkJobs = jobs
        };
    }

    private static ParsedMagFile VerifiedClockSource(FieldMagFileScan scan, CancellationToken token)
    {
        ParsedMagFile source;
        try { source = Parse(scan.Path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"无法复核 19T 源文件 {Path.GetFileName(scan.Path)}，请重新扫描。", e);
        }
        token.ThrowIfCancellationRequested();
        var actual = source.GsmAcquisitionSessions;
        if (source.SensorFamily != scan.SensorFamily || source.DataRole != scan.DataRole ||
            source.SourceFileStableId != scan.SourceFileStableId || source.RecordCount != scan.RecordCount ||
            !string.Equals(source.SourceContentSha256, scan.SourceContentSha256, StringComparison.OrdinalIgnoreCase) ||
            source.FirstTimeUtc != scan.FirstTimeUtc || source.LastTimeUtc != scan.LastTimeUtc ||
            actual == null || actual.Count != scan.GsmAcquisitionSessions.Count ||
            !actual.Zip(scan.GsmAcquisitionSessions).All(pair =>
                pair.First with { TimeQualityFlags = pair.Second.TimeQualityFlags } == pair.Second &&
                pair.First.TimeQualityFlags.SequenceEqual(pair.Second.TimeQualityFlags)))
            throw new InvalidDataException($"19T 文件 {Path.GetFileName(scan.Path)} 的内容或会话已变化，请重新扫描后核实。");
        return source;
    }

    private static DateTimeOffset EffectiveClockStamp(DateTime clock, int minutes)
    {
        if (clock.Kind != DateTimeKind.Unspecified)
            throw new InvalidDataException("19T 源时钟必须保留未附加时区的设备钟面值。");
        return new DateTimeOffset(clock, TimeSpan.FromMinutes(minutes)).ToUniversalTime();
    }

    private static ParsedMagFile ShiftClockSource(ParsedMagFile file,
        IReadOnlyDictionary<(string Path, string SessionId), FieldMagClockSessionApplication> choices,
        CancellationToken token)
    {
        var rows = new Gsm19TCanonicalSample[file.BaseRows.Count];
        var sessions = new List<GsmSession>(file.Sessions.Count);
        int index = 0;
        foreach (var session in file.Sessions)
        {
            token.ThrowIfCancellationRequested();
            if (!choices.TryGetValue((file.Path, session.SessionStableId), out var item) ||
                item.AppliedOffsetMinutes is not int minutes)
                throw new InvalidDataException("19T 会话缺少可用钟面或来源，请重新核实。");
            int start = index;
            var boundaries = new List<GsmSessionBoundaryEvidence>();
            for (int i = 0; i < session.RecordCount; i++, index++)
            {
                if ((index & 2047) == 0) token.ThrowIfCancellationRequested();
                var row = file.BaseRows[index];
                if (row.SourceDateTime is not { } clock || row.SessionStableId != session.SessionStableId)
                    throw new InvalidDataException("19T 原始记录与采集会话不符。");
                var stamp = EffectiveClockStamp(clock, minutes);
                rows[index] = row with { TimestampUtc = stamp };
                if (i == 0)
                {
                    var origin = session.BoundaryEvidence[0];
                    boundaries.Add(origin with
                    {
                        TimestampUtc = stamp,
                        Detail = origin.Kind == GsmSessionBoundaryKind.UtcDateRollover && minutes != 0
                            ? "device date rollover" : origin.Detail
                    });
                }
                else if (rows[index - 1].TimestampUtc.UtcDateTime.Date != stamp.UtcDateTime.Date)
                    boundaries.Add(new(GsmSessionBoundaryKind.UtcDateRollover, row.SourceRecord, stamp, "UTC date rollover"));
            }
            sessions.Add(session with
            {
                StartTimeUtc = rows[start].TimestampUtc, EndTimeUtc = rows[index - 1].TimestampUtc,
                BoundaryEvidence = boundaries.ToArray()
            });
        }
        if (index != rows.Length) throw new InvalidDataException("19T 记录未完整归属采集会话。");
        return file with
        {
            BaseRows = rows, GsmSessions = sessions,
            FirstTimeUtc = rows.Length == 0 ? null : rows.Min(r => r.TimestampUtc),
            LastTimeUtc = rows.Length == 0 ? null : rows.Max(r => r.TimestampUtc)
        };
    }
}
