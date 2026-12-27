using System.Globalization;
using System.Text;
using static System.Math;

namespace MagOps.Infrastructure.Services;

/// <summary>Record identity and working field at the input to the original gridding step.</summary>
public readonly record struct ProcessingControlPoint(int RecordId, int Segment, string Line, double X, double Y, double Field);

/// <summary>Read-only comparison at protected observation positions. No extrapolation or grid edits.</summary>
public static class ProcessingGridQuality
{
    private enum Coverage { Common, Lost, Gained, MissingBoth, InvalidPosition }

    private readonly record struct Sample(ProcessingControlPoint Point, double Before, double After, double Distance, Coverage Status)
    {
        public bool SignFlip => Status == Coverage.Common && Opposite(Before, After);
    }

    private readonly record struct Extremum(int Index, double Value, bool Tied)
    {
        public static Extremum Empty => new(-1, double.NaN, false);
        public bool Exists => Index >= 0;
        public Extremum Include(int i, double value, bool maximum)
        {
            if (!Exists || (maximum ? value > Value : value < Value)) return new(i, value, false);
            return value == Value ? this with { Tied = true } : this;
        }
    }

    private readonly record struct Profile(Extremum Maximum, Extremum Minimum, Extremum Peak, Extremum Trough, bool HasInterior)
    {
        public double Range => Maximum.Value - Minimum.Value;
        public bool Ambiguous => Peak.Exists && Trough.Exists && Peak.Value == -Trough.Value;
        public Extremum Dominant => !HasInterior || Ambiguous ? Extremum.Empty :
            !Trough.Exists || Peak.Exists && Peak.Value > -Trough.Value ? Peak : Trough;
        public string Polarity => !HasInterior ? "" : Ambiguous ? "Tie" : !Dominant.Exists ? "Flat" : Dominant.Value > 0 ? "Peak" : "Trough";
        public double Amplitude => !HasInterior ? double.NaN : Max(Peak.Exists ? Peak.Value : 0, Trough.Exists ? -Trough.Value : 0);
    }

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static string Number(double n) => double.IsFinite(n) ? n.ToString("G17", Invariant) : "";
    private static string Format(double n) => n.ToString("0.######", Invariant);
    private static string Flag(bool value) => value ? "1" : "0";
    private static bool Opposite(double a, double b) => (a > 0 && b < 0) || (a < 0 && b > 0);
    private static string Escape(string? text) => text == null ? "" :
        text.IndexOfAny([',','"','\r','\n']) < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";

    private static void Validate(OasisMapGrid grid)
    {
        if (grid.Width < 2 || grid.Height < 2 || (long)grid.Width * grid.Height != grid.Values.Length ||
            !double.IsFinite(grid.X) || !double.IsFinite(grid.Y) || !double.IsFinite(grid.Cell) || grid.Cell <= 0)
            throw new InvalidDataException("保护点回采需要完整的等距投影网格。");
    }

    private static Sample[] Locate(OasisMapGrid? previous, OasisMapGrid current,
        IReadOnlyList<ProcessingControlPoint> points, CancellationToken token)
    {
        bool ordered = true;
        for (int i = 1; i < points.Count; i++)
            if (points[i].RecordId < points[i - 1].RecordId) { ordered = false; break; }
        if (!ordered) points = points.OrderBy(p => p.RecordId).ToArray();
        var result = new Sample[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var p = points[i];
            if (i > 0 && p.RecordId == points[i - 1].RecordId)
                throw new InvalidDataException($"保护点记录号 {p.RecordId} 重复，无法确定原始顺序。");
            bool xy = double.IsFinite(p.X) && double.IsFinite(p.Y);
            double At(OasisMapGrid grid) => xy ? ProcessingGridTools.Sample(grid, p.X, p.Y) : double.NaN;
            double before = previous == null ? p.Field : At(previous);
            double after = At(current);
            var status = !xy ? Coverage.InvalidPosition :
                double.IsFinite(before) ? double.IsFinite(after) ? Coverage.Common : Coverage.Lost :
                double.IsFinite(after) ? Coverage.Gained : Coverage.MissingBoth;
            double distance = 0;
            if (i > 0 && status == result[i - 1].Status && status != Coverage.InvalidPosition &&
                Consecutive(points[i - 1], p))
                distance = result[i - 1].Distance + double.Hypot(p.X - points[i - 1].X, p.Y - points[i - 1].Y);
            result[i] = new(p, before, after, distance, status);
        }
        return result;
    }

    private static bool Consecutive(ProcessingControlPoint a, ProcessingControlPoint b) =>
        (long)a.RecordId + 1 == b.RecordId && a.Segment == b.Segment && a.Line == b.Line;

    // Compare each profile relative to its own chord, on exactly the same contiguous footprint.
    // This separates changes in a weak local feature from a constant offset or linear gradient.
    private static Profile Analyse(ReadOnlySpan<Sample> rows, Span<double> residuals, bool after, CancellationToken token)
    {
        residuals.Fill(double.NaN);
        var max = Extremum.Empty;
        var min = Extremum.Empty;
        var peak = Extremum.Empty;
        var trough = Extremum.Empty;
        bool hasInterior = false;
        if (rows[0].Status == Coverage.Common)
        {
            double Value(Sample row) => after ? row.After : row.Before;
            double left = Value(rows[0]), right = Value(rows[^1]), length = rows[^1].Distance;
            for (int i = 0; i < rows.Length; i++)
            {
                if ((i & 2047) == 0) token.ThrowIfCancellationRequested();
                double field = Value(rows[i]);
                max = max.Include(i, field, true);
                min = min.Include(i, field, false);
                if (rows[i].Distance <= 0 || rows[i].Distance >= length) continue;
                hasInterior = true;
                double fraction = rows[i].Distance / length;
                double background = left + (right - left) * fraction;
                double residual = field - background;
                // Ignore only floating-point round-off, never apply a geological amplitude cutoff.
                double tolerance = 16 * 2.220446049250313e-16 * Max(Abs(field), Max(Abs(left), Abs(right)));
                if (Abs(residual) <= tolerance) residual = 0;
                residuals[i] = residual;
                if (residual > 0) peak = peak.Include(i, residual, true);
                if (residual < 0) trough = trough.Include(i, residual, false);
            }
        }
        return new(max, min, peak, trough, hasInterior);
    }

    private static double AlongShift(ReadOnlySpan<Sample> rows, Extremum a, Extremum b) =>
        a.Exists && b.Exists && !a.Tied && !b.Tied ? rows[b.Index].Distance - rows[a.Index].Distance : double.NaN;

    private static string Feature(ReadOnlySpan<Sample> rows, Extremum before, Extremum after)
    {
        double shift = AlongShift(rows, before, after), xy = double.NaN;
        if (double.IsFinite(shift))
        {
            var a = rows[before.Index].Point;
            var b = rows[after.Index].Point;
            xy = double.Hypot(b.X - a.X, b.Y - a.Y);
        }
        return string.Join(",", Number(before.Value), Number(after.Value), Number(after.Value - before.Value),
            before.Exists ? rows[before.Index].Point.RecordId.ToString(Invariant) : "",
            after.Exists ? rows[after.Index].Point.RecordId.ToString(Invariant) : "",
            before.Exists ? Flag(before.Tied) : "", after.Exists ? Flag(after.Tied) : "", Number(shift), Number(xy));
    }

    private static string FeatureHeader(string name) => string.Join(",", new[] {
        "BeforeNt","AfterNt","ChangeNt","BeforeRecordId","AfterRecordId","BeforeTied","AfterTied","ShiftAlongM","ShiftXYM"
    }.Select(s => name + s));

    public static void Evaluate(string outputDirectory, OasisMapGrid? previous, OasisMapGrid current,
        IReadOnlyList<ProcessingControlPoint> points, Dictionary<string,string> stats, List<string> warnings, CancellationToken token)
    {
        if (points.Count == 0) return;
        token.ThrowIfCancellationRequested();
        Validate(current);
        if (previous != null) Validate(previous);
        var samples = Locate(previous, current, points, token);
        string baseline = previous == null ? "InputPoint" : "PreviousGrid";
        int selection = 0, run = 0, common = 0, lost = 0, gained = 0, neither = 0, invalid = 0, signs = 0;
        int eligible = 0, reversed = 0, flattened = 0, ambiguous = 0, shifted = 0, residualFlips = 0;
        double largest = 0, maxShift = 0, maxAmplitudeChange = 0;
        Directory.CreateDirectory(outputDirectory);
        string path = Path.Combine(outputDirectory, "protected-points.csv");
        string segmentsPath = Path.Combine(outputDirectory, "protected-segments.csv");
        if (File.Exists(path) || File.Exists(segmentsPath)) throw new IOException("保护点对照文件已存在，请使用新的步骤目录。");
        using var table = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(true));
        using var segments = new StreamWriter(new FileStream(segmentsPath, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(true));
        table.WriteLine("RecordId,Segment,Line,SelectionId,RunId,X,Y,AlongM,InputNt,Baseline,BeforeNt,AfterNt,DeltaNt,Coverage,SignFlip,Lost,BeforeResidualNt,AfterResidualNt,ResidualSignFlip");
        segments.WriteLine("SelectionId,RunId,Segment,Line,FirstRecordId,LastRecordId,Count,LengthM,Baseline,Coverage,SignFlips,ResidualSignFlips," +
            "RangeBeforeNt,RangeAfterNt,RangeChangeNt,AmplitudeBeforeNt,AmplitudeAfterNt,AmplitudeChangeNt,PolarityBefore,PolarityAfter,PolarityFlip," +
            string.Join(",", new[] { "Peak", "Trough", "Dominant", "RawMax", "RawMin" }.Select(FeatureHeader)));
        double[] oldResiduals = [], newResiduals = [];
        for (int start = 0; start < samples.Length;)
        {
            token.ThrowIfCancellationRequested();
            int end = start + 1;
            if (start == 0 || !Consecutive(samples[start - 1].Point, samples[start].Point)) selection++;
            var status = samples[start].Status;
            while (end < samples.Length && samples[end].Status == status &&
                Consecutive(samples[end - 1].Point, samples[end].Point)) end++;
            run++;
            ReadOnlySpan<Sample> rows = samples.AsSpan(start, end - start);
            if (rows.Length > oldResiduals.Length)
            {
                oldResiduals = new double[Max(rows.Length, oldResiduals.Length * 2)];
                newResiduals = new double[oldResiduals.Length];
            }
            var before = Analyse(rows, oldResiduals.AsSpan(0, rows.Length), false, token);
            var after = Analyse(rows, newResiduals.AsSpan(0, rows.Length), true, token);
            int flips = 0, localFlips = 0;
            bool comparable = status == Coverage.Common;
            for (int j = 0; j < rows.Length; j++)
            {
                if ((j & 1023) == 0) token.ThrowIfCancellationRequested();
                var row = rows[j];
                var p = row.Point;
                double delta = row.After - row.Before;
                if (comparable) largest = Max(largest, Abs(delta));
                if (row.SignFlip) flips++;
                bool local = Opposite(oldResiduals[j], newResiduals[j]);
                if (local) localFlips++;
                table.WriteLine(string.Join(",", p.RecordId, p.Segment, Escape(p.Line), selection, run,
                    Number(p.X), Number(p.Y), Number(row.Distance), Number(p.Field), baseline, Number(row.Before),
                    Number(row.After), Number(delta), status, comparable ? Flag(row.SignFlip) : "", Flag(status == Coverage.Lost),
                    Number(oldResiduals[j]), Number(newResiduals[j]), double.IsFinite(oldResiduals[j]) ? Flag(local) : ""));
            }
            switch (status)
            {
                case Coverage.Common: common += rows.Length; break;
                case Coverage.Lost: lost += rows.Length; break;
                case Coverage.Gained: gained += rows.Length; break;
                case Coverage.MissingBoth: neither += rows.Length; break;
                case Coverage.InvalidPosition: invalid += rows.Length; break;
            }
            signs += flips;
            residualFlips += localFlips;
            bool polarityKnown = before.Dominant.Exists && after.Dominant.Exists;
            bool flip = polarityKnown && Opposite(before.Dominant.Value, after.Dominant.Value);
            if (before.HasInterior)
            {
                eligible++;
                if (flip) reversed++;
                if (before.Amplitude > 0 && after.Amplitude == 0) flattened++;
                if (before.Ambiguous || after.Ambiguous) ambiguous++;
                maxAmplitudeChange = Max(maxAmplitudeChange, Abs(after.Amplitude - before.Amplitude));
                double shift = Abs(AlongShift(rows, before.Dominant, after.Dominant));
                if (double.IsFinite(shift) && shift > 0) { shifted++; maxShift = Max(maxShift, shift); }
            }
            var first = rows[0].Point;
            segments.WriteLine(string.Join(",", selection, run, first.Segment, Escape(first.Line), first.RecordId,
                rows[^1].Point.RecordId, rows.Length, Number(rows[^1].Distance), baseline, status,
                comparable ? flips.ToString(Invariant) : "", before.HasInterior ? localFlips.ToString(Invariant) : "",
                Number(before.Range), Number(after.Range), Number(after.Range - before.Range),
                Number(before.Amplitude), Number(after.Amplitude), Number(after.Amplitude - before.Amplitude),
                before.Polarity, after.Polarity, polarityKnown ? Flag(flip) : "",
                Feature(rows, before.Peak, after.Peak), Feature(rows, before.Trough, after.Trough),
                Feature(rows, before.Dominant, after.Dominant), Feature(rows, before.Maximum, after.Maximum),
                Feature(rows, before.Minimum, after.Minimum)));
            start = end;
        }
        token.ThrowIfCancellationRequested();
        stats["保护点基线"] = previous == null ? "网格化输入测点" : "上一步网格同位置回采";
        stats["保护点 / 共同有效"] = $"{samples.Length} / {common}";
        stats["保护点丢失 / 新增 / 双缺 / 坐标缺失"] = $"{lost} / {gained} / {neither} / {invalid}";
        stats["保护点磁场变号"] = signs.ToString(Invariant);
        stats["保护选段 / 可比较局部峰谷段"] = $"{selection} / {eligible}";
        if (common > 0) stats["保护点最大绝对变化 nT"] = Format(largest);
        if (eligible > 0)
        {
            stats["局部主极性反转 / 变平 / 正负并列"] = $"{reversed} / {flattened} / {ambiguous}";
            stats["局部残差变号点"] = residualFlips.ToString(Invariant);
            stats["局部主振幅最大绝对变化 nT"] = Format(maxAmplitudeChange);
            stats["局部主峰谷位置变化段"] = shifted.ToString(Invariant);
            if (shifted > 0) stats["局部主峰谷最大沿线位移 m"] = Format(maxShift);
        }
        if (signs + reversed + residualFlips > 0)
            warnings.Add($"保护点有 {signs} 处磁场变号、{residualFlips} 处相对端点连线的残差变号，{reversed} 段主极性反转。请结合原剖面核对 protected-points.csv 和 protected-segments.csv。");
        if (lost + gained + neither + invalid > 0)
            warnings.Add($"保护点有 {lost} 处回采丢失、{gained} 处新增、{neither} 处前后均缺测、{invalid} 处坐标无效。仅在连续共同有效位置比较峰谷。");
        if (flattened > 0 || ambiguous > 0)
            warnings.Add($"保护段有 {flattened} 段局部起伏变平，{ambiguous} 段正负振幅并列，需人工复核。");
        if (eligible == 0)
            warnings.Add("保护点中没有达到三个连续有效空间位置的选段，只能核对单点变化。");
    }
}
