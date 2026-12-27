using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MagOps.Infrastructure.Services;

/// <summary>Lightweight, file-relative lookup. A visible source clock is not a confirmed absolute time.</summary>
public sealed record GsmAcquisitionSession(
    string AcquisitionSessionId, string SourceFileStableId, int Ordinal,
    string InstrumentModel, string InstrumentSerialNumber, string FirmwareVersion, int? InstrumentHeaderLine,
    string SurveyId, string SurveyFileNumber, int? DateHeaderLine, string RawDateText, DateOnly? HeaderDate,
    string DateSource, int FirstSourceLine, int LastSourceLine, int FirstSourceRecord, int LastSourceRecord,
    int RecordCount, DateTime? FirstSourceDateTime, DateTime? LastSourceDateTime,
    GsmSessionBoundaryKind BoundaryKind, bool RequiresDateReview, IReadOnlyList<string> TimeQualityFlags)
{
    public bool ScalarTgBase { get; init; }
}

/// <summary>Original time and observation, recovered on demand without inventing a time zone.</summary>
public sealed record GsmClockReading(
    int SourceRecord, int SourceLine, string RawTimeText, TimeSpan SourceTime, DateTime? SourceDateTime,
    double MagneticFieldNt, double? Sq)
{
    public double SourceTimeResolutionMs
    {
        get
        {
            int dot = RawTimeText.IndexOf('.');
            return dot < 0 ? 1000d : 1000d * Math.Pow(10d, -(RawTimeText.Length - dot - 1));
        }
    }
}

public sealed partial class FieldMagDataService
{
    private const RegexOptions GsmPattern = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex GsmBanner = new(
        @"^/Gem[ \t]+Systems[ \t]+(?<model>GSM-19TG?)\b(?:[ \t]+(?<serial>\d+)\b)?(?:[ \t]+(?<firmware>v[\d.]+)\b)?",
        GsmPattern);
    private static readonly Regex GsmHeaderStart = new(
        @"^(?:/ID\b|file[ \t]+[^ \t]*[ \t]*survey\.b\b)", GsmPattern);
    private static readonly Regex GsmSurvey = new(
        @"^(?:/ID[ \t]+(?:(?<id>[^ \t]+)[ \t]+)?)?file[ \t]+(?<file>\d+)[ \t]*survey\.b\b[ \t]*(?<raw>.*)$", GsmPattern);
    private static readonly Regex RomanSurveyDate = new(
        @"^(?<day>\d{1,2})[ \t]*(?<month>[IVX]{1,4})[ \t]*(?<year>\d{2}|\d{4})$", GsmPattern);

    private sealed record Instrument(string Serial = "", string Firmware = "", int? Line = null, string Model = "GSM-19T");
    private sealed record AcquisitionDate(string Source, DateTime? Date, string Raw, string Id, string File, int? Line);

    private sealed class ClockBlock(Instrument instrument, AcquisitionDate header, GsmSessionBoundaryKind origin,
        string columns, string? problem)
    {
        public readonly Instrument Instrument = instrument;
        public readonly AcquisitionDate Header = header;
        public readonly GsmSessionBoundaryKind Boundary = origin;
        public readonly string Columns = columns;
        public readonly List<GsmClockReading> Readings = [];
        public readonly List<string> Flags = problem == null ? [] : [problem];
        public bool Pending = problem != null;
        public GsmClockReading First => Readings[0];
        public GsmClockReading Last => Readings[^1];
        public void Review(string reason)
        {
            Pending = true;
            if (!Flags.Contains(reason)) Flags.Add(reason);
        }
        public GsmAcquisitionSession Describe(string fileId, int ordinal) => new(
            StableId(fileId, First), fileId, ordinal, Instrument.Model, Instrument.Serial, Instrument.Firmware, Instrument.Line,
            Header.Id, Header.File, Header.Line, Header.Raw, Header.Date is { } d ? DateOnly.FromDateTime(d) : null,
            Header.Source, First.SourceLine, Last.SourceLine, First.SourceRecord, Last.SourceRecord, Readings.Count,
            First.SourceDateTime, Last.SourceDateTime, Boundary, Pending, Flags.ToArray()) { ScalarTgBase = Instrument.Model=="GSM-19TG" };
    }

    // File identity includes the original device banner. Preserve the legacy hash for trusted zero-offset
    // captures by taking ticks directly from immutable wall-clock fields, never from the resolved UTC.
    private static string StableId(string fileId, GsmClockReading first)
    {
        string evidence = string.Join("|", fileId, first.SourceRecord.ToString(CultureInfo.InvariantCulture),
            first.SourceDateTime?.Ticks.ToString(CultureInfo.InvariantCulture) ?? "undated");
        return "gsm-session-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evidence)))[..32].ToLowerInvariant();
    }

    private static AcquisitionDate ParseDateLine(string line, int lineNumber)
    {
        var survey = GsmSurvey.Match(line);
        if (survey.Success)
        {
            string raw = survey.Groups["raw"].Value.Trim();
            var value = RomanSurveyDate.Match(raw);
            return new("SurveyHeader", value.Success && TryGsmSurveyDateParts(value, out var date) ? date : null,
                raw, survey.Groups["id"].Value, survey.Groups["file"].Value, lineNumber);
        }

        // Historic fixtures use /ID MM/DD/YY. An unseparated number is an identifier, including eight digits.
        string text = line.StartsWith("/ID", StringComparison.OrdinalIgnoreCase) ? line[3..].Trim() : "";
        var old = ShortDateRegex.Match(text);
        if (old.Success && old.Length == text.Length)
        {
            int year = int.Parse(old.Groups["year"].Value, CultureInfo.InvariantCulture);
            int month = int.Parse(old.Groups["month"].Value, CultureInfo.InvariantCulture);
            int day = int.Parse(old.Groups["day"].Value, CultureInfo.InvariantCulture);
            return new("LegacyIdDate", TryCreateDate(year >= 70 ? 1900 + year : 2000 + year, month, day, out var date)
                ? date : null, text, "", "", lineNumber);
        }
        var iso = IsoDateRegex.Match(text);
        if (iso.Success && text.Length == 10 && iso.Length == text.Length)
            return new("LegacyIdDate", TryDateParts(iso, out var date) ? date : null, text, "", "", lineNumber);
        return new("Missing", null, "", text.Split(' ', '\t')[0], "", lineNumber);
    }

    private static List<ClockBlock> ReadBlocks(string text, List<string> warnings, CancellationToken token)
    {
        var blocks = new List<ClockBlock>();
        Instrument instrument = new();
        AcquisitionDate header = new("Missing", null, "", "", "", null);
        ClockBlock? open = null;
        DateTime? day = null;
        TimeSpan? previous = null;
        bool midnightAlreadyApplied = false;
        bool unusedDateHeader = false, conflictingHeaders = false;
        string? problem = "MISSING_DATE";
        string columns = "fallback:time=0,mag=1,sq=2";
        Gsm19TColumnMap? map = null;
        int sourceLine = 0, record = 0, malformed = 0;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            if ((++sourceLine & 1023) == 0) token.ThrowIfCancellationRequested();
            string line = raw.Trim();
            if (line.Length == 0) continue;
            var device = GsmBanner.Match(line);
            if (device.Success || GsmHeaderStart.IsMatch(line))
            {
                if (device.Success)
                {
                    instrument = new(device.Groups["serial"].Value, device.Groups["firmware"].Value, sourceLine, device.Groups["model"].Value.ToUpperInvariant());
                    header = new("Missing", null, "", "", "", null);
                    columns = "fallback:time=0,mag=1,sq=2";
                    map = null;
                }
                else
                {
                    var normalized=instrument.Model=="GSM-19TG" ? GsmGroundInputReader.NormalizeBaseHeader(line) : line;
                    var next = ParseDateLine(normalized, sourceLine);
                    if(normalized!=line && next.Raw.Length>0)
                        next=next with { Raw=Regex.Match(line,@"\d{1,2}\s+[IVX]+\s*\d{2,4}$",GsmPattern).Value };
                    if (unusedDateHeader && header.Date is { } prior && next.Date is { } after && prior != after)
                    {
                        conflictingHeaders = true;
                        warnings.Add($"GSM-19T 第 {header.Line} 行和第 {sourceLine} 行采集头日期冲突，请核实后再计算。");
                    }
                    header = next;
                }
                if (device.Success) conflictingHeaders = false;
                unusedDateHeader = !device.Success;
                // The raw date belongs to the instrument clock. Its UTC assumption is applied only in ParseBase.
                day = !conflictingHeaders && header.Date is { } date ? DateTime.SpecifyKind(date, DateTimeKind.Unspecified) : null;
                problem = conflictingHeaders ? "CONFLICTING_DATE_HEADERS" : day.HasValue ? null
                    : header.Source == "Missing" ? "MISSING_DATE" : "INVALID_DATE_HEADER";
                previous = null;
                midnightAlreadyApplied = false;
                open = null;
                continue;
            }
            if (TryParseGsm19TColumnMap(line, out var definition))
            {
                map = definition;
                columns = $"header:time={map.TimeIndex},mag={map.MagneticIndex},sq={map.SqIndex?.ToString(CultureInfo.InvariantCulture) ?? "none"}";
                open = null;
                continue;
            }
            if (line.StartsWith('/')) continue;
            var fields = SplitGsmFields(line);
            var active = map ?? Gsm19TColumnMap.Default;
            if (fields.Length <= active.TimeIndex || !LooksLikeGsmCompactTime(fields[active.TimeIndex])) continue;
            string rawTime = fields[active.TimeIndex];
            if (fields.Length <= active.MagneticIndex ||
                !TryParseCompactTime(rawTime, out var time, out bool midnight) ||
                !double.TryParse(fields[active.MagneticIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out double field))
            {
                malformed++;
                continue;
            }
            double? sq = null;
            if (active.SqIndex is { } idx)
            {
                if (fields.Length <= idx || !double.TryParse(fields[idx], NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                {
                    malformed++;
                    continue;
                }
                sq = parsed;
            }
            GsmSessionBoundaryKind kind = record == 0 ? GsmSessionBoundaryKind.FileStart : GsmSessionBoundaryKind.ExplicitHeader;
            bool inferred = !midnight && previous is { } before && time < before &&
                (TimeSpan.FromDays(1) + time - before).TotalSeconds <= FieldMagCoverageService.MaxInterpolationGapSeconds;
            if ((midnight && !midnightAlreadyApplied) || inferred)
            {
                if (day == DateTime.MaxValue.Date)
                {
                    day = null;
                    problem = "DATE_OUT_OF_RANGE";
                }
                else day = day?.AddDays(1);
                if (record > 0) kind = GsmSessionBoundaryKind.UtcDateRollover;
                open = null;
                midnightAlreadyApplied = true;
            }
            else if (!midnight && previous is { } last)
            {
                if (time < last)
                {
                    day = null;
                    problem = "CLOCK_ROLLBACK";
                    kind = GsmSessionBoundaryKind.ClockDiscontinuity;
                    open = null;
                }
                else if (open is not null && (time - last).TotalSeconds > FieldMagCoverageService.MaxInterpolationGapSeconds)
                {
                    kind = GsmSessionBoundaryKind.LongGap;
                    open = null;
                }
            }
            if (open is null)
            {
                open = new ClockBlock(instrument, header, kind, columns, problem);
                if (inferred) open.Flags.Add("MIDNIGHT_INFERRED");
                if (midnight) open.Flags.Add("EXPLICIT_240000");
                blocks.Add(open);
            }
            if (rawTime.Length > 14 && !open.Flags.Contains("SUBTICK_PRECISION"))
            {
                open.Flags.Add("SUBTICK_PRECISION");
                warnings.Add($"GSM-19T 第 {sourceLine} 行起有小数秒超过七位。保留原字符串，时间轴取至 0.1 微秒。");
            }
            open.Readings.Add(new(++record, sourceLine, rawTime, time, day?.Add(time), field, sq));
            previous = time;
            if (time > TimeSpan.Zero) midnightAlreadyApplied = false;
            unusedDateHeader = false;
            conflictingHeaders = false;
        }
        if (malformed > 0)
            warnings.Add($"检测到 {malformed} 条疑似 GSM-19T 数据行无法按文件列头完整解析；原文件已保留，MagOps 未自动猜测或修复这些记录");

        foreach (var device in blocks.GroupBy(b => b.Instrument.Serial))
        {
            var years = device.Select(b => b.Header.Date?.Year).OfType<int>().ToArray();
            if (years.Length > 0 && years.Max() - years.Min() >= 10)
            {
                warnings.Add("GSM-19T 文件内存在多个采集日期且跨越十年以上，疑似仪器日期重置。请分会话核实。");
                foreach (var block in device) block.Review("DATE_RESET_SUSPECTED");
                continue;
            }
            DateTime? lastVerified = null;
            int? rejectedHeader = null;
            foreach (var block in device)
            {
                if (block.Pending) continue;
                if ((rejectedHeader.HasValue && block.Header.Line == rejectedHeader) || block.First.SourceDateTime < lastVerified)
                {
                    rejectedHeader = block.Header.Line;
                    block.Review("CLOCK_ROLLBACK");
                }
                else lastVerified = block.Last.SourceDateTime;
            }
        }
        return blocks;
    }

    private static ParsedMagFile ParseBase(string path, string text, FieldMagDataRole role, string evidence)
    {
        var warnings = new List<string>();
        string fileId = ComputeGsmSourceFileStableId(text);
        var blocks = ReadBlocks(text, warnings, CancellationToken.None);
        var summaries = new List<GsmAcquisitionSession>();
        var sessions = new List<GsmSession>();
        var rows = new List<Gsm19TCanonicalSample>();
        var named = IsoDateRegex.Match(Path.GetFileName(path));
        if (named.Success && TryDateParts(named, out DateTime fileDate) &&
            blocks.Any(b => b.Header.Date.HasValue) && blocks.All(b => b.Header.Date != fileDate.Date))
            warnings.Add("GSM-19T 采集头日期与文件名日期不一致；当前仅按采集头解析，实际日期及仪器时区仍需核对。");

        foreach (var block in blocks)
        {
            var summary = block.Describe(fileId, summaries.Count + 1);
            summaries.Add(summary);
            if (summary.RequiresDateReview)
            {
                string problem = summary.TimeQualityFlags[0] switch
                {
                    "MISSING_DATE" => "缺少采集日期",
                    "INVALID_DATE_HEADER" => "采集日期无效",
                    "CONFLICTING_DATE_HEADERS" => "采集头日期冲突",
                    "CLOCK_ROLLBACK" => "时间回跳",
                    _ => "日期待核"
                };
                warnings.Add($"GSM-19T 会话 {summary.Ordinal}（原文件第 {summary.FirstSourceLine}–{summary.LastSourceLine} 行）{problem}，" +
                    $"{summary.RecordCount} 条待核，未用于日变。");
                continue;
            }
            DateTimeOffset Stamp(GsmClockReading entry) =>
                new(entry.SourceDateTime!.Value, TimeSpan.Zero);
            foreach (var entry in block.Readings)
                rows.Add(new(Stamp(entry), entry.MagneticFieldNt, entry.Sq, path, entry.SourceRecord, [])
                {
                    SourceFileStableId = fileId, SessionStableId = summary.AcquisitionSessionId, SessionOrdinal = summary.Ordinal,
                    SourceDateTime = entry.SourceDateTime, SourceLine = entry.SourceLine, RawTimeText = entry.RawTimeText,
                    InstrumentSerialNumber = summary.InstrumentSerialNumber
                });
            string detail = block.Boundary switch
            {
                GsmSessionBoundaryKind.FileStart => "source file start",
                GsmSessionBoundaryKind.LongGap => ">999s timeline gap",
                GsmSessionBoundaryKind.UtcDateRollover => "UTC date rollover",
                _ => block.Columns
            };
            sessions.Add(new GsmSession(summary.AcquisitionSessionId, fileId, path, summary.Ordinal,
                Stamp(block.First), Stamp(block.Last), summary.FirstSourceRecord, summary.LastSourceRecord,
                summary.RecordCount, block.Columns,
                [new(block.Boundary, summary.FirstSourceRecord, Stamp(block.First), detail)], "PENDING", []));
        }
        if (blocks.Count == 0) warnings.Add("未识别到 GSM-19T 的 HHMMSS.s / nT / SQ 数据记录");
        return new ParsedMagFile(path, FieldMagSensorFamily.Gsm19T, role, [], rows,
            rows.Count == 0 ? null : rows.Min(r => r.TimestampUtc), rows.Count == 0 ? null : rows.Max(r => r.TimestampUtc),
            evidence, warnings, SourceFileStableId: fileId, GsmSessions: sessions, GsmAcquisitionSessions: summaries);
    }

    /// <summary>Read one original clock block for review, including unconfirmed observations. Does not publish canonical samples.</summary>
    public static IReadOnlyList<GsmClockReading> ReadGsmSession(
        FieldMagFileScan scan, string acquisitionSessionId, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var summary = scan.GsmAcquisitionSessions.SingleOrDefault(s => s.AcquisitionSessionId == acquisitionSessionId)
            ?? throw new InvalidDataException("所选会话不属于该基站文件。");
        byte[] content = File.ReadAllBytes(scan.Path);
        if (!Convert.ToHexString(SHA256.HashData(content)).Equals(scan.SourceContentSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("基站源文件内容已变化，请重新扫描后核对会话。");
        using var stream = new MemoryStream(content, writable: false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string text = reader.ReadToEnd();
        string id = ComputeGsmSourceFileStableId(text);
        var block = ReadBlocks(text, [], token).SingleOrDefault(b => StableId(id, b.First) == acquisitionSessionId);
        if (block is null || block.Readings.Count != summary.RecordCount)
            throw new InvalidDataException("原始会话位置或记录数不匹配，请重新扫描。");
        return block.Readings;
    }
}
