using System.Security.Cryptography;
using System.Text;

namespace MagOps.Infrastructure.Services;

public sealed partial class FieldMagDataService
{
    internal static string UavSessionId(string sha256) => "uav-session-" + sha256.ToLowerInvariant();

    /// <summary>
    /// Re-read one fingerprint-verified UAV source in acquisition order. Includes invalid clocks, pending
    /// records and repeats, without copying their raw data into every project or cache manifest.
    /// </summary>
    public static IReadOnlyList<UavClockReading> ReadUavSession(FieldMagFileScan scan, CancellationToken token = default)
        => ReadUavRecords(scan, null, token);

    internal static IReadOnlyList<UavClockReading> ReadUavRecords(FieldMagFileScan scan,
        IReadOnlySet<int>? requested, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(scan);
        token.ThrowIfCancellationRequested();
        if (scan.SensorFamily != FieldMagSensorFamily.UavOpticalPump || scan.UavAcquisitionSession is not { } summary ||
            summary.AcquisitionSessionId != UavSessionId(scan.SourceContentSha256))
            throw new InvalidDataException("该机载来源缺少匹配的时钟索引，请重新扫描。");
        byte[] content = File.ReadAllBytes(scan.Path);
        token.ThrowIfCancellationRequested();
        string hash = Convert.ToHexString(SHA256.HashData(content));
        if (!hash.Equals(scan.SourceContentSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("机载源文件已变化，请重新扫描后核对。");
        using var stream = new MemoryStream(content, writable: false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var readings = new List<UavClockReading>();
        var parsed = ParseUav(scan.Path, reader.ReadToEnd(), hash, scan.DataRole, scan.Evidence, readings, token, requested);
        if (parsed.UavAcquisitionSession?.RawRecordCount != summary.RawRecordCount ||
            (requested == null && readings.Count != summary.RawRecordCount))
            throw new InvalidDataException("原始记录数与扫描索引不符，请重新扫描。");
        token.ThrowIfCancellationRequested();
        return readings;
    }

    public static IReadOnlyList<UavClockReading> ReadStaticOptical(string path)
    {
        var rows = new List<UavClockReading>();
        ParseUav(path, File.ReadAllText(path), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
            FieldMagDataRole.Raw, "Static", rows);
        return rows;
    }

    private static ParsedMagFile ParseUav(string path, string text, string sha256, FieldMagDataRole role, string evidence,
        List<UavClockReading>? readings = null, CancellationToken token = default, IReadOnlySet<int>? requested = null)
    {
        var rows = new List<UavMagCanonicalSample>();
        var warnings = new List<string>();
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var header = new UavHeaders();
        var seconds = new Dictionary<long, int>();
        // Only the on-demand audit view needs raw duplicate links. Normal ingestion already compares
        // complete measurement keys in BuildCanonicalUav.
        var previousKeys = readings == null ? null : new Dictionary<string, int>(StringComparer.Ordinal);
        int sourceLine = 0, sourceRecord = 0, malformed = 0, merged = 0, missingStatus = 0, zero = 0, zeroSignal = 0;
        int? firstInvalidLine = null;
        DateTime? firstClock = null, previousClock = null;
        bool whole = true;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            if ((++sourceLine & 1023) == 0) token.ThrowIfCancellationRequested();
            var first = line.AsSpan().TrimStart();
            if (first.IsEmpty) continue;
            if (first[0] == '#' || char.IsLetter(first[0]))
            {
                // A software release date or an example timestamp in a note is not a measurement.
                header.Read(line.Trim(), sourceLine);
                continue;
            }
            var match = UavClock.Match(line);
            if (!match.Success)
            {
                header.Read(line.Trim(), sourceLine);
                continue;
            }
            int within = 0;
            while (match.Success)
            {
                if ((++sourceRecord & 2047) == 0) token.ThrowIfCancellationRequested();
                var next = match.NextMatch();
                int end = next.Success ? next.Index : line.Length;
                bool ambiguous = (match.Index > 0 && char.IsAsciiDigit(line[match.Index - 1])) ||
                    (next.Success && char.IsAsciiDigit(line[next.Index - 1]));
                int after = match.Index + match.Length;
                var zone = UavClockZone.Match(line, after);
                bool marked = zone.Success && zone.Index + zone.Length <= end;
                string rawZone = marked ? zone.Groups["zone"].Value : "";
                if (marked) after += zone.Length;
                int? offset = null;
                bool validZone = true;
                if (marked)
                {
                    if (TryOffset(rawZone, out int number)) offset = number;
                    else validZone = false;
                }
                bool iso = match.Groups["separator"].ValueSpan.Equals("T", StringComparison.OrdinalIgnoreCase);
                var date = match.Groups["date"].ValueSpan;
                var time = match.Groups["time"].ValueSpan;
                int dot = time.IndexOf('.');
                whole &= dot < 0;
                bool validTime = TryUavClock(date, time, out var clock);
                int ordinal = 0;
                var detail = readings == null ? null : new List<string>();
                if (validTime)
                {
                    long key = clock.Ticks / TimeSpan.TicksPerSecond;
                    seconds[key] = ordinal = seconds.GetValueOrDefault(key) + 1;
                    if (previousClock > clock)
                    {
                        flags.Add("SOURCE_CLOCK_ROLLBACK");
                        detail?.Add("SOURCE_CLOCK_ROLLBACK");
                    }
                    firstClock ??= clock;
                    previousClock = clock;
                }

                // Remove the clock and any attached or separate UTC offset before indexing measurement
                // columns. Keep empty CSV columns intact. The normal QuSpin format uses whitespace.
                var body = line.AsSpan(after, end - after);
                if (!body.IsEmpty && body[0] == '"') body = body[1..];
                if (!body.IsEmpty && body[0] is ',' or ';' or '\t') body = body[1..];
                var map = header.Map;
                string[] fields = SplitUavSegment(body.ToString(), map.Delimiter);
                int start = header.PayloadIndex;
                double? lon = FieldNumber(fields, map.LongitudeIndex, start);
                double? lat = FieldNumber(fields, map.LatitudeIndex, start);
                if (requested != null && (lon == 0 || lat == 0)) detail?.Add("ZERO_COORDINATE_FIELD");
                if (!IsLonLat(lon, lat)) (lon, lat) = InferLonLat(fields);
                double? mag = FieldNumber(fields, map.MagIndex, start) ?? InferMagneticField(fields);
                double? signal = FieldNumber(fields, map.SignalIndex, start);
                bool useGpsSta = map.GpsStatusIndex < 0 && map.GpsStaAliasIndex >= 0;
                string gpsStatus = FieldText(fields, useGpsSta ? map.GpsStaAliasIndex : map.GpsStatusIndex, start);
                string status = FieldText(fields, map.SensorStatusIndex, start);
                if (string.IsNullOrWhiteSpace(status)) status = InferSensorStatus(fields);
                if (status.Length == 0)
                {
                    missingStatus++;
                    detail?.Add("MISSING_SENSOR_STATUS");
                }
                if (signal == 0) zeroSignal++;
                if (mag == 0 && !status.Equals("F", StringComparison.OrdinalIgnoreCase) &&
                    !status.Equals("FAIL", StringComparison.OrdinalIgnoreCase))
                {
                    zero++;
                    detail?.Add("SUSPICIOUS_ZERO_MAG");
                }

                int? duplicateOf = null;
                DateTimeOffset? stamp = null;
                if (!validTime || !validZone || ambiguous)
                {
                    malformed++;
                    firstInvalidLine ??= sourceLine;
                    if (ambiguous) flags.Add("AMBIGUOUS_RECORD_BOUNDARY");
                    detail?.Add(ambiguous ? "AMBIGUOUS_RECORD_BOUNDARY" :
                        validTime ? "INVALID_SOURCE_OFFSET" : "INVALID_SOURCE_CLOCK");
                }
                else
                {
                    header.Observe(offset, iso);
                    // For compatibility the legacy unverified series retains zero offset. An explicit,
                    // complete ISO timestamp is the only non-zero conversion made here. If any declarations
                    // contradict it, the whole file is quarantined below, never exposed as canonical UTC.
                    stamp = new DateTimeOffset(clock, TimeSpan.FromMinutes(iso ? offset ?? 0 : 0)).ToUniversalTime();
                    var row = new UavMagCanonicalSample(stamp.Value, lon, lat,
                        FieldNumber(fields, map.AltitudeIndex, start), FieldNumber(fields, map.LaserAltitudeIndex, start),
                        mag, signal, gpsStatus, FieldInteger(fields, map.SatellitesIndex, start),
                        status, path, sourceRecord, []) { UsesGpsStaAlias = useGpsSta };
                    if (previousKeys == null) rows.Add(row);
                    else
                    {
                        string key = UavExactKey(row);
                        if (!previousKeys.TryAdd(key, sourceRecord))
                        {
                            duplicateOf = previousKeys[key];
                            detail!.Add("EXACT_REPEAT");
                        }
                    }
                }
                within++;
                if (readings != null && (requested == null || requested.Contains(sourceRecord)))
                {
                    if (within > 1 || next.Success) detail!.Add("MULTIPLE_RECORDS_ON_LINE");
                    readings.Add(new(sourceRecord, sourceLine, match.Index + 1, within, ordinal, date.ToString(),
                        time.ToString(), rawZone, validTime ? clock : null,
                        dot < 0 ? 1000d : 1000d * Math.Pow(10, -(time.Length - dot - 1)), offset, stamp,
                        mag, signal, status, duplicateOf, detail!.ToArray()) { GpsStatus = gpsStatus });
                }
                match = next;
            }
            if (within > 1) merged++;
        }

        var basis = header.Resolve();
        bool conflict = basis.Status == FieldMagTimeReferenceStatus.Conflicting;
        if (conflict) rows.Clear();
        else if (basis.Status == FieldMagTimeReferenceStatus.Unverified && header.Map.Delimiter != ',')
        {
            // Before clock-aware import, an unmarked whitespace table yielded time placeholders only.
            // The audit reader can now recover its measurement fields. Do not silently introduce them
            // into production or progress tracking until the reference clock is established.
            for (int i = 0; i < rows.Count; i++)
                rows[i] = new(rows[i].TimestampUtc, null, null, null, null, null, null,
                    "", null, "", path, rows[i].SourceRecord, []);
        }
        if (basis.Status != FieldMagTimeReferenceStatus.ExplicitUtc)
        {
            flags.Add(conflict ? "CONFLICTING_TIME_BASIS" : "UNVERIFIED_TIME_BASIS");
            warnings.Add(basis.Evidence);
        }
        if (readings != null)
        {
            for (int i = 0; i < readings.Count; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                var original = readings[i];
                IReadOnlyList<string> quality = original.TimeQualityFlags;
                if (basis.Status != FieldMagTimeReferenceStatus.ExplicitUtc)
                    quality = [.. quality, conflict ? "CONFLICTING_TIME_BASIS" : "UNVERIFIED_TIME_BASIS"];
                readings[i] = original with
                {
                    SourceUtcOffsetMinutes = original.SourceUtcOffsetMinutes ?? basis.Offset,
                    TimestampUtc = basis.Status == FieldMagTimeReferenceStatus.ExplicitUtc ? original.TimestampUtc : null,
                    TimeQualityFlags = quality
                };
            }
        }
        if (sourceRecord == 0) warnings.Add("未识别到机载日期与时刻，暂不能进入规范机载数据集。");
        if (header.DifferentDevices)
        {
            flags.Add("MULTIPLE_INSTRUMENTS");
            warnings.Add("同文件有不同设备序列号，请按原记录核对，当前不指定单一设备。");
        }
        if (malformed != 0)
        {
            flags.Add("INVALID_SOURCE_TIME");
            warnings.Add($"机载日期、时刻、偏移或记录边界需复核 {malformed} 条，首处在第 {firstInvalidLine} 行，已逐条隔离。");
        }
        if (merged != 0)
        {
            flags.Add("MULTIPLE_RECORDS_ON_LINE");
            warnings.Add($"采用 record-level 时间戳提取，{merged} 个物理行含多条机载记录，已按源顺序保留。");
        }
        if (zero > 0)
        {
            flags.Add("SUSPICIOUS_ZERO_MAG");
            warnings.Add($"机载磁场为零且状态未明确失败 {zero} 条，保留原记录及现有日变口径，请核实启动段。");
        }
        if (flags.Contains("SOURCE_CLOCK_ROLLBACK"))
            warnings.Add("机载源时刻有回跳，按原始行序留证，未推算日期或补写采样时间。");
        if (rows.Count != 0 && rows.All(x => !x.Longitude.HasValue || !x.Latitude.HasValue))
            warnings.Add("已恢复时间记录，但未识别到有效经纬度列。");
        int tied = seconds.Values.Where(n => n > 1).Sum();
        if (whole && tied > 0) flags.Add("MULTIPLE_RECORDS_PER_WHOLE_SECOND");
        var session = new UavAcquisitionSession(UavSessionId(sha256), header.InstrumentLine.HasValue ? "QuSpin" : "",
            header.DifferentDevices ? "" : header.Serial, header.DifferentDevices ? "" : header.Software,
            header.InstrumentLine, header.ColumnLine, basis.Basis, basis.Offset, basis.Status, basis.Evidence,
            sourceRecord, 0, malformed, conflict ? sourceRecord : malformed, 0, tied, zero, merged, flags.ToArray())
        {
            WholeSecondOnly = sourceRecord > 0 && whole,
            MissingSensorStatusCount = missingStatus,
            ZeroSignalCount = zeroSignal,
            FirstSourceDateTime = firstClock,
            LastSourceDateTime = previousClock
        };
        return new ParsedMagFile(path, FieldMagSensorFamily.UavOpticalPump, role, rows, [],
            rows.Count == 0 ? null : rows.Min(r => r.TimestampUtc), rows.Count == 0 ? null : rows.Max(r => r.TimestampUtc),
            evidence, warnings, UavAcquisitionSession: session);
    }
}
