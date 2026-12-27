using static System.Math;

namespace MagOps.Core.Processing;

internal sealed partial class CleaningRun
{
    // For a very dense line, sorting every 2*halfWindowM interval independently is quadratic.
    // The Fenwick tree tracks ranks in a moving window. Two sorted sequences of distances
    // from the median (left and right) also yield the exact MAD, without losing precision by binning.
    private sealed class ResidualWindow
    {
        private readonly double[] source, ordered;
        private readonly int[] frequencies;
        private readonly int topBit;
        private int start, end;

        public ResidualWindow(double[] source, int first, int last)
        {
            this.source = source;
            start = end = first;
            ordered = source[first..last];
            Array.Sort(ordered);
            frequencies = new int[ordered.Length + 1];
            topBit = 1 << System.Numerics.BitOperations.Log2((uint)ordered.Length);
        }

        private void Change(double value, int delta)
        {
            int i = Array.BinarySearch(ordered, value) + 1;
            if (i <= 0) throw new InvalidOperationException("调平窗口中存在无效残差。");
            for (; i < frequencies.Length; i += i & -i) frequencies[i] += delta;
        }

        private double AtRank(int rank)
        {
            int i = 0;
            for (int step = topBit; step != 0; step >>= 1)
            {
                int j = i + step;
                if (j >= frequencies.Length || frequencies[j] > rank) continue;
                rank -= frequencies[j];
                i = j;
            }
            return ordered[i];
        }

        public (double Median, double Mad) Measure(int first, int last)
        {
            while (start < first && start < end) Change(source[start++], -1);
            if (start < first) start = end = first;
            while (end < last) Change(source[end++], 1);
            int count = end - start;
            int lower = (count - 1) / 2, upper = count / 2;
            double median = (AtRank(lower) + AtRank(upper)) / 2;
            int left = lower + 1, right = count - left;
            double Left(int k) => median - AtRank(left - k - 1);
            double Right(int k) => AtRank(left + k) - median;
            double DeviationAt(int rank)
            {
                int lo = Max(0, rank + 1 - right), hi = Min(rank + 1, left);
                while (lo <= hi)
                {
                    int a = lo + (hi - lo) / 2, b = rank + 1 - a;
                    if (a > 0 && b < right && Left(a - 1) > Right(b)) hi = a - 1;
                    else if (b > 0 && a < left && Right(b - 1) > Left(a)) lo = a + 1;
                    else return Max(a == 0 ? 0 : Left(a - 1), b == 0 ? 0 : Right(b - 1));
                }
                throw new InvalidOperationException("调平窗口无法计算中位绝对偏差。");
            }
            double mad = DeviationAt(lower);
            if (lower != upper) mad = (mad + DeviationAt(upper)) / 2;
            return (median, mad);
        }
    }
}
