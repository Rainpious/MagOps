using System.Text;

namespace MagOps.Core.Processing;

public static partial class SeamEngine
{
    private const int BinM = 10;

    // Grid bearing is clockwise from north. Exact cardinal projections avoid moving
    // observations on a bin boundary into the adjacent bin by trigonometric round-off.
    private readonly record struct Axis(double Sin, double Cos)
    {
        public static Axis Create(double azimuth) => azimuth switch
        {
            0 => new(0, 1), 90 => new(1, 0), 180 => new(0, -1), 270 => new(-1, 0),
            _ => new(Math.Sin(azimuth * Math.PI / 180), Math.Cos(azimuth * Math.PI / 180))
        };
        public double Along(in SeamSample p) => Finite(p.X * Sin + p.Y * Cos);
        public double Cross(in SeamSample p) => Finite(p.X * Cos - p.Y * Sin);
    }

    private static double Finite(double v) => double.IsFinite(v) ? v :
        throw new ArgumentException("测点投影或差值超出可计算范围，请检查坐标和单位。");

    private static double Median(Span<double> values)
    {
        values.Sort();
        int mid = values.Length / 2;
        return values.Length % 2 != 0 ? values[mid] : values[mid - 1] * .5 + values[mid] * .5;
    }

    private sealed class Ranges
    {
        private readonly StringBuilder text = new();
        private long start, last;
        public void Add(long id)
        {
            if (last > 0 && id - last != 1) Flush();
            if (start == 0) start = id;
            last = id;
        }

        private void Flush()
        {
            if (text.Length > 0) text.Append(',');
            text.Append(start);
            if (last != start) text.Append('-').Append(last);
            start = 0;
        }

        public override string ToString()
        {
            if (start != 0) Flush();
            return text.ToString();
        }
    }

    private sealed class SupportBuilder
    {
        private readonly Ranges records = new(), rows = new();
        private double min = double.PositiveInfinity, max = double.NegativeInfinity;
        private int count, protect, hold, heights;

        public void Add(in SeamSample p, double s)
        {
            records.Add(p.RecordId);
            rows.Add(p.SourceRow);
            min = Math.Min(min, s);
            max = Math.Max(max, s);
            count++;
            if (p.Protected) protect++;
            if (p.Holdout) hold++;
            if (double.IsFinite(p.AltitudeM)) heights++;
        }

        public SeamSupport Finish(int bins, double? extrapolation = null) =>
            new(count, bins, protect, hold, heights, records.ToString(), rows.ToString(),
                count == 0 ? null : min, count == 0 ? null : max, extrapolation);
    }

    private sealed class Bin
    {
        public readonly List<int> Members = [];
        public double Along, Cross, Before, After;
        public double? Height;

        public void Reduce(SeamLeg leg, Axis axis, Span<double> scratch, CancellationToken token)
        {
            var vals = scratch[..Members.Count];
            for (int field = 0; field < 5; field++)
            {
                for (int j = 0; j < Members.Count; j++)
                {
                    if ((j & 4095) == 0) token.ThrowIfCancellationRequested();
                    var p = leg.Points[Members[j]];
                    if (field == 4 && !double.IsFinite(p.AltitudeM)) return;
                    vals[j] = field switch
                    {
                        0 => axis.Along(p), 1 => axis.Cross(p), 2 => p.BeforeNt,
                        3 => p.AfterNt, _ => p.AltitudeM
                    };
                }
                double v = Median(vals);
                switch (field)
                {
                    case 0: Along = v; break;
                    case 1: Cross = v; break;
                    case 2: Before = v; break;
                    case 3: After = v; break;
                    case 4: Height = v; break;
                }
            }
        }
    }

    private sealed class Track
    {
        public readonly SortedDictionary<long, Bin> Bins = [];
        public readonly SeamSupport Support;
        public readonly double Min = double.PositiveInfinity, Max = double.NegativeInfinity;
        public readonly double MinCross = double.PositiveInfinity, MaxCross = double.NegativeInfinity;
        public readonly double CrossMedian;
        public readonly bool Forward;
        private readonly SeamLeg leg;
        private readonly Axis axis;

        public Track(SeamLeg leg, Axis axis, string side, List<string> warnings, CancellationToken token)
        {
            this.leg = leg;
            this.axis = axis;
            var points = leg.Points;
            var summary = new SupportBuilder();
            double[] scratch = new double[points.Count];
            int valid = 0, masked = 0, missing = 0;
            for (int i = 0; i < points.Count; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                var p = points[i];
                if (p.RecordId <= 0 || p.SourceRow <= 0 || i > 0 &&
                    (p.RecordId <= points[i - 1].RecordId || p.SourceRow <= points[i - 1].SourceRow))
                    throw new ArgumentException($"{side}记录号和原行号应为正数且按原始顺序递增。");
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
                    throw new ArgumentException($"{side}原行 {p.SourceRow} 坐标无效，无法确定测段位置。");
                double s = axis.Along(p), t = axis.Cross(p);
                Min = Math.Min(Min, s);
                Max = Math.Max(Max, s);
                MinCross = Math.Min(MinCross, t);
                MaxCross = Math.Max(MaxCross, t);
                if (p.Masked) { masked++; continue; }
                if (!double.IsFinite(p.BeforeNt) || !double.IsFinite(p.AfterNt)) { missing++; continue; }

                double index = Math.Floor(s / BinM);
                if (index < long.MinValue || index >= (double)long.MaxValue)
                    throw new ArgumentException($"{side}原行 {p.SourceRow} 投影坐标超出分箱范围。");
                long key = (long)index;
                if (!Bins.TryGetValue(key, out var bin)) Bins[key] = bin = new();
                bin.Members.Add(i);
                scratch[valid++] = t;
                summary.Add(p, s);
            }

            if (valid == 0) throw new ArgumentException($"{side}没有同时具备有效前后磁场的未掩膜测点。");
            if (masked + missing > 0)
                warnings.Add($"{side}排除掩膜 {masked} 点及前后磁场缺失 {missing} 点。间隙按原位置计算，比较仅用前后共同有效点。");

            double start = axis.Along(points[0]), end = axis.Along(points[^1]);
            double ds = end - start, center = (Min + Max) / 2;
            double dt = axis.Cross(points[^1]) - axis.Cross(points[0]);
            if (Math.Abs(ds) <= Math.Abs(dt) || Max - Min <= MaxCross - MinCross ||
                Math.Min(start, end) >= center || Math.Max(start, end) <= center)
                throw new ArgumentException($"{side}主轴与参考方向不符或首尾方向不明确，请核对方位角和所选测段。");
            Forward = ds > 0;
            Support = summary.Finish(Bins.Count);
            token.ThrowIfCancellationRequested();
            CrossMedian = Median(scratch.AsSpan(0, valid));
            foreach (var bin in Bins.Values) bin.Reduce(leg, axis, scratch, token);
            token.ThrowIfCancellationRequested();
        }

        public SeamSupport Describe(Bin bin, CancellationToken token) =>
            Summarize(bin.Members, 1, null, token);

        public SeamSupport Describe(List<Bin> window, double join, CancellationToken token)
        {
            var indices = new List<int>();
            foreach (var bin in window)
            {
                token.ThrowIfCancellationRequested();
                indices.AddRange(bin.Members);
            }
            indices.Sort();
            double extra = Math.Max(0, Math.Max(window[0].Along - join, join - window[^1].Along));
            return Summarize(indices, window.Count, extra, token);
        }

        private SeamSupport Summarize(List<int> indices, int bins, double? extra, CancellationToken token)
        {
            var support = new SupportBuilder();
            for (int j = 0; j < indices.Count; j++)
            {
                if ((j & 4095) == 0) token.ThrowIfCancellationRequested();
                var p = leg.Points[indices[j]];
                support.Add(p, axis.Along(p));
            }
            return support.Finish(bins, extra);
        }
    }
}
