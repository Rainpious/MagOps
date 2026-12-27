using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MagOps.Infrastructure.Services;

public static partial class OasisMapJob
{
    internal sealed record ProcessingMapInfo(string InputStage, string GridInput, bool HasMicrolevel, string Plan,
        string GridStep, string[] PointSteps, IReadOnlyDictionary<string,string> ProductSteps,
        bool BasicReportCompatible, bool ShowHanning, string ProcessingManifest, string ProcessingSha256,
        string[] ReportProducts, bool AutomaticReduction, string InputQuantity, string GridChannel,
        bool UsesReferenceGrid, double Cell, int? MicrolevelPoints, IReadOnlyDictionary<string,double> HeightFromSourceM);

    // One rendering path for the original shortcut and an evaluated workspace branch.
    internal sealed class MapSet(string work, string selected, OasisMapOptions o, CancellationToken token)
    {
        internal readonly Dictionary<string, string[]> ComparisonInputs = new();
        private readonly List<(string Name, string Title, string ParentGrid, string Unit, string Path)> products = new();
        private readonly Dictionary<string, double> limits = new();
        private readonly Dictionary<string, OasisMapLegend> legends = new();
        private readonly Dictionary<string, string> artifacts = new();
        private readonly Dictionary<string, object> display = new();
        private readonly Dictionary<string, object> pngDimensions = new();
        private readonly List<string> comparisons = new();
        // Common scales require seeing all products before exporting. Reuse a bounded set of grids.
        private const long cacheLimit = 8_000_000;
        private long cachedCells;
        private readonly Dictionary<string, OasisMapGrid> cachedGrids = new();
        internal void Product(string name, string parentGrid, string unit, string title, OasisMapGrid? grid = null)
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
            if ((name != "hn" || o.Heights.Contains(0)) && cachedCells + grid.Values.LongLength <= cacheLimit)
            {
                cachedGrids.Add(path, grid);
                cachedCells += grid.Values.LongLength;
            }
        }
        internal void OriginalSurface() => products.Add(("up_0", "汉宁滤波（原观测面）", "hn", "nT", Path.Combine(selected, "hn")));

        internal void Write(string csv, string inputHash, OasisColourTable? table, OasisSurveyInput survey,
            List<GridTrial> attempts, string reductionGrid, string reductionTitle, string reductionCommand,
            Action<OasisMapProduct,CancellationToken> exportImage, IProgress<string>? progress,
            ProcessingMapInfo? processing = null, Func<string>? sealProcessing = null)
        {
            var projection = survey.ProjectionCheck!;
            var native = o.Scale.Mode == OasisScaleMode.Native;
            var maps = Directory.CreateDirectory(Path.Combine(work, "maps")).FullName;
            var prepared = Path.Combine(work, "input");
            double cell = processing?.Cell ?? attempts[^1].cellM;
            // Apply the common scale for each unit to all comparable products.
            foreach (string unit in limits.Keys.ToArray())
                limits[unit] = o.Scale.FinalLimit(limits[unit]);
            (int Width, int Height, double X, double Y, double Cell)? footprint = null;
            foreach (var item in products.Where(p => p.Name != "hn" || processing?.ShowHanning == true))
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
                    {
                        Transform = transform, Palette = table!.Name, Extent = OasisPlotExtent.Read(grid, nativeImage),
                        ContourInterval = o.ShowContours ? grid.AutomaticContourInterval(token) : null
                    };
                legends.Add(item.Name, legend);
                OasisMapLegend[] comparison = [];
                if (ComparisonInputs.TryGetValue(item.Name, out var panelNames))
                {
                    comparison = panelNames.Select(name => legends[name]).ToArray();
                    comparisons.Add(item.Name[..^4] + "_comparison." + o.Format.ToLowerInvariant());
                }
                exportImage(new(o.Executable, selected, maps, item.Name, item.Unit, grid, survey.Meridian, o.Format, item.Title)
                    { ProjectionCheck = projection, Resolution = o.Resolution, NativeImage = nativeImage, ColourLimit = limit, SourceGrid = Path.GetFileName(item.Path), Legend = legend, Comparison = comparison,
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
            if (projection.CrsDefinition is { } definition)
            {
                const string name = "projection.txt";
                File.WriteAllText(Path.Combine(work, name), definition + Environment.NewLine, new UTF8Encoding(false));
                artifacts[name] = SourceHash(Path.Combine(work, name), token);
            }
            if (processing?.HasMicrolevel ?? !survey.IsLevelled)
            {
                foreach (string file in new[] { MicrolevelReviewFile, MicrolevelIndexFile })
                    if (File.Exists(Path.Combine(prepared, file)))
                        artifacts[Path.Combine("input",file)] = SourceHash(Path.Combine(prepared,file),token);
                foreach (string file in new[] { "microlevel.gs", "levelled.xyz", "levelled-lines.xyz" })
                    artifacts[Path.Combine("input", file)] = SourceHash(Path.Combine(prepared, file), token);
            }
            if (processing != null)
            {
                if (sealProcessing == null) throw new InvalidOperationException("缺少处理批次封存操作。");
                processing = processing with { ProcessingSha256 = sealProcessing() };
                artifacts[processing.ProcessingManifest] = processing.ProcessingSha256;
            }
            var result = new
            {
                source = Path.GetFullPath(csv),
                sha256 = inputHash,
                options = o,
                engineVersion = version.FileVersion,
                engineProductVersion = version.ProductVersion,
                magOpsVersion = typeof(OasisMapJob).Assembly.GetName().Version?.ToString(),
                inputStage = processing?.InputStage ?? (survey.IsLevelled ? "dT" : survey.RigaiDerivation is null ? "dTgz" : "rigai"),
                gridInput = processing?.GridInput ?? (survey.IsLevelled ? "dT" : "miclev"),
                microlevelling = (processing?.HasMicrolevel ?? !survey.IsLevelled) ? new
                {
                    input = "dTgz", noise = "dcor_noise", output = "miclev", gridAlias = "dT",
                    quantity = nameof(MicrolevelSample.RmiMicrolevelledNt),
                    points = processing?.MicrolevelPoints ?? projection.PointCount, unit = "nT"
                } : null,
                survey.SourceChannels,
                survey.RigaiDerivation,
                Meridian = projection.IsRso ? (double?)null : survey.Meridian,
                projection,
                survey.Inclination,
                reduction = new
                {
                    method = reductionGrid,
                    title = reductionTitle,
                    inclinationSource = survey.RigaiDerivation is null
                        ? "CSV Inc 有效测点的平均值"
                        : "根据实测经纬度、海拔和采集日期计算 IGRF，取有效测点倾角的平均值",
                    thresholdDegrees = o.ReductionInclinationThreshold,
                    command = reductionCommand,
                    poleAmplitude = OasisPoleAmplitude.From(reductionGrid, reductionCommand, survey.Inclination)
                },
                survey.GridDeclination,
                survey.TotalField,
                survey.MaxPositionErrorM,
                cell,
                blankingRadiusM = attempts.LastOrDefault()?.BlankingRadiusM,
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
            };
            if (processing == null) WriteJson(work, "result.json", result);
            else
            {
                var json = JsonSerializer.SerializeToNode(result)!.AsObject();
                json["processing"] = JsonSerializer.SerializeToNode(processing);
                if (!processing.AutomaticReduction) json["reduction"]!.AsObject().Remove("thresholdDegrees");
                if (processing.InputQuantity == "日变校正总场")
                    json["reduction"]!["inclinationSource"] = "由日变校正总场步骤所用 IGRF 模型计算";
                WriteJson(work, "result.json", json);
            }
        }
    }
}
