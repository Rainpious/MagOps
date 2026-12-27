using System.Globalization;

namespace MagOps.Infrastructure.Services;

// Only the magnetic readers use this mapping. Keep the actual CSV headings in the
// audit trail, including the user's spelling of a unit. Never rescale by guessing.
internal sealed class SurveyMagneticColumns
{
    internal static readonly string[] Raw = [.. SurveyTableChannels.RawMag, "TmiRawNt"];
    internal static readonly string[] Main = ["dT","dTgz","rigai","RmiFinalNt","RmiMicrolevelledNt",
        "RmiPreLevelNt","RmiIgrfCorrectedNt","RoverBaseDifferenceNt","TmiDiurnalCorrectedNt","GridSampledRmiNt","miclev"];
    internal static readonly string[] Other = ["RmiCleanedNt","RmiLevelledNt","RmiHeadingCorrectedNt","MagneticField",
        "异常","磁异常","TmiCleanedNt","TmiRawNt","TMI",..SurveyTableChannels.RawMag];
    private static readonly HashSet<string> Angles = new(["Inc","Dec","IgrfInclinationDeg","IgrfDeclinationDeg"],StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Known = new(Main.Concat(Other).Concat(Angles).Concat(["Tof","IgrfTotalFieldNt"]), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> AlternateUnits = new(["T","mT","uT","µT","μT","pT","G","mG","高斯","微特","rad","弧度"],StringComparer.OrdinalIgnoreCase);
    private static readonly string[] Markers = ["回采","网格采样","重采样","成品","汉宁","清洗","面积开闭","格网反采",
        "格网回采","grid_sample","gridsampled","grid-sampled"];
    private readonly string[] original;
    private readonly (int First,int Next)[] duplicates;
    private readonly int declaredField, declaredQuantity;
    internal string[] Names { get; }
    internal bool HasDeclaration => declaredField >= 0;
    internal string? Channel { get; private set; }
    internal string? Quantity { get; private set; }
    internal int Active { get; private set; } = -1;

    internal static string Name(string value)
    {
        string field = value.Trim();
        if (Known.Contains(field)) return field;
        string parsed=MagOps.Core.Analysis.MagneticUnitText.ForParsing(field);
        int split = parsed.IndexOfAny(['(', '（', '[', '【', '/', '_', '-', ' ']);
        if (split < 1) return field;
        string name = field[..split].Trim();
        if (!Known.Contains(name)) return field;
        string suffix = parsed[split..].Trim();
        string unit = suffix.Length > 1 && (suffix[0],suffix[^1]) is ('(',')') or ('（','）') or ('[',']') or ('【','】')
            ? suffix[1..^1].Trim() : suffix.TrimStart('/', '_', '-').Trim();
        bool angle = Angles.Contains(name);
        bool nanotesla = unit.Equals("nT",StringComparison.OrdinalIgnoreCase) || unit == "纳特";
        bool degrees = unit.Equals("deg",StringComparison.OrdinalIgnoreCase) ||
            unit.Equals("degrees",StringComparison.OrdinalIgnoreCase) || unit is "°" or "度";
        if ((angle ? degrees : nanotesla) && !suffix.StartsWith("//",StringComparison.Ordinal)) return name;
        if (suffix[0] is '(' or '（' or '[' or '【' or '/' || unit.Contains('/') || unit.Contains('／') ||
            nanotesla || degrees || AlternateUnits.Contains(unit) || MagOps.Core.Analysis.MagneticUnitText.HasBareUnit(parsed))
            throw new InvalidDataException($"磁场列 {field} 未确认使用 {(angle ? "度" : "nT")}。请核对单位并在副本中换算，不能自动改用其他列。");
        return field;
    }

    // Group only aliases of the same observation. Do not conflate a station difference,
    // IGRF-subtracted anomaly, pre-level anomaly or the successive processing stages.
    private static string AliasGroup(string name) => name.ToLowerInvariant() switch
    {
        "rawmagnt" or "magraw" or "mag" or "原始观测" => "TmiRawNt",
        "rigai" => "RoverBaseDifferenceNt",
        "dtgz" => "RmiPreLevelNt",
        "inc" => "IgrfInclinationDeg",
        "dec" => "IgrfDeclinationDeg",
        "tof" => "IgrfTotalFieldNt",
        _ => name
    };

    internal static string? SpecificChannel(string name, string quantity) => name.ToLowerInvariant() switch
    {
        "rmimicrolevellednt" or "miclev" => "RmiMicrolevelledNt",
        "rmiigrfcorrectednt" => "RmiIgrfCorrectedNt",
        "rmilevellednt" => "RmiLevelledNt",
        "rmicleanednt" when quantity is "已调平异常" or "调平前异常" => "RmiCleanedNt",
        "rmiheadingcorrectednt" when quantity is "已调平异常" or "调平前异常" => "RmiHeadingCorrectedNt",
        "tmicleanednt" => "TmiCleanedNt",
        _ => null
    };

    internal static bool NeedsReview(string path, string field, string[] columns)
    {
        string name = Name(field);
        if (!name.Equals("rigai",StringComparison.OrdinalIgnoreCase) && !name.Equals("dT",StringComparison.OrdinalIgnoreCase)
            && !name.Equals("dTgz",StringComparison.OrdinalIgnoreCase)) return false;
        string file = Path.GetFileName(path);
        return Markers.Any(m => file.Contains(m,StringComparison.OrdinalIgnoreCase)) ||
            columns.Any(c => Name(c).StartsWith("GridSampled",StringComparison.OrdinalIgnoreCase));
    }

    internal SurveyMagneticColumns(string[] header)
    {
        original = header;
        Names = header.Select(Name).ToArray();
        declaredField = SurveyTableChannels.Find(Names,"MagOpsField");
        declaredQuantity = SurveyTableChannels.Find(Names,"MagOpsQuantity");
        if (declaredField >= 0 || declaredQuantity >= 0)
            foreach (string key in new[] { "MagOpsField", "MagOpsQuantity" })
                if (Names.Count(c => c.Equals(key,StringComparison.OrdinalIgnoreCase)) != 1)
                    throw new InvalidDataException($"有效测点表的通道声明缺少或重复 {key}。");
        duplicates = Enumerable.Range(0,Names.Length).Where(i => Known.Contains(Names[i]))
            .GroupBy(i => AliasGroup(Names[i]),StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.Skip(1).Select(i => (g.First(),i))).ToArray();
    }

    // Legacy processing exports can contain a zero total carried through both
    // arithmetic steps. A zero placeholder alone does not invalidate a recovered field.
    internal static Func<string[], bool>? ZeroTotalCheck(string[] header, int field)
    {
        if (field < 0 || AliasGroup(Name(header[field])).ToLowerInvariant() != "rmiprelevelnt") return null;
        var names = header.Select(Name).ToArray();
        int raw = SurveyTableChannels.Find(names, Raw);
        int station = SurveyTableChannels.Find(names, "BaseUsedNt");
        int difference = SurveyTableChannels.Find(names, "rigai", "RoverBaseDifferenceNt");
        int model = SurveyTableChannels.Find(names, "Tof", "IgrfTotalFieldNt");
        int datum = SurveyTableChannels.Find(names, "T0");
        if (raw < 0 || station < 0 || difference < 0 || model < 0 || datum < 0) return null;
        static double Number(string text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
            double.IsFinite(v) && Math.Abs(v)<1e30 ? v : double.NaN;
        return row =>
        {
            if (Number(row[raw]) != 0) return false;
            double b = Number(row[station]), r = Number(row[difference]);
            double t = Number(row[model]), t0 = Number(row[datum]);
            // Independent rounding of up to four values to 0.001 nT.
            return b > 0 && t > 0 && t0 > 0 && Math.Abs(b+r) <= .001001 &&
                Math.Abs(Number(row[field]) - (r-t+t0)) <= .002001;
        };
    }

    internal void Check(string[] row, long number)
    {
        if (row.Length != Names.Length) throw new InvalidDataException($"第 {number} 行列数与表头不符。");
        if (HasDeclaration)
        {
            string channel = row[declaredField].Trim(), quantity = row[declaredQuantity].Trim();
            if (Channel == null)
            {
                string expected = ProcessingSession.ExchangeColumn(quantity,channel);
                if (Names.Count(c => c.Equals(expected,StringComparison.OrdinalIgnoreCase)) != 1)
                    throw new InvalidDataException($"有效测点表的通道声明要求唯一的 {expected} 列。");
                Active = SurveyTableChannels.Find(Names,expected);
                Channel = channel;
                Quantity = quantity;
            }
            else if (Channel != channel || Quantity != quantity)
                throw new InvalidDataException($"第 {number} 行的 MagOpsField 或 MagOpsQuantity 与首条记录不一致。");
        }
        foreach (var pair in duplicates)
        {
            string a = row[pair.First].Trim(), b = row[pair.Next].Trim();
            if (a == b || double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture,out double x) &&
                double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture,out double y) &&
                double.IsFinite(x) && x == y) continue;
            throw new InvalidDataException($"第 {number} 行同一通道的列 {original[pair.First]} 与 {original[pair.Next]} 数值冲突" +
                $"（第 {pair.First+1}、{pair.Next+1} 列）。请核对来源，在副本中明确列名。");
        }
    }
}
