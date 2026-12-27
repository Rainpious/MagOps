using MagOps.Core.Analysis;

namespace MagOps.Infrastructure.Services;

public static class LegacySurveyLines
{
    public static bool IsLegacy(string name) => name.Trim().ToLowerInvariant() is "line" or "l";

    public static int Resolve(TextTable table)
    {
        var header = table.Headers;
        int preferred = SurveyTableChannels.Find(header, "Line", "L");
        int[] candidates = Enumerable.Range(0, header.Length).Where(i => IsLegacy(header[i])).ToArray();
        return candidates.Length < 2 ? preferred :
            Resolve(header, preferred, candidates, table.Rows.Select((row,i) => ((long)i+2,row)));
    }

    internal static int Resolve(string[] header, int preferred, int[] candidates,
        IEnumerable<(long Number, string[] Row)> rows)
    {
        var assigned = new HashSet<int>();
        var differences = new Dictionary<(int, int), long>();
        foreach (var (number,row) in rows)
        {
            if (row.Length != header.Length) throw new InvalidDataException($"第 {number} 行列数与表头不符。");
            for (int k = 0; k < candidates.Length; k++)
            {
                int a = candidates[k];
                string value = row[a].Trim();
                if (value is not ("" or "D0")) assigned.Add(a);
                for (int l = 0; l < k; l++)
                {
                    int b = candidates[l];
                    if (value != row[b].Trim()) differences.TryAdd((a, b), number);
                }
            }
        }
        foreach (var ((a, b), number) in differences)
            if (assigned.Contains(a) && assigned.Contains(b))
                throw new InvalidDataException($"第 {number} 行的线号列 {header[b]}（第 {b+1} 列）与 {header[a]}（第 {a+1} 列）互相冲突。请核实后在副本中明确线号。");
        return assigned.Count == 0 || assigned.Contains(preferred) ? preferred : candidates.Last(assigned.Contains);
    }
}
