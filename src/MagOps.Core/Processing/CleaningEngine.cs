using System.Globalization;
using static System.Math;

namespace MagOps.Core.Processing;

public static partial class CleaningEngine
{
    public static CleaningResult Apply(IReadOnlyList<CleaningPoint> points, string operation,
        IReadOnlyDictionary<string, string> parameters, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(parameters);
        token.ThrowIfCancellationRequested();
        return new CleaningRun(points, CleaningCatalog.Id(operation), parameters, token).Execute();
    }
}

internal sealed partial class CleaningRun
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private readonly string id;
    private readonly CancellationToken cancel;
    private readonly Dictionary<string, string> options;
    private readonly Dictionary<string, string> stats = new();
    private readonly List<string> warnings = [];
    private readonly CleaningPoint[] src, dst;
    private readonly CleaningFlags[] flags;
    private readonly double[] corrections, altitudeCorrections;
    private readonly HashSet<string> lines, holdout;
    private readonly double maxGapM, maxGapS;
    private readonly int from, to;
    private readonly bool hasExplicitSegment;
    private readonly List<Run> segments = [];
    private int correctedRows;
    private readonly record struct Run(int Start, int End)
    {
        public int Length => End - Start;
    }

    internal CleaningRun(IReadOnlyList<CleaningPoint> points, string operation,
        IReadOnlyDictionary<string, string> parameters, CancellationToken token)
    {
        id = operation;
        cancel = token;
        ToolParameter[] catalog = CleaningCatalog.Parameters(id);
        options = catalog.ToDictionary(p => p.Key, p => p.Default, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in parameters)
        {
            if (!options.ContainsKey(key)) throw new ArgumentException($"工具 {id} 没有参数 {key}。");
            options[key] = value?.Trim() ?? "";
        }
        foreach (var parameter in catalog)
            if (parameter.Choices is { } choices && !choices.Contains(options[parameter.Key]))
                throw new ArgumentException($"{parameter.Label} 的选项无效。");
        if (points.Count == 0) throw new ArgumentException("请先载入测点。", nameof(points));

        src = points as CleaningPoint[] ?? points.ToArray();
        dst = (CleaningPoint[])src.Clone();
        flags = new CleaningFlags[src.Length];
        corrections = new double[src.Length];
        altitudeCorrections = id == "altitude" ? new double[src.Length] : [];
        lines = Names("lines");
        holdout = options.ContainsKey("holdoutLines") ? Names("holdoutLines") : [];
        maxGapM = Positive("maxGapM");
        maxGapS = Positive("maxGapS");
        from = options["from"].Length > 0 ? Integer("from", 1, src.Length) - 1 : 0;
        to = options["to"].Length > 0 ? Integer("to", 1, src.Length) : src.Length;
        hasExplicitSegment = options["from"].Length > 0 && options["to"].Length > 0;
        if (from >= to) throw new ArgumentException("结束行不能早于起始行。");
        foreach (string entry in Split(options["protectedRows"]))
        {
            var pair = entry.Split('-', StringSplitOptions.TrimEntries);
            if (pair.Length > 2 || !int.TryParse(pair[0], out int first) || !int.TryParse(pair[^1], out int last)
                || first < 1 || last < first || last > src.Length)
                throw new ArgumentException($"保护行 {entry} 超出数据范围或格式不正确。");
            for (int i = first - 1; i < last; i++) dst[i] = dst[i] with { Protected = true };
        }

        int start = 0, selected = 0, held = 0, protectedCount = 0;
        var missingLines = new HashSet<string>(lines, StringComparer.OrdinalIgnoreCase);
        var missingHoldout = new HashSet<string>(holdout, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < src.Length; i++)
        {
            Check(i);
            if (i > 0 && !Connected(src[i - 1], src[i]))
            {
                segments.Add(new Run(start, i));
                start = i;
            }
            if (start == i)
            {
                if (missingLines.Count > 0) missingLines.Remove(Name(i));
                if (missingHoldout.Count > 0) missingHoldout.Remove(Name(i));
            }
            if (Selected(i)) selected++;
            if (dst[i].Protected)
            {
                flags[i] |= CleaningFlags.Protected;
                protectedCount++;
            }
            if (holdout.Count > 0 && holdout.Contains(Name(i)))
            {
                flags[i] |= CleaningFlags.Holdout;
                held++;
            }
        }
        segments.Add(new Run(start, src.Length));
        if (selected == 0) throw new ArgumentException("指定测线和行号范围内没有记录。");
        if (missingLines.Count > 0) throw new ArgumentException($"作用测线未找到 {string.Join("、", missingLines)}。");
        if (missingHoldout.Count > 0) throw new ArgumentException($"留出测线未找到 {string.Join("、", missingHoldout)}。");
        Stat("总点数", src.Length);
        Stat("作用范围点数", selected);
        Stat("连续测段", segments.Count);
        Stat("保护点", protectedCount);
        if (held > 0) Stat("留出点", held);
    }

    internal CleaningResult Execute()
    {
        switch (id)
        {
            case "invalid": Invalid(); break;
            case "stationary": Stationary(); break;
            case "spike": case "altitude": Pulses(); break;
            case "constant": Constant(); break;
            case "step": Steps(); break;
            case "heading": case "level": case "stitch": case "crossover": CompareTracks(); break;
            default: throw new ArgumentException($"不支持的清洗工具 {id}。");
        }
        int changed = 0, altChanged = 0, masked = 0, altMasked = 0, limited = 0, interpolated = 0;
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = 0; i < src.Length; i++)
        {
            Check(i);
            if (corrections[i] != 0)
            {
                min = Min(min, corrections[i]);
                max = Max(max, corrections[i]);
                changed++;
            }
            if (Has(i, CleaningFlags.AltitudeCorrected)) altChanged++;
            if (Has(i, CleaningFlags.Masked)) masked++;
            if (Has(i, CleaningFlags.AltitudeMasked)) altMasked++;
            if (corrections[i] != 0 && Has(i, CleaningFlags.Limited)) limited++;
            if (Has(i, CleaningFlags.Interpolated)) interpolated++;
        }
        Stat("本步改正点", changed);
        Stat("本步磁场屏蔽", masked);
        Stat("本步高程屏蔽", altMasked);
        Stat("本步高程改正", altChanged);
        Stat("本步插补点", interpolated);
        if (limited > 0)
        {
            Stat("触及限幅点", limited);
            Warn("部分改正已限幅，请核对差值来源和限幅后的残差。");
        }
        if (changed > 0)
        {
            stats["有符号磁场改正范围 (nT)"] = $"{F(min)} 至 {F(max)}";
            CheckBoundaries();
        }
        cancel.ThrowIfCancellationRequested();
        return new CleaningResult(dst, corrections, flags, stats, warnings) { AltitudeCorrections = altitudeCorrections };
    }

    // Compare the joins made by a partial correction against the same original adjacent records.
    private void CheckBoundaries()
    {
        int boundaries = 0, increased = 0;
        double maximum = 0;
        foreach (var r in segments)
        {
            for (int i = r.Start + 1; i < r.End; i++)
            {
                Check(i);
                if ((corrections[i] == 0) == (corrections[i - 1] == 0) || !Usable(i) || !Usable(i - 1)) continue;
                boundaries++;
                double before = Abs(src[i].Field - src[i - 1].Field);
                double after = Abs(dst[i].Field - dst[i - 1].Field);
                if (after > before + 1e-8)
                {
                    maximum = Max(maximum, after - before);
                    increased++;
                }
            }
        }
        if (boundaries == 0) return;
        stats["改正段端点 / 差值增大"] = $"{boundaries} / {increased}";
        stats["端点最大新增跳变 (nT)"] = F(maximum);
        if (increased > 0) Warn("改正段与未改段之间存在增大的跳变，请核对端点和保护区边缘。");
    }

    private void Check(int index)
    {
        if ((index & 4095) == 0) cancel.ThrowIfCancellationRequested();
    }
    private static string F(double value) => value.ToString("0.######", Invariant);
    private void Stat(string name, int value) => stats[name] = value.ToString(Invariant);
    private void Warn(string message)
    {
        if (!warnings.Contains(message)) warnings.Add(message);
    }
    private static string[] Split(string list) => list.Split([',', '，', ';', '；', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private HashSet<string> Names(string key) => new(Split(options[key]), StringComparer.OrdinalIgnoreCase);
    private static double ParseNumber(string text, string key)
    {
        if (!double.TryParse(text, NumberStyles.Float, Invariant, out double value) || !double.IsFinite(value))
            throw new ArgumentException($"{key} 需要有效数值。");
        return value;
    }
    private double Number(string key, double min = double.MinValue, double max = double.MaxValue)
    {
        double value = ParseNumber(options[key], key);
        if (value < min || value > max) throw new ArgumentOutOfRangeException(key, $"{key} 超出允许范围。");
        return value;
    }
    private double Positive(string key) => Number(key, double.Epsilon);
    private int Integer(string key, int min, int max)
    {
        if (!int.TryParse(options[key], NumberStyles.Integer, Invariant, out int n) || n < min || n > max)
            throw new ArgumentOutOfRangeException(key, $"{key} 应为 {min} 至 {max} 的整数。");
        return n;
    }
    private string Name(int i) => string.IsNullOrWhiteSpace(src[i].LineName) ? src[i].Line.ToString(Invariant) : src[i].LineName!;
    private bool Selected(int i) => i >= from && i < to && (lines.Count == 0 || lines.Contains(Name(i)));
    private bool Has(int i, CleaningFlags flag) => (flags[i] & flag) != 0;
    private bool Held(int i) => Has(i, CleaningFlags.Holdout);
    private static bool Position(in CleaningPoint point) => double.IsFinite(point.X) && double.IsFinite(point.Y);
    private bool Usable(int i) => !src[i].Masked && double.IsFinite(src[i].Field) && Position(src[i]);
    private bool Editable(int i) => Usable(i) && !dst[i].Protected && Selected(i);
    private static double Distance(in CleaningPoint a, in CleaningPoint b) => double.Hypot(a.X - b.X, a.Y - b.Y);

    private bool Connected(in CleaningPoint a, in CleaningPoint b)
    {
        if (a.Line != b.Line || a.Day != b.Day || a.Flight != b.Flight || a.Device != b.Device ||
            a.Block != b.Block || a.LineName != b.LineName || !Position(a) || !Position(b) ||
            Distance(a, b) > maxGapM) return false;
        if (double.IsFinite(a.Seconds) != double.IsFinite(b.Seconds)) return false;
        return !double.IsFinite(a.Seconds) || (b.Seconds >= a.Seconds && b.Seconds - a.Seconds <= maxGapS);
    }

    private void Mask(int i, bool altitude = false)
    {
        if (dst[i].Protected || (altitude ? dst[i].AltitudeMasked : dst[i].Masked)) return;
        dst[i] = altitude ? dst[i] with { AltitudeMasked = true } : dst[i] with { Masked = true };
        flags[i] |= altitude ? CleaningFlags.AltitudeMasked : CleaningFlags.Masked;
    }

    private void Add(int i, double offset, CleaningFlags reason, bool groupHeading = false)
    {
        if (!Usable(i) || !Selected(i) || dst[i].Protected && !groupHeading) return;
        double next = src[i].Field + offset;
        if (!double.IsFinite(next)) throw new ArithmeticException($"第 {i + 1} 行改正后磁场超出数值范围。");
        if (next == src[i].Field) return;
        if (corrections[i] == 0) correctedRows++;
        corrections[i] = next - src[i].Field;
        dst[i] = dst[i] with { Field = next };
        flags[i] |= reason | CleaningFlags.Corrected;
    }

    private static double Median(Span<double> data)
    {
        if (data.IsEmpty) return double.NaN;
        data.Sort();
        int mid = data.Length / 2;
        return data.Length % 2 == 1 ? data[mid] : (data[mid - 1] + data[mid]) / 2;
    }
    private static (double Median, double Mad) Robust(Span<double> data)
    {
        double centre = Median(data);
        for (int i = 0; i < data.Length; i++) data[i] = Abs(data[i] - centre);
        return (centre, Median(data));
    }
}
