using static System.Math;

namespace MagOps.Core.Processing;

internal sealed partial class CleaningRun
{
    // s is measured along the specified grid bearing, x to its right. Each track is monotone
    // in s; no sorting or interpolation across a turn, mask, clock reset or segment break.
    private double[] s = [], x = [];
    private double maxHeight, maxGradient, maxMad, maxSpacing, match, limit, gain, alignment;
    private int minPairs, gradientRejected, heightRejected;
    private bool allowMissingHeight;
    private int supportCount, supportHeightCount, supportTimeCount;
    private double supportDistance, supportHeightDifference, supportTimeDifference;
    private readonly record struct Group(string Device, string Day, string Flight)
    {
        public override string ToString() => string.Join(" / ", new[] { Device, Day, Flight }.Where(v => v.Length > 0)) is { Length: > 0 } name ? name : "全部";
    }

    private sealed record Track(Run Run, int Parent, int Sign, double MinS, double MaxS,
        double Cross, Group Group, bool Held)
    {
        public int At(int k) => Sign == 1 ? Run.Start + k : Run.End - 1 - k;
    }

    private readonly record struct Sample(double X, double Z, double Field, int A, int B, double Weight)
    {
        public double Delta(double[] changes) => Lerp(changes[A], changes[B], Weight);
    }
    private readonly record struct Match(Track Middle, Track Left, Track? Right = null)
    {
        public bool IsTriplet => Right is not null;
        public bool Held => Middle.Held || Left.Held || Right?.Held == true;
        public bool Independent(HashSet<int> used) => !used.Contains(Middle.Parent) && !used.Contains(Left.Parent)
            && (Right == null || !used.Contains(Right.Parent));
        public void Include(HashSet<int> used)
        {
            used.Add(Middle.Parent);
            used.Add(Left.Parent);
            if (Right != null) used.Add(Right.Parent);
        }
    }
    private readonly record struct Difference(double Value, double Delta);
    private sealed record Evidence(Match Match, int Count, int Bins, double Value, double Mad, bool Adjusted);
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private void CompareTracks()
    {
        maxHeight = Number("maxHeightM", 0);
        maxGradient = Positive("maxGradient");
        maxMad = Number("maxMadNt", 0);
        allowMissingHeight = options["allowMissingHeight"] == "是";
        minPairs = Integer("minPairs", 1, 1_000_000);
        limit = Positive("limitNt");
        gain = Number("strength", 0, 100) / 100;
        if (id == "crossover") Crossovers();
        else
        {
            double radians = Number("azimuth", 0, 360) * PI / 180;
            alignment = Cos(Number("tolerance", 0, 44.999) * PI / 180);
            if (id is "heading" or "level") maxSpacing = Positive("maxSpacingM");
            if (id is "heading" or "stitch") match = Number("matchM", 0);
            var tracks = Tracks(radians);
            Stat("可用方向测段", tracks.Count);
            if (tracks.Count == 0) Warn("没有与指定正反方位一致的连续测段，请核对格网北方位、坐标单位和分线。");
            switch (id)
            {
                case "heading": Heading(tracks); break;
                case "level": Level(tracks); break;
                case "stitch": Stitch(tracks); break;
            }
        }
        if (supportCount > 0)
        {
            Stat("有效横断面对照点", supportCount);
            stats["平均单侧横距 (m)"] = F(supportDistance / supportCount);
            if (supportHeightCount > 0) stats["对照平均绝对高差 (m)"] = F(supportHeightDifference / supportHeightCount);
            if (supportTimeCount > 0) stats["同日配对平均时间差 (s)"] = F(supportTimeDifference / supportTimeCount);
        }
        if (id == "level" || id == "heading" && options["method"] != "同轨反向复测")
            ReportTripletSupport();
        Stat("梯度超限点", gradientRejected);
        Stat("高差或高程约束不足点", heightRejected);
        if (heightRejected > 0) Warn("部分配对高差超限、缺少有效高程或高程被屏蔽，未参与估计。");
        if (holdout.Count == 0) Warn("未指定整线留出，拟合数据仅供检查内部一致性。");
        if (gain == 0) Warn("改正强度为零，未改变测点磁场。");
    }

    private Group GroupOf(int i)
    {
        ref readonly var p = ref src[i];
        if (id != "heading") return new Group("", "", "");
        var missing = "未知";
        string day = string.IsNullOrWhiteSpace(p.Day) ? missing : p.Day;
        string flight = string.IsNullOrWhiteSpace(p.Flight) ? missing : p.Flight;
        string device = string.IsNullOrWhiteSpace(p.Device) ? missing : p.Device;
        Group key = options["group"] switch
        {
            "设备与测日" => new Group(device, day, ""),
            "设备与架次" => new Group(device, day, flight),
            "测日" => new Group("", day, ""),
            _ => new Group("", "", "")
        };
        if (key.Day == missing || key.Device == missing || key.Flight == missing)
            Warn("分组字段缺失，缺值以未知分组。请在采用方向改正前核实设备、安装、测日及架次。");
        return key;
    }

    private List<Track> Tracks(double bearing)
    {
        double east = Sin(bearing), north = Cos(bearing);
        if (Abs(east) < 1e-12) east = 0;
        if (Abs(north) < 1e-12) north = 0;
        s = new double[src.Length];
        x = new double[src.Length];
        for (int i = 0; i < src.Length; i++)
        {
            Check(i);
            s[i] = east * src[i].X + north * src[i].Y;
            x[i] = north * src[i].X - east * src[i].Y;
        }
        var tracks = new List<Track>();
        int excluded = 0, recoil = 0;
        foreach (var r in segments)
        {
            cancel.ThrowIfCancellationRequested();
            // Quantised GPS regularly repeats a position and can jump sideways by a metre.
            // Use a short chord for bearing, with no smoothing of the field or stored coordinates.
            double forward = 0, reverse = 0;
            for (int j = r.Start + 1; j < r.End; j++)
            {
                Check(j);
                double ds = s[j] - s[j - 1];
                if (ds >= 0) forward += ds;
                else reverse -= ds;
            }
            // A short recoil near takeoff or a turn is not evidence of reversed aircraft yaw.
            // When one sense accounts for >=80% of projected travel, exclude opposing fragments.
            int dominant = forward >= reverse * 4 ? 1 : reverse >= forward * 4 ? -1 : 0;
            int start = r.Start, sign = 0;
            for (int j = r.Start; j <= r.End; j++)
            {
                Check(j);
                int next = 0;
                if (j < r.End)
                {
                    int a = Max(r.Start, j - 5), b = Min(r.End - 1, j + 5);
                    double ds = s[b] - s[a];
                    if (Abs(ds) > 1e-6 && Abs(ds) >= Distance(src[a], src[b]) * alignment - 1e-8)
                        next = Sign(ds);
                    if (next != 0 && next == sign && j > start && sign * (s[j] - s[j - 1]) < 0)
                    {
                        // Keep the binary search monotone at sub-metre backwards jitter. A larger
                        // reversal is a segment break; the skipped observation has no fit weight.
                        if (Abs(s[j] - s[j - 1]) <= 0.75) s[j] = s[j - 1];
                        else next = 0;
                    }
                    if (j == r.Start) sign = next;
                    if (next == sign) continue;
                }
                int last = j - 1;
                if (sign != 0 && (dominant == 0 || dominant == sign) &&
                    last > start && sign * (s[last] - s[start]) > 1e-6)
                {
                    tracks.Add(new Track(new Run(start, j), r.Start, sign, Min(s[start], s[last]),
                        Max(s[start], s[last]), x[(start + last) / 2], GroupOf(start), Held(start)));
                }
                else
                {
                    for (int k = start; k < j; k++) flags[k] |= CleaningFlags.ExcludedDirection;
                    excluded += j - start;
                    if (dominant != 0 && sign == -dominant) recoil += j - start;
                }
                start = j;
                sign = next;
            }
        }
        Stat("方位或停驻剔除点", excluded);
        Stat("其中短暂反向剔除点", recoil);
        if (recoil > 0) Warn("单向行程达到投影路程的八成，已排除相反的局部折返。实际反飞应另分连续测段。");
        tracks.Sort((a, b) => a.Cross != b.Cross ? a.Cross.CompareTo(b.Cross) : a.Run.Start.CompareTo(b.Run.Start));
        return tracks;
    }

    private bool Gradient(int a, int b)
    {
        double distance = Distance(src[a], src[b]);
        if (distance <= 1e-8) return false;
        if (Abs(src[a].Field - src[b].Field) <= maxGradient * distance) return true;
        if (!Has(a, CleaningFlags.GradientRejected)) gradientRejected++;
        flags[a] |= CleaningFlags.GradientRejected;
        return false;
    }

    private bool Height(int i, double a, double b)
    {
        if (double.IsFinite(a) && double.IsFinite(b))
        {
            if (Abs(a - b) <= maxHeight) return true;
        }
        else if (allowMissingHeight)
        {
            Warn("部分配对缺少高程，按指定选项忽略缺测高差，须另核飞行高度。");
            return true;
        }
        if (!Has(i, CleaningFlags.HeightRejected)) heightRejected++;
        flags[i] |= CleaningFlags.HeightRejected;
        return false;
    }

    private bool FitPoint(int i)
    {
        if (!Reliable(i, false)) return false;
        if (!src[i].AltitudeMasked) return true;
        if (!Has(i, CleaningFlags.HeightRejected)) heightRejected++;
        flags[i] |= CleaningFlags.HeightRejected;
        return false;
    }
    private bool Centre(Track t, int k)
    {
        int i = t.At(k);
        if (!FitPoint(i)) return false;
        if (k > 0 && s[i] <= s[t.At(k - 1)]) return false;
        int other = k < t.Run.Length - 1 ? t.At(k + 1) : t.At(k - 1);
        if (!FitPoint(other) || !Gradient(i, other)) return false;
        return k == 0 || (FitPoint(t.At(k - 1)) && Gradient(i, t.At(k - 1)));
    }

    private bool At(Track t, double position, out Sample sample)
    {
        sample = default;
        if (position < t.MinS || position > t.MaxS) return false;
        int lo = 0, hi = t.Run.Length - 1;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (s[t.At(mid)] < position) lo = mid + 1;
            else hi = mid;
        }
        int b = t.At(lo);
        if (s[b] == position)
        {
            if (!Centre(t, lo)) return false;
            sample = new Sample(x[b], src[b].Altitude, src[b].Field, b, b, 0);
            return true;
        }
        if (lo == 0) return false;
        int a = t.At(lo - 1);
        if (!FitPoint(a) || !FitPoint(b) || !Gradient(a, b) || s[b] <= s[a]) return false;
        double u = (position - s[a]) / (s[b] - s[a]);
        sample = new Sample(Lerp(x[a], x[b], u), Lerp(src[a].Altitude, src[b].Altitude, u),
            Lerp(src[a].Field, src[b].Field, u), a, b, u);
        return true;
    }

    private void TrackSupport(int i, Sample sample)
    {
        if (string.IsNullOrWhiteSpace(src[i].Day) || src[i].Day != src[sample.A].Day) return;
        double dt = Abs(src[i].Seconds - Lerp(src[sample.A].Seconds, src[sample.B].Seconds, sample.Weight));
        if (!double.IsFinite(dt)) return;
        supportTimeCount++;
        supportTimeDifference += dt;
    }

    private bool Compare(Match m, int k, out Difference result, bool profile = false)
    {
        result = default;
        if (!Centre(m.Middle, k)) return false;
        int i = m.Middle.At(k);
        if (!At(m.Left, s[i], out var left)) return false;
        double background = left.Field, height = left.Z, delta = left.Delta(corrections);
        double distance = Abs(x[i] - left.X);
        Sample right = default;
        double dl = 0, dr = 0, w = 0, heightWeight = 0;
        if (m.Right is { } rightTrack)
        {
            if (!At(rightTrack, s[i], out right)) return false;
            dl = x[i] - left.X;
            dr = right.X - x[i];
            if (dl <= 1e-6 || dr <= 1e-6 || dl > maxSpacing || dr > maxSpacing) return false;
            if (Abs(left.Field - right.Field) > (dl + dr) * maxGradient)
            {
                if (!Has(i, CleaningFlags.GradientRejected)) gradientRejected++;
                flags[i] |= CleaningFlags.GradientRejected;
                return false;
            }
            distance = (dl + dr) / 2;
            // Opting in to missing heights must never waive an already known excessive difference.
            if (allowMissingHeight && (!double.IsFinite(left.Z) || !double.IsFinite(right.Z)) &&
                (!Height(i, src[i].Altitude, left.Z) || !Height(i, src[i].Altitude, right.Z))) return false;
            heightWeight = dl / (dl + dr);
            w = id == "level" && options["mode"] == "局部常量" ? 0.5 : heightWeight;
            background = Lerp(left.Field, right.Field, w);
            height = Lerp(left.Z, right.Z, heightWeight);
            delta = Lerp(delta, right.Delta(corrections), w);
        }
        else if (Abs(x[i] - left.X) > match + 1e-8) return false;
        if (!Height(i, src[i].Altitude, height)) return false;
        int sign = id == "heading" ? m.Middle.Sign : 1;
        result = new Difference(sign * (src[i].Field - background), sign * (corrections[i] - delta));
        if (!double.IsFinite(result.Value)) return false;
        if (profile)
        {
            supportCount++;
            supportDistance += distance;
            if (double.IsFinite(src[i].Altitude) && double.IsFinite(height))
            {
                supportHeightCount++;
                supportHeightDifference += Abs(src[i].Altitude - height);
            }
            TrackSupport(i, left);
            if (m.Right != null)
            {
                TrackSupport(i, right);
                RecordTripletHeights(src[i].Altitude, left.Z, right.Z);
                if (tripletObserver != null)
                    ObserveTriplet(m, i, left, right, dl, dr, w, heightWeight, background, height, result.Value);
            }
        }
        return true;
    }

    private static double Overlap(Track a, Track b) => Min(a.MaxS, b.MaxS) - Max(a.MinS, b.MinS);

    private IEnumerable<Match> Triplets(IReadOnlyList<Track> tracks)
    {
        bool direction = id == "heading";
        for (int n = 0; n < tracks.Count; n++)
        {
            cancel.ThrowIfCancellationRequested();
            var middle = tracks[n];
            Track? FindSide(int side)
            {
                for (int j = n + side; j >= 0 && j < tracks.Count; j += side)
                {
                    var other = tracks[j];
                    double dx = Abs(middle.Cross - other.Cross);
                    if (dx > maxSpacing * 1.5) break;
                    if (dx < 1e-6 || middle.Parent == other.Parent || Overlap(middle, other) <= 0) continue;
                    // A same-heading neighbour or a withheld line is not a licence to skip
                    // to a more distant one and enlarge the curvature footprint.
                    if (direction ? middle.Held != other.Held : other.Held) return null;
                    if (direction && middle.Sign == other.Sign) return null;
                    return other;
                }
                return null;
            }
            var left = FindSide(-1);
            var right = FindSide(1);
            if (left == null || right == null || left.Parent == right.Parent || Overlap(left, right) <= 0) continue;
            yield return new Match(middle, left, right);
        }
    }

    private IEnumerable<Match> Repeats(IReadOnlyList<Track> tracks, Func<Track, bool> isTarget, Func<Track, bool> isReference)
    {
        foreach (var middle in tracks)
        {
            cancel.ThrowIfCancellationRequested();
            if (!isTarget(middle)) continue;
            Track? best = null;
            double nearest = double.PositiveInfinity, longest = 0;
            foreach (var other in tracks)
            {
                if (middle.Parent == other.Parent || !isReference(other)) continue;
                if (id == "heading" ? middle.Held != other.Held : other.Held) continue;
                double dx = Abs(middle.Cross - other.Cross), overlap = Overlap(middle, other);
                if (overlap <= 0 || dx > match * 2 + 1e-8 || dx > nearest || (dx == nearest && overlap <= longest)) continue;
                best = other;
                nearest = dx;
                longest = overlap;
            }
            if (best != null) yield return new Match(middle, best);
        }
    }

    // A sample is not an independent observation of the direction bias. First reduce identical-
    // length along-line bins, then one estimate per whole pair/triplet, before grouping lines.
    private Evidence? Estimate(Match m, double binM, bool after = false)
    {
        int supportBefore = supportCount;
        List<double> bins = [], values = [], adjusted = [];
        int count = 0;
        double previous = double.NaN;
        bool adjustedBin = false, adjustedMatch = false;
        void Flush()
        {
            if (values.Count == 0) return;
            // Reject within-bin scatter on the original observations, including when computing
            // after-residuals. A trial cannot improve its score by dropping unfavourable samples.
            var (mid, spread) = Robust(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(values));
            if (spread <= maxMad)
            {
                bins.Add(after ? Median(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(adjusted)) : mid);
                count += values.Count;
                adjustedMatch |= adjustedBin;
            }
            adjustedBin = false;
            adjusted.Clear();
            values.Clear();
        }
        for (int k = 0; k < m.Middle.Run.Length; k++)
        {
            Check(k);
            if (!Compare(m, k, out var difference, !after)) continue;
            int i = m.Middle.At(k);
            double next = Floor((s[i] - m.Middle.MinS) / binM);
            if (next != previous) Flush();
            previous = next;
            values.Add(difference.Value);
            if (after)
            {
                adjusted.Add(difference.Value + difference.Delta);
                adjustedBin |= difference.Delta != 0;
            }
            if (!after) flags[i] |= CleaningFlags.Estimated;

        }
        Flush();
        if (!after && m.Right != null && supportCount > supportBefore)
            RecordTripletDates(m.Middle, m.Left, m.Right, supportCount - supportBefore);
        if (count < minPairs || bins.Count == 0) return null;
        var (value, mad) = Robust(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bins));
        return new Evidence(m, count, bins.Count, value, mad, adjustedMatch);
    }

    private double Limit(int i, double offset)
    {
        double requested = offset * gain;
        double applied = Clamp(requested, -limit, limit);
        if (applied != requested) flags[i] |= CleaningFlags.Limited;
        return applied;
    }
}
