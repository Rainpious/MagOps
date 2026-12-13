using System.Drawing;
using System.Security.Cryptography;
using System.Text;

namespace MagOps.Infrastructure.Services;

public sealed record OasisColourRange(double Low, double High)
{
    public void Validate()
    {
        if (!double.IsFinite(High - Low) || Low >= High || Low <= -1e30 || High >= 1e30)
            throw new InvalidDataException("每个量纲的下限必须小于上限，且均为有效数值。");
    }
}

public sealed record OasisCustomColours(string Table, OasisColourRange Field, OasisColourRange First,
    OasisColourRange Second, double Gamma)
{
    public OasisColourRange Range(string unit) => unit switch
    {
        "nT" => Field, "nT/m" => First, "nT/m²" => Second,
        _ => throw new InvalidDataException($"未知量纲 {unit}")
    };

    public void Validate()
    {
        Field.Validate(); First.Validate(); Second.Validate();
        if (Gamma is not (>= .2 and <= 5)) throw new InvalidDataException("异常增强 γ 请填写 0.2 到 5 之间的数。");
        if (!File.Exists(Table) || !Path.GetExtension(Table).Equals(".tbl", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择有效的 Oasis .tbl 色卡。");
    }
}

public sealed record OasisColourTable(string Name, string Source, string Sha256, int[] Rgb)
{
    public static string Folder(string engine) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(engine)!, "..", "tbl"));

    internal static OasisColourTable Read(string file)
    {
        byte[] data = File.ReadAllBytes(file);
        string[] lines = Encoding.ASCII.GetString(data).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 3 || lines.Length > 4097) throw new InvalidDataException("色卡需要 2 至 4096 级。");
        string[] Fields(string row) => row.Trim('{', '}').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string header = string.Join(" ", Fields(lines[0])).ToLowerInvariant();
        int[] colours = lines.Skip(1).Select(line =>
        {
            var c = Fields(line).Select(byte.Parse).ToArray();
            return (header, c.Length) switch
            {
                ("red green blue", 3) => Pack(c[0], c[1], c[2]),
                ("cyn mag yel" or "cyan magenta yellow", 3) => Pack(255-c[0], 255-c[1], 255-c[2]),
                ("blk cyn mag yel" or "black cyan magenta yellow", 4) =>
                    Pack((255-c[1])*(255-c[0])/255, (255-c[2])*(255-c[0])/255, (255-c[3])*(255-c[0])/255),
                _ => throw new InvalidDataException("请选择 RGB、CMY 或 CMYK 格式的 Oasis TBL 色卡。")
            };
        }).ToArray();
        return new(Path.GetFileName(file), Path.GetFullPath(file), Convert.ToHexString(SHA256.HashData(data)), colours);
    }

    internal static int Pack(int r, int g, int b) => (r << 16) | (g << 8) | b;

    internal static OasisColourTable Match(string engine, int[] rgb)
    {
        var folder = Folder(engine);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"找不到当前 Oasis 色卡目录 {folder}");
        var matches = new List<OasisColourTable>();
        foreach (string path in Directory.EnumerateFiles(folder, "*.tbl"))
        {
            try
            {
                var candidate = Read(path);
                if (candidate.Rgb.SequenceEqual(rgb)) matches.Add(candidate);
            }
            catch (Exception e) when (e is FormatException or OverflowException or InvalidDataException) { }
        }
        if (matches.Count != 1)
            throw new InvalidDataException($"原生 ITR 在 {folder} 找到 {matches.Count} 份匹配色卡，无法唯一确认。请检查 Oasis 默认色卡或选择自定义色标。");
        return matches[0];
    }
}

// Breaks contains only the N-1 interior upper edges. The outside colours extend to both tails.
public sealed record OasisColourTransform(string Method, int? OasisZone, double Low, double High,
    double[] Breaks, string[] Colours, string ZoneFile, string ZoneSha256, string? NativeMap)
{
    public int Index(double value)
    {
        int i = Array.BinarySearch(Breaks, value);
        return i < 0 ? ~i : i;
    }

    public static (OasisColourTable Table, OasisColourTransform Transform) FromNative(
        string engine, string mapPath, string root, double low, double high, OasisColourTable? previous = null)
    {
        // GRIDIMG writes a versioned ITR to the image aggregate in a new, single-grid MAP.
        // Accept only a validated ITR v2. Never synthesize classes from sample quantiles.
        byte[] bytes = File.ReadAllBytes(mapPath);
        int pos = bytes.AsSpan().IndexOf("ITR "u8);
        int Int(int offset) => BitConverter.ToInt32(bytes, pos + offset);
        InvalidDataException Unsupported() => new($"无法核实 {Path.GetFileName(mapPath)} 中的 Oasis ITR 颜色变换，已停止导出。");
        if (pos < 0 || pos > bytes.Length - 28 || Int(4) != 2 || Int(8) is not (2 or 3)) throw Unsupported();
        int n = Int(12);
        if (n is < 2 or > 4096 || pos > bytes.Length - 28 - 12*n) throw Unsupported();
        bool cmy = Int(8) == 3;
        int[] rgb = new int[n];
        for (int i = 0; i < n; i++)
        {
            int start = pos + 16 + 4*i;
            if (bytes[start+3] != 1) throw Unsupported();
            int Channel(int offset) => cmy ? 255 - bytes[start+offset] : bytes[start+offset];
            rgb[i] = OasisColourTable.Pack(Channel(0), Channel(1), Channel(2));
        }
        double Edge(int i) => BitConverter.ToDouble(bytes, pos + 16 + 4*n + 8*i);
        if (!(Edge(0) <= -1e30 && Edge(n) >= 1e30)) throw Unsupported();
        double[] breaks = Enumerable.Range(1, n-1).Select(Edge).ToArray();
        int zone = Int(24 + 12*n);
        string method = zone switch
        {
            1 => "线性", 2 => "正态分布", 3 => "直方图均衡", 5 => "对数线性", _ => throw Unsupported()
        };
        var table = previous ?? OasisColourTable.Match(engine, rgb);
        if (!table.Rgb.SequenceEqual(rgb)) throw new InvalidDataException("同一批图件的 Oasis 默认色卡发生了变化。");
        var transform = Save(root, Path.ChangeExtension(mapPath, ".zon"), table, low, high, breaks, method, zone,
            Path.GetRelativePath(root, mapPath));
        return (table, transform);
    }

    internal static OasisColourTransform Managed(string root, string path, OasisColourTable table,
        OasisColourRange range, string method, double? gamma)
    {
        double[] edges = new double[table.Rgb.Length - 1];
        for (int i = 0; i < edges.Length; i++)
        {
            // Midpoints between the legacy 256 LUT entries, including its zero at index 128.
            if (gamma is null)
                edges[i] = (i + .5 - 128) / (i < 128 ? 128 : 127) * range.High;
            else
            {
                double t = (i + 1d) / table.Rgb.Length;
                double pivot = Math.Clamp(-range.Low / (range.High - range.Low), 0, 1);
                double fraction = t < pivot ? pivot * (1 - Math.Pow(1 - t / pivot, 1 / gamma.Value))
                    : pivot + (1 - pivot) * Math.Pow((t - pivot) / (1 - pivot), 1 / gamma.Value);
                edges[i] = range.Low + fraction * (range.High - range.Low);
            }
        }
        return Save(root, path, table, range.Low, range.High, edges, method, null, null);
    }

    private static OasisColourTransform Save(string root, string path, OasisColourTable table, double low,
        double high, double[] edges, string method, int? zone, string? map)
    {
        if (edges.Any(v => !double.IsFinite(v) || Math.Abs(v) >= 1e30) ||
            edges.Zip(edges.Skip(1)).Any(p => p.First > p.Second))
            throw new InvalidDataException("颜色分级边界无效。");
        // Oasis ZON lists the upper edge of each colour. Its final edge is a sentinel.
        var lines = new List<string> { "{zone cyn mag yel}" };
        for (int i = 0; i < table.Rgb.Length; i++)
        {
            Color c = Color.FromArgb(table.Rgb[i]);
            double end = i < edges.Length ? edges[i] : 1e32;
            lines.Add(FormattableString.Invariant($"{end:G17} {255-c.R} {255-c.G} {255-c.B}"));
        }
        File.WriteAllLines(path, lines, Encoding.ASCII);
        return new(method, zone, low, high, edges, table.Rgb.Select(c => $"#{c:X6}").ToArray(),
            Path.GetRelativePath(root, path), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), map);
    }
}
