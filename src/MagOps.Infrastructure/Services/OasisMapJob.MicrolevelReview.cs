using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MagOps.Infrastructure.Services;

public static partial class OasisMapJob
{
    internal const string MicrolevelReviewFile = "microlevel-review.csv";

    internal const string MicrolevelIndexFile = "microlevel-samples.csv";

    private static void WriteMicrolevelIndex(string dir, OasisSurveyInput survey, CancellationToken token)
    {
        if (survey.InputRows is not { } rows) return;
        using var csv = new StreamWriter(Path.Combine(dir,MicrolevelIndexFile),false,new UTF8Encoding(false));
        csv.WriteLine("SampleId,InputCsvRow,OasisLine");
        int index = 0;
        long prior = 1;
        for (int j=0; j<survey.Lines.Count; j++)
        {
            foreach (var point in survey.Lines[j].Points)
            {
                token.ThrowIfCancellationRequested();
                if (index >= rows.Count || rows[index] <= prior)
                    throw new InvalidDataException("微调平输入行索引缺失、重复或逆序。");
                prior = rows[index++];
                csv.WriteLine(FormattableString.Invariant($"{index},{prior},{j+1}"));
            }
        }
        if (index != rows.Count) throw new InvalidDataException("微调平有效行与输入行索引不一致。");
    }

    // Read the actual native line widths. Never infer them from a nominal sampling rate.
    private static Dictionary<int,int> NativeWidths(string path, CancellationToken token)
    {
        var result = new Dictionary<int,int>();
        if (!File.Exists(path)) return result;
        try
        {
            foreach (string row in File.ReadLines(path))
            {
                token.ThrowIfCancellationRequested();
                var m = Regex.Match(row, @"^\s*iWidth:\s*(\d+)\s+rDist\s*:\s*\S+\s+L(\d+)\s*$");
                if (!m.Success || !int.TryParse(m.Groups[2].Value,out int line)) continue;
                if (!int.TryParse(m.Groups[1].Value,out int width) || !result.TryAdd(line,width))
                    result[line] = 0;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { result.Clear(); }
        return result;
    }

    private static string ReviewMicrolevel(string dir, OasisSurveyInput survey, double[] correction,
        double[] noise, CancellationToken token)
    {
        var widths = NativeWidths(Path.Combine(dir,"miclev_info.log"),token);
        using var csv = new StreamWriter(Path.Combine(dir,MicrolevelReviewFile),false,new UTF8Encoding(true));
        csv.WriteLine("OasisLine,LineName,Pass,LineTaskId,FirstSampleId,LastSampleId,Points,DistanceM,iWidth,FourWidths,LengthScreen,DirectNoisePoints,ZeroCorrectionPoints,OtherPoints,MinCorrectionNt,MaxCorrectionNt,MaxAdjacentChangeNt,MaxChangeAtSampleId");
        int offset = 0, shortCount = 0, boundaryCount = 0, unknown = 0, directCount = 0;
        static string Quote(string text) => "\"" + text.Replace("\"","\"\"") + "\"";
        for (int j=0; j<survey.Lines.Count; ++j)
        {
            var line = survey.Lines[j];
            int count = line.Points.Count;
            if (count == 0) continue;
            int width = widths.GetValueOrDefault(j+1);
            // Native widths may exceed the sample count on lines with uneven point spacing.
            bool known = width > 0;
            // Oasis 7.3 Field controls still showed direct/zero correction at exactly four widths.
            // This is a length warning only. Actual corrections are audited independently below.
            string screen = !known ? "宽度未知" : count < 4L*width ? "不足四倍窗口" :
                count == 4L*width ? "恰为四倍窗口（临界）" : "超过四倍窗口";
            if (!known) unknown++;
            else if (count < 4L*width) shortCount++;
            else if (count == 4L*width) boundaryCount++;
            double min = correction[offset], max = min, jump = 0, distance = 0;
            int direct = 0, zero = 0, jumpId = 0;
            for (int i=0; i<count; ++i)
            {
                token.ThrowIfCancellationRequested();
                int id = offset+i;
                double c = correction[id];
                min = Math.Min(min,c);
                max = Math.Max(max,c);
                if (Math.Abs(c) <= 1e-5) zero++;
                else if (Math.Abs(c+noise[id]) <= 1e-5) direct++;
                if (i == 0) continue;
                var a = line.Points[i-1]; var b = line.Points[i];
                distance += double.Hypot(b.X-a.X,b.Y-a.Y);
                double delta = Math.Abs(c-correction[id-1]);
                if (delta > jump) { jump = delta; jumpId = id+1; }
            }
            int other = count-direct-zero;
            if (direct > 0 && other == 0) directCount++;
            csv.WriteLine(string.Join(",", j+1,Quote(line.Name),Quote(line.Pass),Quote(line.TaskId),
                offset+1,offset+count,count,F(distance),known ? width.ToString(CultureInfo.InvariantCulture) : "",
                known ? (4L*width).ToString(CultureInfo.InvariantCulture) : "",screen,direct,zero,other,
                F(min),F(max),F(jump),jumpId == 0 ? "" : jumpId.ToString(CultureInfo.InvariantCulture)));
            offset += count;
        }
        return $"不足四倍窗口 {shortCount} 段，恰为四倍窗口（临界）{boundaryCount} 段，宽度未知 {unknown} 段，非零改正均等于负噪声 {directCount} 段。仅供复核，详见 {MicrolevelReviewFile}";
    }
}
