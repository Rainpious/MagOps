using static System.Math;

namespace MagOps.Core.Processing;

internal sealed partial class CleaningRun
{
    private void Invalid()
    {
        var sentinel = Split(options["sentinels"]).Select(s => ParseNumber(s, "sentinels")).ToHashSet();
        var bad = Names("badStatus");
        bool checkStatus = options["mode"] != "仅磁场", checkField = options["mode"] != "仅状态";
        bool mask = options["action"] == "屏蔽";
        double signal = options["minSignal"].Length == 0 ? double.NegativeInfinity : Number("minSignal");
        int invalid = 0, low = 0, knownStatus = 0, protectedInvalid = 0;
        for (int i = 0; i < src.Length; i++)
        {
            Check(i);
            if (!Selected(i)) continue;
            ref readonly var p = ref src[i];
            if (!string.IsNullOrWhiteSpace(p.Status)) knownStatus++;
            if (checkField && (!double.IsFinite(p.Field) || sentinel.Contains(p.Field))) flags[i] |= CleaningFlags.InvalidField;
            if (!Position(p)) flags[i] |= CleaningFlags.InvalidPosition;
            if (checkStatus && p.Status != null && bad.Contains(p.Status.Trim())) flags[i] |= CleaningFlags.InvalidStatus;
            if (double.IsFinite(p.Signal) && p.Signal < signal)
            {
                flags[i] |= CleaningFlags.LowSignal;
                low++;
            }
            if (!Has(i, CleaningFlags.InvalidField | CleaningFlags.InvalidPosition | CleaningFlags.InvalidStatus)) continue;
            invalid++;
            if (dst[i].Protected) protectedInvalid++;
            if (mask) Mask(i);
        }
        Stat("无效记录", invalid);
        Stat("低信号提示", low);
        if (protectedInvalid > 0) Warn("保护范围含疑似无效记录，未自动屏蔽，请复核。");
        if (checkStatus && knownStatus == 0) Warn("没有传感器状态值，状态判别不可用。");
    }

    private void Stationary()
    {
        double duration = Positive("seconds"), span = Number("distanceM", 0);
        double hz = options["sampleHz"].Length > 0 ? Positive("sampleHz") : 0;
        bool mask = options["action"] == "屏蔽";
        int count = 0, skipped = 0, assumed = 0;
        // Four monotonic queues find every window whose bounding diagonal fits inside the threshold.
        // Identical whole-second timestamps keep their acquisition order and do not imply a stop.
        int max = segments.Max(s => s.Length);
        int[] x0 = new int[max], x1 = new int[max], y0 = new int[max], y1 = new int[max];
        foreach (var r in segments)
        {
            bool timed = double.IsFinite(src[r.Start].Seconds);
            if (!timed && hz == 0) { skipped++; continue; }
            if (!timed) assumed++;
            int a = 0, b = 0, c = 0, d = 0, ta = 0, tb = 0, tc = 0, td = 0;
            int left = r.Start, reviewed = r.Start;
            for (int i = r.Start; i < r.End; i++)
            {
                Check(i);
                if (!Editable(i))
                {
                    a = ta; b = tb; c = tc; d = td;
                    left = i + 1;
                    continue;
                }
                while (ta > a && src[x0[ta - 1]].X >= src[i].X) ta--;
                while (tb > b && src[x1[tb - 1]].X <= src[i].X) tb--;
                while (tc > c && src[y0[tc - 1]].Y >= src[i].Y) tc--;
                while (td > d && src[y1[td - 1]].Y <= src[i].Y) td--;
                x0[ta++] = x1[tb++] = y0[tc++] = y1[td++] = i;
                while (left < i && double.Hypot(src[x1[b]].X - src[x0[a]].X, src[y1[d]].Y - src[y0[c]].Y) > span)
                {
                    if (x0[a] == left) a++;
                    if (x1[b] == left) b++;
                    if (y0[c] == left) c++;
                    if (y1[d] == left) d++;
                    left++;
                }
                double elapsed = timed ? src[i].Seconds - src[left].Seconds : (i - left) / hz;
                if (elapsed < duration) continue;
                for (int j = Max(left, reviewed); j <= i; j++)
                {
                    flags[j] |= CleaningFlags.Stationary;
                    if (mask) Mask(j);
                    count++;
                }
                reviewed = i + 1;
            }
        }
        Stat("低位移点", count);
        if (skipped > 0) Warn($"{skipped} 段缺少时钟及采样率，跳过低位移判断。");
        if (assumed > 0) Warn($"{assumed} 段按指定采样率换算时长，需核对采样节拍。");
        if (count > 0) Warn("低位移可能来自起步、停驻或坐标重复，请结合航迹核实。");
    }

    private void Constant()
    {
        double offset = Number("offsetNt"), taper = Number("taperM", 0);
        foreach (var r in segments)
        {
            for (int i = r.Start; i < r.End;)
            {
                Check(i);
                if (!Editable(i)) { i++; continue; }
                int start = i++;
                double length = 0;
                while (i < r.End && Editable(i))
                {
                    Check(i);
                    length += Distance(src[i - 1], src[i]);
                    i++;
                }
                double along = 0;
                for (int j = start; j < i; j++)
                {
                    if (j > start) along += Distance(src[j - 1], src[j]);
                    double factor = taper > 0 ? Clamp(Min(along, length - along) / taper, 0, 1) : 1;
                    Add(j, offset * factor, CleaningFlags.Constant);
                }
            }
        }
        if (correctedRows > 0 && taper == 0 && (from > 0 || to < src.Length))
            Warn("未设端部渐变，请核对所选段两端的新阶跃。");
    }

    private int HalfWindow()
    {
        int n = Integer("window", 5, 101);
        return n % 2 == 1 ? n / 2 : throw new ArgumentException("窗口点数必须是奇数。");
    }

    private double Value(int index, bool altitude) => altitude ? src[index].Altitude : src[index].Field;
    private bool Reliable(int index, bool altitude) => !dst[index].Protected &&
        (altitude ? !src[index].AltitudeMasked && double.IsFinite(src[index].Altitude) && Position(src[index]) : Usable(index));

    // Only a pulse with *two* stable shoulders can be repaired. A centred filter alone would
    // turn narrow geological peaks, long discontinuities and line ends into false positives.
    private bool Shoulders(int first, int last, int half, bool altitude, double threshold,
        double sigma, out double baseline, out double required)
    {
        baseline = required = 0;
        Span<double> left = stackalloc double[half], right = stackalloc double[half];
        for (int j = 0; j < half; j++)
        {
            int a = first - j - 1, b = last + j + 1;
            if (!Reliable(a, altitude) || !Reliable(b, altitude)) return false;
            left[j] = Value(a, altitude);
            right[j] = Value(b, altitude);
        }
        var (before, madBefore) = Robust(left);
        var (after, madAfter) = Robust(right);
        required = Max(threshold, 1.4826 * sigma * Max(madBefore, madAfter));
        baseline = (before + after) / 2;
        return Abs(after - before) <= threshold / 2 && Abs(Value(first - 1, altitude) - before) <= threshold / 2
            && Abs(Value(last + 1, altitude) - after) <= threshold / 2;
    }

    private void Pulses()
    {
        bool altitude = id == "altitude";
        int half = HalfWindow(), width = Integer("maxWidth", 1, 100);
        double threshold = Positive(altitude ? "thresholdM" : "thresholdNt"), sigma = Positive("sigma");
        string action = options["action"];
        int candidates = 0, flat = 0, missing = 0;
        foreach (var r in segments)
        {
            if (altitude)
            {
                int start = r.Start;
                for (int j = start; j < r.End; j++)
                {
                    Check(j);
                    if (j > start && (src[j].Altitude != src[start].Altitude || !Selected(j - 1) || !Selected(j))) start = j;
                    if (!Selected(j)) continue;
                    if (!double.IsFinite(src[j].Altitude))
                    {
                        flags[j] |= CleaningFlags.AltitudeAnomaly;
                        missing++;
                        if (action == "屏蔽") Mask(j, true);
                        continue;
                    }
                    int minFlat = Max(30, half * 4);
                    if (j - start + 1 < minFlat || Distance(src[start], src[j]) < 10) continue;
                    for (int k = j; k >= start && Selected(k) && !Has(k, CleaningFlags.FlatAltitude); k--)
                    {
                        flags[k] |= CleaningFlags.FlatAltitude;
                        flat++;
                    }
                }
            }
            for (int i = r.Start + half; i + half < r.End; i++)
            {
                Check(i);
                if (!Selected(i) || dst[i].Protected || !Reliable(i - 1, altitude)) continue;
                double jump = Value(i, altitude) - Value(i - 1, altitude);
                bool gap = altitude && !double.IsFinite(Value(i, true));
                if (!gap && (!Reliable(i, altitude) || Abs(jump) < threshold)) continue;
                for (int last = i; last < i + width && last + half < r.End; last++)
                {
                    if (!Selected(last) || dst[last].Protected || (altitude && src[last].AltitudeMasked)) break;
                    if (gap ? double.IsFinite(Value(last, true)) : !Reliable(last, altitude)) break;
                    if (!Reliable(last + 1, altitude)) continue;
                    double exit = Value(last, altitude) - Value(last + 1, altitude);
                    if (!gap && (Abs(exit) < threshold || Sign(jump) != Sign(exit))) continue;
                    if (!Shoulders(i, last, half, altitude, threshold, sigma, out double baseline, out double required)) continue;
                    bool valid = true;
                    if (!gap)
                        for (int k = i; k <= last; k++)
                            if (Sign(jump) * (Value(k, altitude) - baseline) < required) { valid = false; break; }
                    if (!valid) continue;
                    if (!Bounded(i, last)) break;
                    for (int k = i; k <= last; k++)
                    {
                        flags[k] |= altitude ? CleaningFlags.AltitudeAnomaly : CleaningFlags.Spike;
                        candidates++;
                        if (action == "屏蔽") Mask(k, altitude);
                    }
                    if (action == "线性插值") Interpolate(i, last, altitude, false);
                    i = last;
                    break;
                }
            }
        }
        Stat(altitude ? "短时高程异常" : "尖峰候选", candidates);
        if (altitude)
        {
            Stat("高程缺测点", missing);
            Stat("高程长时固定提示", flat);
            if (flat > 0) Warn("高程长时间固定，可能为定高飞行或传感器异常，仅标记。");
            if (missing > 0) Warn("高程存在缺测，仅可插补有限长度且双端受约束的短缺口。");
        }
        else if (candidates > 0) Warn("孤立尖峰也可能是真实窄异常，请对照原始状态、信号和邻线。");
    }

    private bool Bounded(int first, int last)
    {
        ref readonly var a = ref src[first - 1];
        ref readonly var b = ref src[last + 1];
        return Distance(a, b) <= maxGapM && (!double.IsFinite(a.Seconds) || b.Seconds - a.Seconds <= maxGapS);
    }

    private void Interpolate(int first, int last, bool altitude, bool cubic)
    {
        double left = Value(first - 1, altitude), right = Value(last + 1, altitude);
        double length = 0, along = 0;
        for (int j = first; j <= last + 1; j++) length += Distance(src[j - 1], src[j]);
        if (length <= 0 || length > maxGapM)
        {
            Warn("缺口的实际路径长度为零或超限，保留原值。");
            return;
        }
        double slope0 = 0, slope1 = 0;
        if (cubic && left != right)
        {
            double d0 = Distance(src[first - 2], src[first - 1]), d1 = Distance(src[last + 1], src[last + 2]);
            // Monotonic cubic Hermite interpolation. Limit endpoint tangents to prevent overshoot.
            double span = right - left;
            if (d0 > 0) slope0 = span * Clamp((left - Value(first - 2, altitude)) * length / (span * d0), 0, 2);
            if (d1 > 0) slope1 = span * Clamp((Value(last + 2, altitude) - right) * length / (span * d1), 0, 2);
        }
        for (int j = first; j <= last; j++)
        {
            along += Distance(src[j - 1], src[j]);
            double t = along / length;
            double next = cubic
                ? left + (right - left) * t * t * (3 - 2 * t) + t * (1 - t) * ((1 - t) * slope0 - t * slope1)
                : left + (right - left) * t;
            if (!double.IsFinite(next)) throw new ArithmeticException("插补超出有效数值范围。");
            if (altitude)
            {
                dst[j] = dst[j] with { Altitude = next };
                altitudeCorrections[j] = double.IsFinite(src[j].Altitude) ? next - src[j].Altitude : double.NaN;
                flags[j] |= CleaningFlags.Interpolated | CleaningFlags.AltitudeCorrected;
            }
            else Add(j, next - src[j].Field, CleaningFlags.Interpolated);
        }
    }
}
