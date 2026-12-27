using System.Globalization;

namespace MagOps.Infrastructure.Services;

internal sealed record ClipRegion(double MinX,double MaxX,double MinY,double MaxY,(double X,double Y)[] Polygon)
{
    internal static ClipRegion Parse(IReadOnlyDictionary<string,string> values)
    {
        double Read(string text) => double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out double x)
            && double.IsFinite(x) ? x : throw new InvalidDataException("裁切坐标必须为有限的投影坐标数值。");
        double Bound(string key,double fallback) => string.IsNullOrWhiteSpace(values.GetValueOrDefault(key))
            ? fallback : Read(values[key]);
        var polygon = new List<(double,double)>();
        foreach (var pair in (values.GetValueOrDefault("polygon") ?? "").Split([',','，',';','；','\n'],StringSplitOptions.RemoveEmptyEntries))
        {
            var xy = pair.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if (xy.Length != 2) throw new InvalidDataException("请用空格分隔 X 和 Y，逗号分隔顶点。");
            polygon.Add((Read(xy[0]),Read(xy[1])));
        }
        var minX = Bound("minX",double.NegativeInfinity);
        var maxX = Bound("maxX",double.PositiveInfinity);
        var minY = Bound("minY",double.NegativeInfinity);
        var maxY = Bound("maxY",double.PositiveInfinity);
        if (minX >= maxX || minY >= maxY) throw new InvalidDataException("裁切范围的最大值须大于最小值。");
        if (polygon.Count == 0 && !new[] { minX,maxX,minY,maxY }.Any(double.IsFinite))
            throw new InvalidDataException("至少指定一个裁切边界或多边形。");
        if (polygon.Count > 0 && polygon.Distinct().Count() < 3)
            throw new InvalidDataException("至少给出三个不同的顶点。");
        return new(minX,maxX,minY,maxY,polygon.ToArray());
    }

    internal bool Contains(double x,double y)
    {
        if (x < MinX || x > MaxX || y < MinY || y > MaxY) return false;
        if (Polygon.Length == 0) return true;
        bool inside = false;
        var a = Polygon[^1];
        foreach (var b in Polygon)
        {
            double cross = (b.X-a.X)*(y-a.Y) - (b.Y-a.Y)*(x-a.X);
            if (Math.Abs(cross) <= 1e-8 && (x-a.X)*(x-b.X) <= 0 && (y-a.Y)*(y-b.Y) <= 0) return true;
            if ((a.Y > y) != (b.Y > y) && x < a.X + (b.X-a.X)*(y-a.Y)/(b.Y-a.Y)) inside = !inside;
            a = b;
        }
        return inside;
    }
}

internal static class ProcessingGridTools
{
    internal static OasisMapGrid Clip(OasisMapGrid g,ClipRegion region,CancellationToken token)
    {
        var v = (float[])g.Values.Clone();
        for (int row = 0; row < g.Height; row++)
        {
            token.ThrowIfCancellationRequested();
            for (int col = 0; col < g.Width; col++)
            {
                int i = row * g.Width + col;
                if (float.IsFinite(v[i]) && !region.Contains(g.X+col*g.Cell,g.Y+row*g.Cell)) v[i] = float.NaN;
            }
        }
        if (v.Count(float.IsFinite) < 2) throw new InvalidDataException("裁切后有效格点不足。");
        return g with { Values = v };
    }

    // Build a grey-level component tree by activating pixels in descending (opening)
    // or ascending (closing) order. Disjoint sets accelerate root lookup. The separate
    // parent tree retains the first qualifying ancestor, including equal-height plateaus.
    internal static OasisMapGrid Area(OasisMapGrid grid,int threshold,bool eight,string order,CancellationToken token)
    {
        if (threshold <= 1) return grid with { Values = (float[])grid.Values.Clone() };
        int width = grid.Width, height = grid.Height, n = grid.Values.Length;
        var active = new int[n];
        var size = new int[n];
        var parent = new int[n];
        var v = (float[])grid.Values.Clone();
        var sorted = new int[v.Count(float.IsFinite)];
        var levels = new float[sorted.Length];
        int Find(int index)
        {
            while (active[index] != index)
            {
                active[index] = active[active[index]];
                index = active[index];
            }
            return index;
        }
        void Filter(bool opening)
        {
            int count = 0;
            Array.Fill(active,-1);
            for (int i = 0; i < n; i++)
                if (float.IsFinite(v[i]))
                {
                    sorted[count] = i;
                    levels[count++] = opening ? -v[i] : v[i];
                }
            token.ThrowIfCancellationRequested();
            Array.Sort(levels,sorted);
            for (int j = 0; j < sorted.Length; j++)
            {
                if ((j & 4095) == 0) token.ThrowIfCancellationRequested();
                int p = sorted[j], x = p % width, y = p / width;
                active[p] = parent[p] = p;
                size[p] = 1;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if ((dx == 0 && dy == 0) || (!eight && dx != 0 && dy != 0) ||
                        (uint)(x+dx) >= width || (uint)(y+dy) >= height) continue;
                    int candidate = p + dx + dy*width;
                    if (active[candidate] < 0) continue;
                    int root = Find(candidate);
                    if (root == p) continue;
                    size[p] += size[root];
                    parent[root] = active[root] = p;
                }
            }
            for (int j = sorted.Length-1; j >= 0; j--)
            {
                int p = sorted[j];
                if (size[p] < threshold) v[p] = v[parent[p]];
            }
        }
        switch (order)
        {
            case "先开后闭": Filter(true); Filter(false); break;
            case "先闭后开": Filter(false); Filter(true); break;
            case "只开": Filter(true); break;
            case "只闭": Filter(false); break;
            default: throw new InvalidDataException("未选择面积开闭顺序。");
        }
        return grid with { Values = v };
    }

    internal static double Sample(OasisMapGrid g,double x,double y)
    {
        double u = (x - g.X)/g.Cell, v = (y - g.Y)/g.Cell;
        if (u < 0 || v < 0 || u > g.Width-1 || v > g.Height-1) return double.NaN;
        int i = Math.Min((int)u,g.Width-2), j = Math.Min((int)v,g.Height-2);
        double Interpolate(double a,double b,double t) => t == 0 ? a : t == 1 ? b : a + t*(b-a);
        int k = j*g.Width+i;
        return Interpolate(Interpolate(g.Values[k],g.Values[k+1],u-i),
            Interpolate(g.Values[k+g.Width],g.Values[k+g.Width+1],u-i),v-j);
    }

    internal static bool Aligned(OasisMapGrid a,OasisMapGrid b) => a.Width == b.Width && a.Height == b.Height &&
        a.Cell == b.Cell && a.X == b.X && a.Y == b.Y;
}
