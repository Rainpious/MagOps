using System.Globalization;

namespace MagOps.Infrastructure.Services;

public enum OasisScaleMode { Auto, Full, Locked, Native, Custom }

public sealed record OasisMapScale(OasisScaleMode Mode = OasisScaleMode.Auto,
    double Field = 0, double FirstDerivative = 0, double SecondDerivative = 0)
{
    public OasisCustomColours? Custom { get; init; }
    public bool Unified => Mode is OasisScaleMode.Auto or OasisScaleMode.Full or OasisScaleMode.Locked;
    public string ModeName => Mode switch { OasisScaleMode.Native => "Oasis 原生", OasisScaleMode.Custom => "自定义色标", _ => "统一色标" };

    public void Validate()
    {
        if (Mode == OasisScaleMode.Custom)
            (Custom ?? throw new InvalidDataException("请设置自定义色卡和各量纲范围。")).Validate();
        if (!Enum.IsDefined(Mode) || Mode == OasisScaleMode.Locked &&
            new[] { Field, FirstDerivative, SecondDerivative }.Any(v => !double.IsFinite(v) || v <= 0))
            throw new InvalidDataException("锁定色标时请为三个量纲各填写一个大于零的有限上限。");
    }

    public string Method(string unit) => Mode switch
    {
        OasisScaleMode.Native => throw new InvalidOperationException("分布方法由 Oasis 生成。"),
        OasisScaleMode.Custom => FormattableString.Invariant($"自定义 γ={Custom!.Gamma:G}"),
        OasisScaleMode.Locked => "手动锁定",
        OasisScaleMode.Auto when unit != "nT" => "P99",
        _ => "全量程"
    };

    public double Candidate(float[] values, string unit)
    {
        if (!Unified) throw new InvalidOperationException("仅统一色标计算对称量程。");
        if (Mode == OasisScaleMode.Locked)
            return unit switch { "nT" => Field, "nT/m" => FirstDerivative, "nT/m²" => SecondDerivative,
                _ => throw new InvalidDataException($"未知量纲 {unit}") };
        var valid = values.Where(float.IsFinite).Select(Math.Abs);
        if (Method(unit) != "P99") return valid.Max();
        var sorted = valid.ToArray();
        Array.Sort(sorted);
        double index = (sorted.Length - 1) * 0.99;
        int low = (int)index, high = (int)Math.Ceiling(index);
        return sorted[low] + (index - low) * ((double)sorted[high] - sorted[low]);
    }

    public double FinalLimit(double candidate)
    {
        if (Mode == OasisScaleMode.Locked) return candidate;
        if (candidate == 0) return 1;
        double step = Math.Pow(10, Math.Floor(Math.Log10(candidate)));
        if (candidate < 2 * step) step /= 10;
        return Math.Ceiling(candidate / step) * step;
    }
}

public sealed record OasisMapLegend(string Name, string Title, string Unit, double? Limit, string Method,
    int ValidCells, int ClippedCells)
{
    public OasisPlotExtent? Extent { get; init; }
    public OasisColourTransform? Transform { get; init; }
    public string Palette { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? ContourInterval { get; init; }
    public string Caption => ContourInterval is double step
        ? $"{ColourCaption} · 等值距 {step:G6} {Unit}" : ColourCaption;
    private string ColourCaption => Transform?.OasisZone != null ? $"Oasis 原生 · {Palette} · {Method} · {Transform.Colours.Length} 级" : Method == "全量程" ? Method :
        string.Create(CultureInfo.InvariantCulture, $"{Method} · 超限 {100d * ClippedCells / ValidCells:F2}%");
}

public sealed record OasisPlotExtent(double Left, double Bottom, double Right, double Top)
{
    public double X(double fraction) => Left + fraction * (Right - Left);
    public double Y(double fraction) => Bottom + fraction * (Top - Bottom);

    public static OasisPlotExtent Read(OasisMapGrid grid, string? nativeImage)
    {
        double half = grid.Cell / 2;
        if (nativeImage == null)
            return new(grid.X - half, grid.Y - half, grid.X + grid.Width * grid.Cell - half, grid.Y + grid.Height * grid.Cell - half);
        var bounds = System.Xml.Linq.XDocument.Load(nativeImage + ".xml").Descendants()
            .First(e => e.Name.LocalName == "extent2d");
        double Bound(string key) => (double)bounds.Attribute(key)!;
        double left = Bound("minx"), right = Bound("maxx"), bottom = Bound("miny"), top = Bound("maxy");
        if (!(right > left && top > bottom) || Math.Abs(left - grid.X) > grid.Cell * 2 ||
            Math.Abs(bottom - grid.Y) > grid.Cell * 2 || Math.Abs(right - (grid.X + (grid.Width - 1) * grid.Cell)) > grid.Cell * 2 ||
            Math.Abs(top - (grid.Y + (grid.Height - 1) * grid.Cell)) > grid.Cell * 2)
            throw new InvalidDataException("Oasis 渲染图与母网格配准范围不符。");
        return new(left, bottom, right, top);
    }
}
