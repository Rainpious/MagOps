using System.Globalization;
using System.Text.RegularExpressions;

namespace MagOps.Infrastructure.Services;

public sealed partial class FieldMagDataService
{
    private const RegexOptions UavFlags = RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private static readonly Regex QuSpinTitle = new(@"^#?\s*QuSpin(?:['’]s)?\s+total[- ]field\s+magnetometer\b", UavFlags);
    // Real exports contain SN:1234Sofeware without a space. The following letter is not a word boundary.
    private static readonly Regex QuSpinSerial = new(@"\bSN\s*[:：#=]\s*(?<serial>[0-9]+)", UavFlags);
    private static readonly Regex QuSpinSoftware = new(@"(?:software|sofeware)\s+version\s*[:：]\s*(?<version>[0-9.]+)", UavFlags);
    private static readonly Regex UavClock = new(
        @"(?<date>20[0-9]{2}(?:[-./]?[0-9]{2}){2})(?<separator>T|""?[ \t,;]+""?)(?<time>[0-9]{1,2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]+)?)", UavFlags);
    private static readonly Regex UavClockZone = new(
        @"\G(?:[ \t]*[,;]?[ \t]*)(?<zone>Z|(?:UTC|GMT)(?:[ \t]*[+-][0-9]{1,2}(?::?[0-9]{2})?)?|[+-](?:[0-9]{1,2}:[0-9]{2}|[0-9]{4})|(?<=\d)[+-][0-9]{2})(?=$|[ \t,"";])",
        UavFlags);
    private static readonly Regex UavZoneDeclaration = new(
        @"^#?\s*(?:Time[ _-]*Zone|UTC[ _-]*Offset|时区)\s*[:=]\s*(?<zone>[^,;]+?)\s*$", UavFlags);
    private static readonly Regex UavZoneInClockHeader = new(
        @"\b(?:UTC|GMT)[ \t]*[+-][0-9]{1,2}(?::?[0-9]{2})?(?![0-9])", UavFlags);

    private static bool TryOffset(string token, out int minutes)
    {
        minutes = 0;
        var text = token.AsSpan().Trim();
        if (text.Equals("Z", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.StartsWith("UTC", StringComparison.OrdinalIgnoreCase) || text.StartsWith("GMT", StringComparison.OrdinalIgnoreCase))
        {
            text = text[3..].Trim();
            if (text.IsEmpty) return true;
        }
        if (text.Length < 2 || text[0] is not ('+' or '-')) return false;
        int sign = text[0] == '-' ? -1 : 1;
        text = text[1..];
        int h, m = 0, colon = text.IndexOf(':');
        int width = colon >= 0 ? colon : text.Length > 2 ? text.Length - 2 : text.Length;
        if (width is < 1 or > 2 || !int.TryParse(text[..width], NumberStyles.None, CultureInfo.InvariantCulture, out h)) return false;
        if (width < text.Length)
        {
            var suffix = text[(width + (colon >= 0 ? 1 : 0))..];
            if (suffix.Length != 2 || !int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out m)) return false;
        }
        if (m > 59 || h > 14 || (h == 14 && m != 0)) return false;
        minutes = sign * (h * 60 + m);
        return true;
    }

    // Parse a clock, never a duration. TimeSpan.TryParse("24:01:02") can mean 24 days plus one hour.
    private static bool TryUavClock(ReadOnlySpan<char> date, ReadOnlySpan<char> time, out DateTime result)
    {
        result = default;
        ReadOnlySpan<char> format = date.Length == 8 ? "yyyyMMdd" : date[4] switch
        {
            '-' => "yyyy-MM-dd", '/' => "yyyy/MM/dd", '.' => "yyyy.MM.dd", _ => ""
        };
        if (format.IsEmpty || !DateOnly.TryParseExact(date, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return false;
        int digit = time.IndexOf('.');
        var clock = digit < 0 ? time : time[..digit];
        if (!TimeOnly.TryParseExact(clock, clock.Length == 7 ? "H:mm:ss" : "HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        int ticks = 0;
        if (digit >= 0)
        {
            var fraction = time[(digit + 1)..];
            if (fraction.Length > 7 && fraction[7..].IndexOfAnyExcept('0') >= 0) return false;
            for (int i = 0; i < 7; i++) ticks = ticks * 10 + (i < fraction.Length ? fraction[i] - '0' : 0);
        }
        result = day.ToDateTime(parsed, DateTimeKind.Unspecified).AddTicks(ticks);
        return true;
    }

    private sealed record ClockBasis(FieldMagTimeReferenceStatus Status, string Basis, int? Offset, string Evidence);

    private sealed class UavHeaders
    {
        public HeaderMap Map { get; private set; } = HeaderMap.From(null);
        public int PayloadIndex { get; private set; }
        public string Serial { get; private set; } = "";
        public string Software { get; private set; } = "";
        public int? InstrumentLine { get; private set; }
        public int? ColumnLine { get; private set; }
        public bool DifferentDevices { get; private set; }
        private bool _utcFields, _ordinaryFields, _gps, _local, _unmarked, _conflicting, _nonIsoOffset;
        private int? _declaration, _offset;

        private void Declare(string zone)
        {
            if (!TryOffset(zone, out int minutes)) { _local = true; return; }
            if (_declaration is { } previous && previous != minutes) _conflicting = true;
            _declaration = minutes;
        }

        public void Read(string line, int number)
        {
            if (QuSpinTitle.IsMatch(line))
            {
                string serial = QuSpinSerial.Match(line).Groups["serial"].Value;
                if (Serial.Length > 0 && serial.Length > 0 && !serial.Equals(Serial, StringComparison.Ordinal))
                    DifferentDevices = true;
                InstrumentLine ??= number;
                if (serial.Length > 0) Serial = serial;
                Software = QuSpinSoftware.Match(line).Groups["version"].Value;
                return;
            }
            var marker = UavZoneDeclaration.Match(line);
            if (marker.Success)
            {
                Declare(marker.Groups["zone"].Value);
                return;
            }
            if (!line.Contains("time", StringComparison.OrdinalIgnoreCase) && !line.Contains("时间", StringComparison.Ordinal)) return;
            var zones = UavZoneInClockHeader.Matches(line);
            string names = zones.Count == 0 ? line : UavZoneInClockHeader.Replace(line, "");
            names = names.TrimStart('#', ' ');
            var map = HeaderMap.From(names);
            if (map.MagIndex < 0 || map.LongitudeIndex < 0 || map.LatitudeIndex < 0) return;
            string[] tokens = SplitUavSegment(names, map.Delimiter).Select(NormalizeToken).ToArray();
            int first = Array.FindIndex(tokens, t => t is "utcdata" or "utcdate" or "date" or "日期" or
                "timestamputc" or "timestamp" or "datetime" or "localdate");
            // Do not promote prose mentioning example UTC column names into a clock declaration.
            if (first < 0 || tokens.Take(first).Any(t => t is not ("id" or "index" or "no" or "record" or "line" or "序号"))) return;
            string label = tokens[first];
            bool combined = label is "timestamp" or "timestamputc" or "datetime";
            int timeIndex = first + (combined ? 0 : 1);
            if (timeIndex >= tokens.Length) return;
            string time = tokens[timeIndex];
            if (!combined && time is not ("utctime" or "time" or "时间" or "gpstime" or "localtime")) return;
            foreach (Match zone in zones) Declare(zone.Value);
            bool utc = label == "timestamputc" || ((label is "utcdata" or "utcdate") && time == "utctime");
            _utcFields |= utc;
            _ordinaryFields |= !utc;
            _gps |= time == "gpstime";
            _local |= label == "localdate" || time == "localtime";
            Map = map;
            PayloadIndex = timeIndex + 1;
            ColumnLine ??= number;
        }

        public void Observe(int? offset, bool iso)
        {
            if (!offset.HasValue)
            {
                _unmarked = true;
                return;
            }
            if (_offset.HasValue && _offset != offset) _conflicting = true;
            _offset = offset;
            if (offset != 0 && !iso) _nonIsoOffset = true;
        }

        public ClockBasis Resolve()
        {
            int? stated = _utcFields ? 0 : _declaration;
            if (_conflicting || (_utcFields && (_ordinaryFields || _declaration is not (null or 0))) ||
                ((_gps || _local) && (stated.HasValue || _offset.HasValue)) ||
                (stated.HasValue && _offset.HasValue && stated != _offset) ||
                (_unmarked && _offset.HasValue && !stated.HasValue))
                return new(FieldMagTimeReferenceStatus.Conflicting, "Conflicting", null, "机载表头、时区声明或记录偏移互相冲突，整份待核");
            if (stated == 0 || _offset == 0)
                return new(FieldMagTimeReferenceStatus.ExplicitUtc, "UTC", 0,
                    _utcFields ? "明确 UTC 日期时间列" : "明确的 UTC 零偏移");
            if (_offset.HasValue && !_nonIsoOffset && !_unmarked)
                return new(FieldMagTimeReferenceStatus.ExplicitUtc, "ExplicitOffset", _offset,
                    $"全部记录带明确 ISO 偏移，已按源时间减 {_offset} 分钟换算 UTC");
            string basis = _gps ? "GPS" : _local ? "Local" : _declaration.HasValue || _offset.HasValue ? "UnresolvedOffset" : "Unknown";
            return new(FieldMagTimeReferenceStatus.Unverified, basis, _declaration ?? _offset,
                "机载时基未核实，旧版零偏移仅作兼容，不作为自动授时参照");
        }
    }
}
