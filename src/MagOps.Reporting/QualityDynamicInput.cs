using System.Globalization;
using System.Text.RegularExpressions;
using MagOps.Core.Analysis;

namespace MagOps.Reporting;

// The independent tool can also read header names chosen by the operator.
// Explicit processing stages and non-nT units cannot be overridden by an nT checkbox.
internal static class QualityDynamicInput
{
    internal readonly record struct Channel(bool Raw, bool Alias, bool Probe, bool ExplicitNt, bool WrongUnit, bool Derived);

    private static readonly Regex Processed = new(
        @"^(?:dT(?:gz)?(?:$|[\s_/（(【\[])|rigai|miclev|Rmi|RoverBaseDifference|Base(?:Tmi|Used|Reference)|Igrf|Tmi(?!RawNt|$)|T0$|Tof$)|Grid|Resampl|Microlev|Levelled|Leveled|Corrected|Filtered|Cleaned|回采|反采|格网|网格|站差|日变|调平|改正|清洗|清理|滤波|汉宁|磁异常",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Historical point-by-point and station summary exports may sit beside MagRaw.
    // Restrict the statistic suffixes to known magnetic families, preserving named probes.
    private static readonly Regex NonObservation = new(
        @"^(?:(?:MagRaw|RawMagNt|TmiRawNt|MagDiu|dTgz|Grad)[ _-]?(?:Mean|Med|Median|SD|StdDev|Range|Min|Max)|MagDiurnal|DiuCorr|InstCorr|BaseMag|BaseRef|Gradient|MagBackEst|MagMeanDiff|MagBack)(?:Nt)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static Channel Describe(string header)
    {
        string text = MagneticUnitText.ForParsing(header.Trim().TrimStart('\uFEFF'));
        var (name, nt, wrong) = MagneticUnitText.FieldSuffix(text);
        string stem = name.ToLowerInvariant();
        bool raw = stem is "rawmagnt" or "tmirawnt" or "magraw" or "原始观测" or "原始磁场" or "原始磁场nt" or "原始磁通道";
        bool probe = stem.StartsWith("rawmagnt_", StringComparison.Ordinal) || stem.StartsWith("tmirawnt_", StringComparison.Ordinal);
        bool validUnit = !wrong;
        return new(raw, raw || stem == "mag", probe,
            validUnit && (nt || stem is "rawmagnt" or "tmirawnt" or "magnt" or "原始磁场nt" or "磁场nt"),
            !validUnit, NonObservation.IsMatch(stem) || Processed.IsMatch(stem) || Processed.IsMatch(text));
    }

    internal static void CheckMagnetic(TextTable table, QualityCheckRequest request)
    {
        string[] names = table.Headers;
        int selected = request.Columns.Magnetic!.Value;
        var aliases = CheckHeader(names, selected);
        if (aliases.Length < 2) return;

        CheckAliases(table, request, aliases);
    }

    // Called after verifying the source path and hash. Older results may predate
    // column mapping. Never infer a missing index from a preferred header name.
    internal static void CheckReportChannel(QualityCheckResult result)
    {
        if (!result.Metrics.Any(m => m.Metric == "DYNAMIC" && m.Value.HasValue) &&
            !result.DynamicLines.Any(line => line.SvNt.HasValue)) return;
        if (result.Request.Columns?.Magnetic is not int selected)
        {
            if (result.LineBatchId != null)
                throw new InvalidDataException("动态噪声批次缺少原始磁场列号，请重新验算。");
            return;
        }
        var header = MagOps.Core.Routes.DelimitedTextReader.ReadHeader(result.Request.SourcePath);
        CheckHeader(header, selected);
    }

    private static int[] CheckHeader(string[] names, int selected)
    {
        if ((uint)selected >= (uint)names.Length)
            throw new InvalidDataException("原始磁场列号超出来源表范围，请重新验算。");
        var descriptions = names.Select(Describe).ToArray();
        if (descriptions[selected].Derived)
            throw new InvalidDataException($"动态噪声需要逐次观测的原始总场。请重新选列，不能使用“{names[selected]}”这样的处理成果、基站值、梯度或统计量。");
        var aliases = Enumerable.Range(0, names.Length).Where(i => descriptions[i].Alias).ToArray();
        foreach (int i in aliases.Append(selected))
            if (descriptions[i].WrongUnit)
                throw new InvalidDataException($"“{names[i]}”的单位与 nT 不符。请核实并在副本中换算，不能仅勾选单位确认。");
        return aliases;
    }

    private static void CheckAliases(TextTable table, QualityCheckRequest request, int[] aliases)
    {
        var names = table.Headers;
        // Distinct named probes (RawMagNt_A, RawMagNt_B) are selected manually,
        // not equated. Only aliases of the same raw observation must match.
        for (int index = request.FirstRecord - 1; index < Math.Min(request.LastRecord ?? int.MaxValue, table.Rows.Count); index++)
        {
            var row = table.Rows[index];
            if (row.Length != names.Length) continue; // malformed rows already break every overlapping window
            string a = row[aliases[0]].Trim();
            for (int k = 1; k < aliases.Length; k++)
            {
                string b = row[aliases[k]].Trim();
                if (a == b || double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                    double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out double y) && double.IsFinite(x) && x == y)
                    continue;
                throw new InvalidDataException($"第 {index + 1} 条数据中原始磁场列“{names[aliases[0]]}”与“{names[aliases[k]]}”冲突，请核实通道。");
            }
        }
    }
}
