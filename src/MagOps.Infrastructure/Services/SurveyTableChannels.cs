namespace MagOps.Infrastructure.Services;

internal static class SurveyTableChannels
{
    public static readonly string[] Line = ["LineName", "Line", "L", "测线号", "线号"];
    public static readonly string[] Date = ["DateUtc", "UTCData", "UTCDate", "Date", "日期"];
    public static readonly string[] Time = ["TimeUtc", "UTCTime", "Time", "时间"];
    public static readonly string[] Longitude = ["Longitude", "Lon", "经度"];
    public static readonly string[] Latitude = ["Latitude", "Lat", "纬度"];
    public static readonly string[] Altitude = ["AltitudeM", "Altitude", "海拔", "高程"];
    public static readonly string[] RawMag = ["RawMagNt", "MagRaw", "Mag", "原始观测"];
    public static readonly string[] Rigai = ["rigai"];

    // Names are ordered by precedence. Preserve the last occurrence of a canonical
    // channel, as older Oasis tables can contain duplicate columns.
    public static int Find(string[] header, params string[] names)
    {
        foreach (string name in names)
        {
            int column = Array.FindLastIndex(header, value => value.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
            if (column >= 0) return column;
        }
        return -1;
    }
}
