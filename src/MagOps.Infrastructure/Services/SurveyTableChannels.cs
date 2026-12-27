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

    // Some Oasis exports carry an entire placeholder Line=D0 beside the assigned L.
    // Inspect only ambiguous legacy tables. Never infer the choice from the first row.
    internal static int ResolveLegacyLine(string path, string[] header, int preferred, CancellationToken token)
    {
        static bool Legacy(string name) => name.Trim().Equals("Line", StringComparison.OrdinalIgnoreCase)
            || name.Trim().Equals("L", StringComparison.OrdinalIgnoreCase);
        if (preferred < 0 || !Legacy(header[preferred])) return preferred;
        int[] candidates = Enumerable.Range(0, header.Length).Where(i => Legacy(header[i])).ToArray();
        if (candidates.Length < 2) return preferred;
        using var file = File.OpenRead(path);
        using Stream stream = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress) : file;
        using var parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(stream, System.Text.Encoding.UTF8, true);
        parser.SetDelimiters(",");
        if (!(parser.ReadFields() ?? []).Select(x => x.Trim()).SequenceEqual(header.Select(x => x.Trim())))
            throw new InvalidDataException("检查线号时表头发生变化，请重新打开。");
        IEnumerable<(long, string[])> Records()
        {
            while (!parser.EndOfData)
            {
                token.ThrowIfCancellationRequested();
                yield return (parser.LineNumber, parser.ReadFields()!);
            }
        }
        return LegacySurveyLines.Resolve(header, preferred, candidates, Records());
    }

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
