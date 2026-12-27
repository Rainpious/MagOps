namespace MagOps.Infrastructure.Services;

public sealed partial class ProcessingSession
{
    // Validate both edits before scheduling any of the four runs. The row numbers are
    // always those of the source table, including invalid and subsequently masked rows.
    private string? trialSource;
    private Dictionary<string,int>? trialLines;

    public (int Protected, int Lines, int Held) CheckTrialScope(string protectedRows, string holdoutLines)
    {
        if (rows.Length == 0) throw new InvalidDataException("请先打开测点表。");
        int count = 0, end = 0;
        foreach (var range in Ranges(protectedRows, rows.Length).OrderBy(r => r.First))
        {
            count += Math.Max(0, range.Last - Math.Max(range.First - 1, end));
            end = Math.Max(range.Last, end);
        }
        if (count == 0 && !string.IsNullOrWhiteSpace(protectedRows))
            throw new InvalidDataException("请填写保护行号或区间，例如 12,40-55。");
        if (string.IsNullOrWhiteSpace(holdoutLines)) return (count, 0, 0);
        string[] names = holdoutLines.Split([',','，',';','；','\n'], StringSplitOptions.TrimEntries |
            StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length == 0) throw new InvalidDataException("请输入需要留出的原始线号。");
        if (trialLines == null || trialSource != Source.Sha256)
        {
            var index = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                string name = row.Point.LineName!;
                index[name] = index.GetValueOrDefault(name) + 1;
            }
            trialLines = index;
            trialSource = Source.Sha256;
        }
        int held = 0;
        foreach (string name in names)
        {
            if (!trialLines.TryGetValue(name, out int points))
                throw new InvalidDataException($"未找到留出测线 {name}。请核对源表的线号。");
            held += points;
        }
        if (held == rows.Length) throw new InvalidDataException("不能留出全部测线，拟合还需要其他测线。");
        return (count, names.Length, held);
    }
}
