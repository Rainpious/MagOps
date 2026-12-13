using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MagOps.Infrastructure.Services;

public sealed record OasisMapOptions(string Executable, double Spacing, double Azimuth, int FirstCell,
    int CellStep, int LastCell, double StripLength, double[] Heights, string Format,
    int HanningPasses = 5, double RtpAmplitudeInclination = 20)
{
    public const double DefaultReductionInclinationThreshold = 20;
    public double ReductionInclinationThreshold { get; init; } = DefaultReductionInclinationThreshold;
    public static bool IsValidReductionThreshold(double value) => value is >= 0 and <= 90;
    public static bool UsesEquatorReduction(double inclination, double threshold) => Math.Abs(inclination) < threshold;

    public OasisDisplayResolution Resolution { get; init; } = new();
    public OasisMapScale Scale { get; init; } = new(OasisScaleMode.Native);
    public string AreaTitle { get; init; } = "";
}

public sealed record OasisMapProduct(string Engine, string GridDirectory, string OutputDirectory, string Name,
    string Unit, OasisMapGrid Grid, double Meridian, string Format, string Title)
{
    public OasisDisplayResolution Resolution { get; init; } = new();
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
        string inputHash = SourceHash(csv, token);
        var survey = OasisSurveyInput.Read(csv, token);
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
        var products = new List<(string Name, string Title, string ParentGrid, string Unit, string Path)>();
        var limits = new Dictionary<string, double>();
        var legends = new Dictionary<string, OasisMapLegend>();
        var artifacts = new Dictionary<string, string>();
        var display = new Dictionary<string, object>();
        var pngDimensions = new Dictionary<string, object>();
        var comparisons = new List<string>();
        try
        {
            progress?.Report(survey.IsLevelled ? "正在准备格网试算数据…" : "正在调用 Oasis 微调平并核验回读测点…");
            string prepared = Path.Combine(work, "input");
            Directory.CreateDirectory(prepared);
            string fieldFile = Prepare(prepared, survey, o, token);
            var (selected, selectedGrid, cell) = SelectGrid(work, fieldFile, survey, o, attempts, progress, token);
            string maps = Path.Combine(work, "maps");
            Directory.CreateDirectory(maps);
            // Common scales require seeing all products before exporting. Reuse a bounded set of grids.
            const long cacheLimit = 8_000_000;
            long cachedCells = 0;
            var cachedGrids = new Dictionary<string, OasisMapGrid>();
            void Product(string name, string parentGrid, string unit, string title, OasisMapGrid? grid = null)
            {
                token.ThrowIfCancellationRequested();
                string path = Path.Combine(selected, name);
                grid ??= OasisMapGrid.Read(path + ".grd", path + ".xyz", token);
                if (o.Scale.Unified)
                {
                    double candidate = o.Scale.Candidate(grid.Values, unit);
                    limits[unit] = Math.Max(limits.GetValueOrDefault(unit), candidate);
                }
                products.Add((name, title, parentGrid, unit, path));
                if ((name != "hn" || heights[0] == 0) && cachedCells + grid.Values.LongLength <= cacheLimit)
                {
                    cachedGrids.Add(path, grid);
                    cachedCells += grid.Values.LongLength;
                }
            }
            Product("dt", "survey.dT", "nT", "微调平后磁异常 dT", selectedGrid);
            selectedGrid = null;
            progress?.Report($"已选定 {cell} m 格距，正在执行汉宁滤波…");
            Execute(o.Executable, selected, "hanning", Setting("GRIDFILT.GRD", "dt.grd") + Setting("GRIDFILT.NEW", "hn.grd")
                + Setting("GRIDFILT.FILTSTR", "0.06,0.10,0.06,0.10,0.36,0.10,0.06,0.10,0.06") + Setting("GRIDFILT.PASS", F(o.HanningPasses))
                + Setting("GRIDFILT.MULT", "1") + Setting("GRIDFILT.DUMMY", "INTERPOLATE") + "GX gridfilt.gx\n" + ExportGrid("hn"), token, "hn.grd", "hn.xyz");
            Product("hn", "dt", "nT", $"汉宁滤波（{o.HanningPasses} 遍）");
            void RunFilters(string stage, params (string Source, string Target, string Command, string Unit, string Title)[] filters)
            {
                var script = new StringBuilder();
                foreach (var filter in filters)
                {
                    File.WriteAllLines(Path.Combine(selected, filter.Target + ".con"),
                        [filter.Target, "0", F(survey.Inclination), F(survey.GridDeclination), F(survey.TotalField), filter.Command + " /"], Encoding.ASCII);
                    script.Append(Setting("MAGMAP1.INGRD", filter.Source + ".grd")).Append(Setting("MAGMAP1.OUTGRD", filter.Target + ".grd"))
                        .Append(Setting("MAGMAP1.CONFIL", filter.Target + ".con")).Append(Setting("MAGMAP1.PEX", "25")).Append(Setting("MAGMAP1.PREP", "0"))
                        .Append("GX magmap1.gx\n").Append(ExportGrid(filter.Target));
                }
                Execute(o.Executable, selected, stage, script.ToString(), token,
                    filters.SelectMany(f => new[] { f.Target + ".grd", f.Target + ".xyz" }).ToArray());
                foreach (var filter in filters)
                    Product(filter.Target, filter.Source, filter.Unit, filter.Title);
            }

            progress?.Report("正在计算" + reductionTitle + "…");
            RunFilters(reductionGrid, ("hn", reductionGrid, reductionCommand, "nT", reductionTitle));
            var comparisonInputs = new Dictionary<string, string[]>();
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
                    products.Add((tag, "汉宁滤波（原观测面）", "hn", "nT", Path.Combine(selected, "hn")));

                string firstDerivative = tag + "_dz1";
                filters.Add((source, firstDerivative, "DRVZ 1", "nT/m", stageTitle + " · 一阶垂向导数"));
                filters.Add((source, tag + "_dz2", "DRVZ 2", "nT/m²", stageTitle + " · 二阶垂向导数"));
                RunFilters(tag + "_filters", filters.ToArray());
                comparisonInputs.Add(firstDerivative, h == 0 ? ["dt", tag, reductionGrid, firstDerivative]
                    : ["dt", reductionGrid, tag, firstDerivative]);
            }
            // Apply the common scale for each unit to all comparable products.
            foreach (string unit in limits.Keys.ToArray())
                limits[unit] = o.Scale.FinalLimit(limits[unit]);
            (int Width, int Height, double X, double Y, double Cell)? footprint = null;
            foreach (var item in products.Where(p => p.Name != "hn"))
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"正在导出图片 {o.Resolution.ImageMultiplier}×、KMZ {o.Resolution.KmzMultiplier}×（{item.Title}）…");
                var grid = cachedGrids.Remove(item.Path, out var cached)
                    ? cached : OasisMapGrid.Read(item.Path + ".grd", item.Path + ".xyz", token);
                var geometry = (grid.Width, grid.Height, grid.X, grid.Y, grid.Cell);
                if (footprint == null) o.Resolution.ValidateRasterSize(grid);
                footprint ??= geometry;
                if (footprint != geometry) throw new InvalidDataException($"图幅与 dT 网格不一致：{item.Name}");
                double? limit = o.Scale.Unified ? limits[item.Unit] : null;
                string? nativeImage = null;
                OasisColourTransform transform;
                if (native)
                {
                    nativeImage = DrawDefault(o.Executable, selected, Path.GetFileName(item.Path), grid.Width, o.Resolution, token);
                    var valid = grid.Values.Where(float.IsFinite);
                    (table, transform) = OasisColourTransform.FromNative(o.Executable, item.Path + ".map",
                        work, valid.Min(), valid.Max(), table);
                }
                else
                {
                    var range = limit is double l ? new OasisColourRange(-l, l) : o.Scale.Custom!.Range(item.Unit);
                    transform = OasisColourTransform.Managed(work, item.Path + ".zon", table!, range,
                        o.Scale.Method(item.Unit), o.Scale.Unified ? null : o.Scale.Custom!.Gamma);
                    // Keep an editable Oasis map for the optional scales too, using the exact saved zones.
                    DrawWithTable(o.Executable, selected, Path.GetFileName(item.Path), grid.Width, token);
                    transform = transform with { NativeMap = Path.GetRelativePath(work, item.Path + ".map") };
                }
                var legend = new OasisMapLegend(item.Name, item.Title, item.Unit, limit, transform.Method,
                    grid.Values.Count(float.IsFinite), native ? 0 :
                        grid.Values.Count(v => float.IsFinite(v) && (v < transform.Low || v > transform.High)))
                    { Transform = transform, Palette = table!.Name, Extent = OasisPlotExtent.Read(grid, nativeImage) };
                legends.Add(item.Name, legend);
                OasisMapLegend[] comparison = [];
                if (comparisonInputs.TryGetValue(item.Name, out var panelNames))
                {
                    comparison = panelNames.Select(name => legends[name]).ToArray();
                    comparisons.Add(item.Name[..^4] + "_comparison." + o.Format.ToLowerInvariant());
                }
                exportImage(new(o.Executable, selected, maps, item.Name, item.Unit, grid, survey.Meridian, o.Format, item.Title)
                    { Resolution = o.Resolution, NativeImage = nativeImage, ColourLimit = limit, SourceGrid = Path.GetFileName(item.Path), Legend = legend, Comparison = comparison,
                      AreaTitle = string.IsNullOrWhiteSpace(o.AreaTitle) ? Path.GetFileName(csv) : o.AreaTitle.Trim(),
                      HanningPasses = o.HanningPasses }, token);
                // Callers may request numeric grids only. Record only files that were actually produced.
                void Record(string path)
                {
                    if (!File.Exists(path)) return;
                    string relative = Path.GetRelativePath(work, path);
                    artifacts[relative] = SourceHash(path, token);
                    if (Path.GetDirectoryName(path) == maps && path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        using var file = File.OpenRead(path);
                        Span<byte> header = stackalloc byte[24];
                        file.ReadExactly(header);
                        pngDimensions[relative] = new
                        {
                            width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..]),
                            height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..])
                        };
                    }
                }
                Record(item.Path + "_native.png");
                if (native)
                    foreach (int factor in o.Resolution.HighDefinition())
                        Record(OasisDisplayResolution.NativePath(nativeImage!, factor));
                string imageLayer = Path.Combine(selected, item.Name + "_display.png");
                Record(imageLayer);
                if (File.Exists(imageLayer))
                    display[item.Name] = new
                    {
                        grid.Width, grid.Height, computationCellMetres = grid.Cell,
                        image = o.Resolution.ImagePixels(grid), kmz = o.Resolution.KmzPixels(grid),
                        imageLayer = Path.GetRelativePath(work, imageLayer),
                        renderMethod = native ? "Oasis GRIDIMG / EXPMAP" : "Bilinear grid display with saved ZON",
                        extent = legend.Extent
                    };
                Record(item.Path + ".map");
                Record(Path.Combine(maps, item.Name + "." + o.Format.ToLowerInvariant()));
                Record(Path.Combine(maps, item.Name + ".kmz"));
                if (comparison.Length > 0) Record(Path.Combine(maps, comparisons[^1]));
                if (SourceHash(item.Path + ".zon", token) != transform.ZoneSha256)
                    throw new IOException("成图期间颜色变换文件发生变化。");
            }
            progress?.Report("正在核验源文件并保存成果…");
            if (SourceHash(csv, token) != inputHash) throw new IOException("运行期间源 CSV 发生变化。");
            var version = FileVersionInfo.GetVersionInfo(o.Executable);
            if (!o.Scale.Unified && SourceHash(table!.Source, token) != table.Sha256)
                throw new IOException("运行期间色卡发生变化。");
            var palette = new Dictionary<string, object>
            {
                ["mode"] = o.Scale.ModeName, ["name"] = table!.Name, ["source"] = table.Source,
                ["sha256"] = table.Sha256, ["distribution"] = legends.Values.Select(l => l.Method).Distinct().ToArray()
            };
            if (o.Scale.Unified)
            {
                palette["version"] = OasisMapPalette.Version;
                palette["center"] = 0;
                palette["symmetricLimitsByUnit"] = limits;
            }
            WriteJson(work, "result.json", new
            {
                source = Path.GetFullPath(csv),
                sha256 = inputHash,
                options = o,
                engineVersion = version.FileVersion,
                engineProductVersion = version.ProductVersion,
                magOpsVersion = typeof(OasisMapJob).Assembly.GetName().Version?.ToString(),
                inputStage = survey.IsLevelled ? "dT" : survey.RigaiDerivation is null ? "dTgz" : "rigai",
                survey.SourceChannels,
                survey.RigaiDerivation,
                survey.Meridian,
                survey.Inclination,
                reduction = new
                {
                    method = reductionGrid,
                    title = reductionTitle,
                    inclinationSource = survey.RigaiDerivation is null
                        ? "CSV Inc 有效测点的平均值"
                        : "根据实测经纬度、海拔和采集日期计算 IGRF，取有效测点倾角的平均值",
                    thresholdDegrees = o.ReductionInclinationThreshold,
                    command = reductionCommand
                },
                survey.GridDeclination,
                survey.TotalField,
                survey.MaxPositionErrorM,
                cell,
                blankingRadiusM = attempts[^1].BlankingRadiusM,
                attempts,
                palette,
                legends = legends.Values,
                comparisons = comparisons.Where(f => File.Exists(Path.Combine(maps, f))),
                display,
                pngDimensions,
                artifactSha256 = artifacts,
                products = products.Select(p => new { name = p.Name, title = p.Title, parentGrid = p.ParentGrid,
                    unit = p.Unit, grid = Path.GetRelativePath(work, p.Path + ".grd") }),
                status = "待复核"
            });
            token.ThrowIfCancellationRequested();
            Directory.Move(work, final);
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

    private static string SourceHash(string path, CancellationToken token)
    {
        using var source = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashDataAsync(source, token).AsTask().GetAwaiter().GetResult());
    }

    private static string Prepare(string dir, OasisSurveyInput survey, OasisMapOptions o, CancellationToken token)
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
            + Setting("MATH.EXP", "dT=dTgz-dcor_noise;") + "GX math.gx\n"
            + Setting("EXPORT.FILE", "levelled.xyz") + Setting("EXPORT.TEMPLATE", "field.o0") + "GX export.gx\n";
        Execute(o.Executable, dir, "microlevel", script, token, "noise.grd", "original.grd", "survey.gdb", "levelled.xyz");
        return RestoreLevelledLines(dir, survey, token);
    }

    private static string RestoreLevelledLines(string dir, OasisSurveyInput survey, CancellationToken token)
    {
        // EXPORT can omit the line headers. Match by original record ID, including stationary duplicate XY.
        var points = survey.Lines.SelectMany(line => line.Points).ToArray();
        var values = new double[points.Length];
        Array.Fill(values, double.NaN);
        foreach (string line in File.ReadLines(Path.Combine(dir, "levelled.xyz")))
        {
            token.ThrowIfCancellationRequested();
            string data = line.Trim();
            if (data.Length == 0 || data.StartsWith('/') || data.StartsWith("Line ", StringComparison.OrdinalIgnoreCase)) continue;
            var fields = data.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 7) throw new InvalidDataException("Oasis 微调平回读表与预期列数不符。");
            double N(int col) => double.Parse(fields[col], CultureInfo.InvariantCulture);
            int id = int.Parse(fields[2], CultureInfo.InvariantCulture) - 1;
            if ((uint)id >= points.Length || double.IsFinite(values[id])) throw new InvalidDataException("Oasis 导出的点号越界或重复。");
            var p = points[id];
            double dt = N(5);
            if (!double.IsFinite(dt) || !double.IsFinite(N(6)) || Math.Abs(N(0) - p.X) > 0.001 || Math.Abs(N(1) - p.Y) > 0.001 ||
                Math.Abs(N(3) - p.Field) > 0.001 || Math.Abs(dt - (N(3) - N(4))) > 0.001)
                throw new InvalidDataException($"微调平回读未通过，测点 {id + 1}。");
            values[id] = dt;
        }
        if (values.Any(v => !double.IsFinite(v))) throw new InvalidDataException("微调平回读存在缺失测点。");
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
