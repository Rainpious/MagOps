using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MagOps.Infrastructure.Services;

public sealed record OasisMapOptions(string Executable, double Spacing, double Azimuth, int FirstCell,
    int CellStep, int LastCell, double StripLength, double[] Heights, string Format,
    int HanningPasses = OasisMapOptions.DefaultHanningPasses, double RtpAmplitudeInclination = 20)
{
    public OasisProjectionMode ProjectionMode { get; init; } = OasisProjectionMode.Auto;
    public OasisProjectionCheck? ExpectedProjection { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExpectedInputSha256 { get; init; }
    public const int DefaultHanningPasses = 3;
    public const double DefaultReductionInclinationThreshold = 30;
    public double ReductionInclinationThreshold { get; init; } = DefaultReductionInclinationThreshold;
    public static bool IsValidReductionThreshold(double value) => value is >= 0 and <= 90;
    public static bool UsesEquatorReduction(double inclination, double threshold) => Math.Abs(inclination) <= threshold;

    public OasisDisplayResolution Resolution { get; init; } = new();
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowContours { get; init; }
    public OasisMapScale Scale { get; init; } = new(OasisScaleMode.Native);
    public string AreaTitle { get; init; } = "";
}

public sealed record OasisMapProduct(string Engine, string GridDirectory, string OutputDirectory, string Name,
    string Unit, OasisMapGrid Grid, double Meridian, string Format, string Title)
{
    public OasisDisplayResolution Resolution { get; init; } = new();
    public OasisProjectionCheck? ProjectionCheck { get; init; }
    public string? NativeImage { get; init; }
    public double? ColourLimit { get; init; }
    public string SourceGrid { get; init; } = Name;
    public string AreaTitle { get; init; } = "";
    public int HanningPasses { get; init; }
    public OasisMapLegend? Legend { get; init; }
    public OasisMapLegend[] Comparison { get; init; } = [];
}

public static partial class OasisMapJob
{
    public static string FindEngine() => DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed)
        .SelectMany(drive => new[] { "Program Files (x86)", "Program Files" }.Select(folder =>
            Path.Combine(drive.Name, folder, "Geosoft", "Oasis montaj", "bin", "omscore.exe")))
        .FirstOrDefault(File.Exists) ?? "";

    private static string F(double value) => value.ToString("G17", CultureInfo.InvariantCulture);
    private static string Setting(string name, string value) => $"SETINI {name}=\"{value}\"\n";
    private static string ExportGrid(string name) => Setting("GRIDXYZ.GRD", name + ".grd") + Setting("GRIDXYZ.XYZ", name + ".xyz")
        + Setting("GRIDXYZ.INDEX", "NO") + Setting("GRIDXYZ.LABEL", "NO") + Setting("GRIDXYZ.XDEC", "1")
        + Setting("GRIDXYZ.YDEC", "1") + "GX gridxyz.gx\n";
    private const string OpenSurvey = "SETINI OPENXYZ.FILE=\"survey.xyz\"\nSETINI OPENXYZ.LINES=\"500\"\nSETINI OPENXYZ.CHANNELS=\"20\"\nGX OpenXYZ.gx\n";

    public static string Run(string csv, string parent, OasisMapOptions o, Action<OasisMapProduct> exportImage)
        => Run(csv, parent, o, (product, _) => exportImage(product), null, CancellationToken.None);

    public static string Run(string csv, string parent, OasisMapOptions o,
        Action<OasisMapProduct, CancellationToken> exportImage, IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(o.Executable) || !Path.GetFileName(o.Executable).Equals("omscore.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请指定本机 Oasis 的 omscore.exe。");
        if (!double.IsFinite(o.Spacing) || o.Spacing <= 0 || !double.IsFinite(o.Azimuth) || o.Azimuth < 0 || o.Azimuth >= 180 ||
            o.FirstCell < 1 || o.FirstCell > o.LastCell || o.CellStep < 1 || !double.IsFinite(o.StripLength) || o.StripLength <= 0 ||
            o.Heights.Length == 0 || o.Heights.Any(h => !double.IsFinite(h) || h < 0 || h > 100000) || o.Format is not ("PNG" or "JPG")
            || o.HanningPasses < 1 || o.HanningPasses > 100 || !double.IsFinite(o.RtpAmplitudeInclination) || Math.Abs(o.RtpAmplitudeInclination) > 90)
            throw new InvalidDataException("请核对测线参数、候选格距、上延距离和图像格式。");
        if (!OasisMapOptions.IsValidReductionThreshold(o.ReductionInclinationThreshold))
            throw new InvalidDataException("化极／化赤倾角阈值应为 0–90°。");
        o.Scale.Validate();
        o.Resolution.Validate();
        bool native = o.Scale.Mode == OasisScaleMode.Native;
        OasisColourTable? table = native ? null : o.Scale.Unified
            ? OasisMapPalette.Table
            : OasisColourTable.Read(o.Scale.Custom!.Table);
        progress?.Report("正在核验处理用 CSV 与测线数据…");
        string inputHash;
        OasisSurveyInput survey;
        using (File.OpenRead(csv))
        {
            inputHash = SourceHash(csv, token);
            if (o.ExpectedInputSha256 is { } expectedHash && inputHash != expectedHash)
                throw new InvalidDataException("测点文件在通道核对后发生变化，请重新核验后再成图。");
            survey = OasisSurveyInput.Read(csv, o.ProjectionMode, token);
        }
        var projection = survey.ProjectionCheck!;
        if (o.ExpectedProjection is { } expected && expected != projection)
            throw new InvalidDataException("坐标或投影与预检时不一致，请重新核验后再成图。");
        progress?.Report(projection.Summary);
        bool useEquator = OasisMapOptions.UsesEquatorReduction(survey.Inclination, o.ReductionInclinationThreshold);
        string reductionGrid = useEquator ? "rte" : "rtp";
        string reductionTitle = useEquator ? "化赤" : "化极";
        string reductionCommand = useEquator ? "REDE" : "REDP " + F(o.RtpAmplitudeInclination);
        var heights = o.Heights.Distinct().Order().ToArray();
        string id = $"Oasis_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}";
        string outputRoot = Path.GetFullPath(parent);
        string work = Path.Combine(outputRoot, id + ".working"), final = Path.Combine(outputRoot, id);
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(work);
        var attempts = new List<GridTrial>();
        // Rendering is shared with the processing workspace.
        try
        {
            progress?.Report(survey.IsLevelled ? "正在准备格网试算数据…" : "正在调用 Oasis 微调平并核验回读测点…");
            string prepared = Path.Combine(work, "input");
            Directory.CreateDirectory(prepared);
            string fieldFile = Prepare(prepared, survey, o, token, review: text => progress?.Report(text));
            var (selected, selectedGrid, cell) = SelectGrid(work, fieldFile, survey, o, attempts, progress, token);
            var set = new MapSet(work, selected, o, token);
            void Product(string name, string parentGrid, string unit, string title, OasisMapGrid? grid = null)
                => set.Product(name, parentGrid, unit, title, grid);
            Product("dt", "survey.dT", "nT", survey.IsLevelled ? "输入磁异常 dT" : "微调平后磁异常 dT", selectedGrid);
            selectedGrid = null;
            progress?.Report($"已选定 {cell} m 格距，正在执行汉宁滤波…");
            Hanning(o, selected, token);
            Product("hn", "dt", "nT", $"汉宁滤波（{o.HanningPasses} 遍）");
            void RunFilters(string stage, params (string Source, string Target, string Command, string Unit, string Title)[] filters)
            {
                Transform(o, selected, survey, stage, token, filters);
                foreach (var filter in filters)
                    Product(filter.Target, filter.Source, filter.Unit, filter.Title);
            }

            progress?.Report("正在计算" + reductionTitle + "…");
            RunFilters(reductionGrid, ("hn", reductionGrid, reductionCommand, "nT", reductionTitle));
            var comparisonInputs = set.ComparisonInputs;
            foreach (double h in heights)
            {
                token.ThrowIfCancellationRequested();
                string tag = "up_" + h.ToString("R", CultureInfo.InvariantCulture).Replace('.', '_');
                string source = h == 0 ? reductionGrid : tag;
                string stageTitle = h == 0 ? reductionTitle : $"{reductionTitle}后上延 {h:G} m";
                progress?.Report($"正在计算{stageTitle}及垂向导数…");
                var filters = new List<(string Source, string Target, string Command, string Unit, string Title)>();
                if (h > 0)
                    filters.Add((reductionGrid, tag, "CNUP " + F(h), "nT", stageTitle));
                else
                    set.OriginalSurface();

                string firstDerivative = tag + "_dz1";
                filters.Add((source, firstDerivative, "DRVZ 1", "nT/m", stageTitle + " · 一阶垂向导数"));
                filters.Add((source, tag + "_dz2", "DRVZ 2", "nT/m²", stageTitle + " · 二阶垂向导数"));
                RunFilters(tag + "_filters", filters.ToArray());
                comparisonInputs.Add(firstDerivative, h == 0 ? ["dt", tag, reductionGrid, firstDerivative]
                    : ["dt", reductionGrid, tag, firstDerivative]);
            }
            set.Write(csv, inputHash, table, survey, attempts, reductionGrid, reductionTitle, reductionCommand, exportImage, progress);
            token.ThrowIfCancellationRequested();
            CommitDirectory(work, final, token);
            return Path.Combine(parent, id);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Directory.Delete(work, recursive: true);
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Oasis 成图未完成。{ex.Message}\n本次日志：{work}", ex);
        }
    }

    internal static string SourceHash(string path, CancellationToken token)
    {
        using var source = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashDataAsync(source, token).AsTask().GetAwaiter().GetResult());
    }

    internal static string Prepare(string dir, OasisSurveyInput survey, OasisMapOptions o, CancellationToken token,
        Action<int, double, double>? onMicrolevel = null, Action<string>? review = null)
    {
        string source = Path.Combine(dir, "survey.xyz");
        using (var writer = new StreamWriter(source, false, Encoding.ASCII))
        {
            writer.WriteLine(survey.IsLevelled ? "/ X Y dT" : "/ X Y dTgz dT SampleId");
            int sampleId = 0;
            for (int i = 0; i < survey.Lines.Count; i++)
            {
                writer.WriteLine($"Line {i + 1}");
                foreach (var p in survey.Lines[i].Points)
                {
                    token.ThrowIfCancellationRequested();
                    writer.WriteLine($"{F(p.X)} {F(p.Y)} {F(p.Field)}" + (survey.IsLevelled ? "" : $" * {++sampleId}"));
                }
            }
        }
        WriteJson(dir, "lines.json", survey.Lines.Select((l, i) => new { oasisLine = i + 1, l.Name, l.Pass, l.TaskId, count = l.Points.Count }));
        if (survey.IsLevelled) return source;
        Template(dir, ["X", "Y", "dTgz", "dT", "SampleId"]);
        File.WriteAllLines(Path.Combine(dir, "field.o0"), ["[EXPORT XYZ]", "EXPORT X,NORMAL,20,7", "EXPORT Y,NORMAL,20,7",
            "EXPORT SampleId,NORMAL,16,0","EXPORT dTgz,NORMAL,22,10","EXPORT dcor_noise,NORMAL,22,10",
            "EXPORT dT,NORMAL,22,10","EXPORT miclev,NORMAL,22,10","WRITEDUMMY YES","WRITEHEADER YES","CSV_COMMASEPARATE NO","CLIPMAP NO","MAXPOINTS 0"], Encoding.ASCII);
        string script = OpenSurvey + Setting("miclev.Xchan", "X") + Setting("miclev.Ychan", "Y") + Setting("miclev.Ochan", "dTgz")
            + Setting("miclev.Nchan", "dcor_noise") + Setting("miclev.Space", F(o.Spacing)) + Setting("miclev.Dir", F(o.Azimuth))
            + Setting("miclev.Cell", F(o.Spacing / 5)) + Setting("miclev.Wlen", F(4 * o.Spacing))
            + Setting("miclev.OGRID", "original.grd") + Setting("miclev.NNOISE", "noise.grd") + "GX decorr.gx\n"
            + Setting("miclev.Mchan", "miclev") + "GX miclev.gx\n"
            + Setting("MATH.EXP", "dT=miclev;") + "GX math.gx\n"
            + Setting("EXPORT.FILE", "levelled.xyz") + Setting("EXPORT.TEMPLATE", "field.o0") + "GX export.gx\n";
        Execute(o.Executable, dir, "microlevel", script, token, "noise.grd", "original.grd", "survey.gdb", "levelled.xyz");
        return ReadLevelledLines(dir, survey, token, onMicrolevel, review);
    }

    private readonly record struct MicrolevelSample(double RmiPreLevelNt, double DecorrugationNoiseNt, double RmiMicrolevelledNt);

    private static string RestoreLevelledLines(string dir, OasisSurveyInput survey, CancellationToken token)
        => ReadLevelledLines(dir, survey, token, null);

    private static string ReadLevelledLines(string dir, OasisSurveyInput survey, CancellationToken token,
        Action<int, double, double>? onMicrolevel, Action<string>? review = null)
    {
        // EXPORT can omit the line headers. Match by original record ID, including stationary duplicate XY.
        var points = survey.Lines.SelectMany(line => line.Points).ToArray();
        var values = new double[points.Length];
        Array.Fill(values, double.NaN);
        var noise = new double[points.Length];
        var correction = new double[points.Length];
        foreach (string line in File.ReadLines(Path.Combine(dir, "levelled.xyz")))
        {
            token.ThrowIfCancellationRequested();
            string data = line.Trim();
            if (data.Length == 0 || data.StartsWith('/') || data.StartsWith("Line ", StringComparison.OrdinalIgnoreCase)) continue;
            var fields = data.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 7) throw new InvalidDataException("Oasis 微调平回读表与预期列数不符。");
            double N(int col) => double.TryParse(fields[col], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                && double.IsFinite(value) && Math.Abs(value) < 1e30 ? value
                : throw new InvalidDataException($"微调平回读第 {col + 1} 列无效，点号 {fields[2]}。");
            int id = int.Parse(fields[2], CultureInfo.InvariantCulture) - 1;
            if ((uint)id >= points.Length || double.IsFinite(values[id])) throw new InvalidDataException("Oasis 导出的点号越界或重复。");
            var p = points[id];
            // NCHAN is the preliminary decorrugation noise. MCHAN is the final profile.
            var result = new MicrolevelSample(N(3), N(4), N(6));
            if (Math.Abs(N(0) - p.X) > 0.001 || Math.Abs(N(1) - p.Y) > 0.001 ||
                Math.Abs(result.RmiPreLevelNt - p.Field) > 0.001)
                throw new InvalidDataException($"微调平输入回读未通过，测点 {id + 1}。");
            if (Math.Abs(N(5) - result.RmiMicrolevelledNt) > 0.001)
                throw new InvalidDataException($"微调平回读 dT 与 miclev 不一致，测点 {id + 1}。");
            values[id] = result.RmiMicrolevelledNt;
            noise[id] = result.DecorrugationNoiseNt;
            correction[id] = values[id] - result.RmiPreLevelNt;
            onMicrolevel?.Invoke(id, result.RmiMicrolevelledNt, result.DecorrugationNoiseNt);
        }
        if (values.Any(v => !double.IsFinite(v))) throw new InvalidDataException("微调平回读存在缺失测点。");
        WriteMicrolevelIndex(dir, survey, token);
        string summary = ReviewMicrolevel(dir, survey, correction, noise, token);
        review?.Invoke(summary);
        string path = Path.Combine(dir, "levelled-lines.xyz");
        using var writer = new StreamWriter(path, false, Encoding.ASCII);
        writer.WriteLine("/ X Y dT");
        int index = 0;
        for (int i = 0; i < survey.Lines.Count; i++)
        {
            writer.WriteLine($"Line {i + 1}");
            foreach (var p in survey.Lines[i].Points)
            {
                token.ThrowIfCancellationRequested();
                writer.WriteLine($"{F(p.X)} {F(p.Y)} {F(values[index++])}");
            }
        }
        return path;
    }

    private static void Template(string dir, string[] channels) => File.WriteAllLines(Path.Combine(dir, "survey.i0"),
        new[] { "[IMPORT XYZ]" }.Concat(channels.Select((c, i) => $"IMPORT {i + 1},NORMAL,{c},DOUBLE")), Encoding.ASCII);

    private static string DrawDefault(string engine, string dir, string name, int width, OasisDisplayResolution resolution, CancellationToken token)
    {
        // GRIDIMG uses the active installation's colour table and zoning. Never set COLOR or ZONE here.
        string script = Setting("GRIDIMG.NEW", "1") + Setting("GRIDIMG.IMAGE", name + ".grd")
            + Setting("GRIDIMG.REG", "0") + "GX gridimg.gx\n";
        return ExportMap(engine, dir, name, width, script, token, resolution);
    }

    public static string DrawNative(OasisMapProduct product, IEnumerable<string> colourZones)
        => DrawNative(product, colourZones, CancellationToken.None);

    public static string DrawNative(OasisMapProduct product, IEnumerable<string> colourZones, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        File.WriteAllLines(Path.Combine(product.GridDirectory, product.SourceGrid + ".zon"), colourZones, Encoding.ASCII);
        return DrawWithTable(product.Engine, product.GridDirectory, product.SourceGrid, product.Grid.Width, token);
    }

    private static string DrawWithTable(string engine, string dir, string name, int width, CancellationToken token)
    {
        string script = Setting("GRIDIMG1.NEW", "1") + Setting("GRIDIMG1.GRID", name + ".grd")
            + Setting("GRIDIMG1.COLOR", name + ".zon") + Setting("GRIDIMG1.REG", "0") + "GX gridimg1.gx\n";
        return ExportMap(engine, dir, name, Math.Max(width, 32), script, token);
    }

    private static string ExportMap(string engine, string dir, string name, int width, string script,
        CancellationToken token, OasisDisplayResolution? resolution = null)
    {
        string image = name + "_native.png";
        var expected = new List<string> { name + ".map" };
        void Export(string path, int pixels)
        {
            script += Setting("EXPMAP.MODE", "1") + Setting("EXPMAP.ALL", "1") + Setting("EXPMAP.FILE", path)
                + Setting("EXPMAP.FORMAT", "PNG") + Setting("EXPMAP.SIZEX", F(pixels))
                + Setting("EXPMAP.SIZEY", "0") + Setting("EXPMAP.BITS", "24") + "GX expmap.gx\n";
            expected.Add(path);
            expected.Add(path + ".xml");
        }
        // Keep the original reference extent and ITR. Only EXPMAP changes display density.
        Export(image, width);
        if (resolution != null)
            foreach (int factor in resolution.HighDefinition())
                Export(OasisDisplayResolution.NativePath(image, factor), checked(width * factor));
        Execute(engine, dir, name + "_paint", script, token, expected.ToArray());
        return Path.Combine(dir, image);
    }

    private static void Execute(string exe, string dir, string name, string script, CancellationToken token, params string[] expected)
    {
        token.ThrowIfCancellationRequested();
        File.WriteAllText(Path.Combine(dir, name + ".gs"), "INTERACTIVE OFF\n" + script, Encoding.ASCII);
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(name + ".gs");
        using var process = Process.Start(start) ?? throw new IOException("无法启动 Oasis。");
        var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
        var elapsed = Stopwatch.StartNew();
        bool finished = process.WaitForExit(50);
        while (!finished && !token.IsCancellationRequested && elapsed.ElapsedMilliseconds < 600000)
            finished = process.WaitForExit(50);
        if (!finished)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            process.WaitForExit();
        }
        string log = output.GetAwaiter().GetResult() + Environment.NewLine + errors.GetAwaiter().GetResult();
        token.ThrowIfCancellationRequested();
        File.WriteAllText(Path.Combine(dir, name + ".log"), log);
        if (!finished || process.ExitCode != 0 || expected.Any(f => !File.Exists(Path.Combine(dir, f)) || new FileInfo(Path.Combine(dir, f)).Length == 0))
            throw new IOException($"阶段 {name} 失败，见 {name}.log。");
    }

    private static void WriteJson(string dir, string name, object value) => File.WriteAllText(Path.Combine(dir, name),
        JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) }));
}
