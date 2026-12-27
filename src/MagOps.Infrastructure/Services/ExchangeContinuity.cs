using System.Globalization;

namespace MagOps.Infrastructure.Services;

/// <summary>Detect omissions from older workbench exports whose numerical segment did not split at masks.</summary>
public sealed class ExchangeContinuity
{
    private readonly int record;
    private readonly int hash;

    public ExchangeContinuity(string[] header)
    {
        int Find(string name) => Array.FindIndex(header,h => h.Trim().Equals(name,StringComparison.OrdinalIgnoreCase));
        hash = Find("MagOpsInputHash");
        record = hash >= 0 && Find("MagOpsSourceRow") >= 0 ? Find("MagOpsRecordId") : -1;
    }

    public bool Adjacent(string[] previous, string[] current)
    {
        if (record < 0) return true;
        bool Read(string[] row, out int id) =>
            int.TryParse(row[record].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
        return previous.Length > Math.Max(record,hash) && current.Length > Math.Max(record,hash)
            && !string.IsNullOrWhiteSpace(previous[hash]) && previous[hash].Trim() == current[hash].Trim()
            && Read(previous,out int a) && Read(current,out int b) && b - a == 1;
    }
}
