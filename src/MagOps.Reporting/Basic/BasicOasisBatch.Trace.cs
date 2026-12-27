using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace MagOps.Reporting;

/// <summary>Only the selected dt grid. Cells and sampled input points have separate denominators.</summary>
public sealed record BasicOasisGridTrace
{
    public string Unit => "nT";
    public double? CellM { get; init; }
    public long? ValidNodes { get; init; }
    public long? SampledPoints { get; init; }
    public double? ResidualMeanNt { get; init; }
    public double? ResidualRmsNt { get; init; }
    public double? MaximumAbsoluteResidualNt { get; init; }
    public double? HighFrequencyRmsNt { get; init; }
    public double? CrossToAlongEnergyRatio { get; init; }
    public long? DirectionCommonNodes { get; init; }
    public double? LongestCrossLineGapM { get; init; }
    public long? ProtectedBlankSamples { get; init; }
}

/// <summary>
/// Evidence in the adopted manifests. InputHash was recorded at export, not recalculated from a live source.
/// Column names and product keys are for local inspection. Only Summary is intended as public report prose.
/// </summary>
public sealed record BasicOasisTrace
{
    public required string ResultSha256 { get; init; }
    public string? ProcessingSha256 { get; init; }
    public required string InputHash { get; init; }
    public bool IsWorkspace => ProcessingSha256 != null;
    public required string Product { get; init; }
    public bool IncludeSecond { get; init; }
    public required string ParentGrid { get; init; }
    public string? ProductStep { get; init; }
    public string? GridStep { get; init; }
    public double? HeightM { get; init; }
    public string? InputStage { get; init; }
    public string? InputQuantity { get; init; }
    public string? InputChannel { get; init; }
    public string? SourceColumn { get; init; }
    public string? RawMagColumn { get; init; }
    public string? DateColumn { get; init; }
    public string? TimeColumn { get; init; }
    public string? AltitudeColumn { get; init; }
    public string? GridInput { get; init; }
    public string? GridChannel { get; init; }
    public bool? UsesReferenceGrid { get; init; }
    public bool? HasMicrolevel { get; init; }
    public long? MicrolevelPoints { get; init; }
    public long? SourceRows { get; init; }
    /// <summary>Only the recorded exclusions at the rigai-to-IGRF step, not all possible later masks.</summary>
    public long? ExcludedRows { get; init; }
    public long? ProjectionPoints { get; init; }
    public double? T0Nt { get; init; }
    public string? T0Basis { get; init; }
    public string? IgrfSha256 { get; init; }
    public string? IgrfFormula { get; init; }
    public BasicOasisGridTrace? Grid { get; init; }
    public override string ToString() => Summary;

    // Never repeat a project name, CSV path, operator-defined step/plan name, free-form statistic
    // or unrecognised column label in report prose. UTC-like headers alone do not establish a time zone.
    private static readonly HashSet<string> MagneticNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dT", "dTgz", "rigai", "miclev", "Mag", "MagRaw", "RawMagNt", "TmiRawNt", "原始观测",
        "RmiFinalNt", "RmiMicrolevelledNt", "RmiPreLevelNt", "RmiIgrfCorrectedNt", "RoverBaseDifferenceNt",
        "TmiDiurnalCorrectedNt", "GridSampledRmiNt", "RmiCleanedNt", "RmiLevelledNt", "RmiHeadingCorrectedNt",
        "MagneticField", "异常", "磁异常", "TmiCleanedNt", "TMI"
    };
    private static bool PublicField(string? value)
    {
        if (value == null || value.Length > 80) return false;
        if (MagneticNames.Contains(value)) return true;
        foreach (string suffix in new[] { "(nT)", "（nT）", "[nT]", "_nT", " nT" })
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                MagneticNames.Contains(value[..^suffix.Length].TrimEnd(' '))) return true;
        return false;
    }

    private static readonly HashSet<string> DateNames = new(["UTCData", "UTCDate", "DateUtc", "Date", "日期"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> TimeNames = new(["UTCTime", "TimeUtc", "Time", "时间"], StringComparer.OrdinalIgnoreCase);

    public string Summary
    {
        get
        {
            var lines = new List<string>();
            var facts = new List<string>();
            void Flush()
            {
                if (facts.Count > 0) lines.Add(string.Join("，", facts) + "。");
                facts.Clear();
            }
            static string F(double value) => value.ToString("G8", CultureInfo.InvariantCulture);
            string heading = IsWorkspace ? "工作台成图记录" : "成图结果清单";
            facts.Add(heading);
            if (PublicField(InputStage)) facts.Add("输入阶段 " + InputStage);
            if (InputQuantity is "站差" or "调平前异常" or "已调平异常" or "网格回采异常" or "日变校正总场")
                facts.Add("输入物理量为" + InputQuantity);
            if (PublicField(SourceColumn)) facts.Add("选用磁场列 " + SourceColumn);
            if (PublicField(RawMagColumn)) facts.Add("原始磁场列 " + RawMagColumn);
            if (DateColumn != null && DateNames.Contains(DateColumn)) facts.Add("日期列 " + DateColumn);
            if (TimeColumn != null && TimeNames.Contains(TimeColumn)) facts.Add("时间列 " + TimeColumn);
            Flush();
            if (SourceRows != null) facts.Add($"源表 {SourceRows} 行");
            if (ExcludedRows != null) facts.Add($"主场计算时排除 {ExcludedRows} 行");
            if (ProjectionPoints != null) facts.Add($"投影核验 {ProjectionPoints} 点");
            Flush();
            if (T0Nt != null) facts.Add("T₀ 为 " + T0Nt.Value.ToString("0.######", CultureInfo.InvariantCulture) + " nT" +
                (T0Basis is "有效点居中" or "固定 T₀" ? "（" + T0Basis + "）" : ""));
            if (IgrfSha256 != null) facts.Add("IGRF 系数 SHA256 前 12 位为 " + IgrfSha256[..12]);
            Flush();
            if (HasMicrolevel is true) facts.Add("本批执行微调平" + (MicrolevelPoints is > 0 ? $"（{MicrolevelPoints} 点）" : ""));
            if (HasMicrolevel is false) facts.Add("本批未执行微调平");
            if (UsesReferenceGrid is true) facts.Add("直接引用配套母网格");
            else if (PublicField(GridChannel)) facts.Add("成网通道 " + GridChannel);
            else if (PublicField(GridInput)) facts.Add("成网输入 " + GridInput);
            Flush();
            if (Grid?.ValidNodes != null) facts.Add($"原场网格有效格点 {Grid.ValidNodes} 个");
            if (Grid?.SampledPoints != null) facts.Add($"有效回采 {Grid.SampledPoints} 点");
            if (Grid?.ResidualRmsNt != null) facts.Add("回采残差均方根 " + F(Grid.ResidualRmsNt.Value) + " nT");
            if (Grid?.CrossToAlongEnergyRatio != null) facts.Add("跨线与沿线高频能量比 " + F(Grid.CrossToAlongEnergyRatio.Value));
            Flush();
            if (lines.Count == 1 && lines[0] == heading + "。") return "";
            return string.Concat(lines);
        }
    }
}

public sealed partial class BasicOasisBatch
{
    /// <summary>Revalidate the adopted record, selected plates and manifest bindings, without opening the live CSV.</summary>
    public BasicOasisTrace GetTrace(ReportMapRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!file.Equals(record.Path, StringComparison.OrdinalIgnoreCase) || record.Batch != Batch ||
            record.Sha256 != hash || record.InputHash != Text(json, "sha256"))
            throw new InvalidDataException("所选成图批次、清单或源表指纹与采用记录不符。");
        ReadPlates(record.Product, record.Block, record.IncludeSecond, out var adopted);
        if (adopted.Description != record.Description || adopted.Mapping != record.Mapping)
            throw new InvalidDataException("所选产品、区块或成图说明与采用记录不符。");

        var workflow = Part(json, "processing");
        string? processingHash = Value(workflow, "ProcessingSha256");
        JsonElement processing = default;
        if (processingHash != null)
        {
            // Validate the very bytes being parsed, including if the file changed since ReadPlates.
            string path = Path.Combine(Path.GetDirectoryName(file)!, "processing.json");
            if (new FileInfo(path).LinkTarget != null) throw new InvalidDataException("处理方案记录不能使用链接。");
            byte[] bytes = File.ReadAllBytes(path);
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(processingHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("读取期间处理方案记录发生变化。");
            SameHash(processingHash, Value(Part(json, "artifactSha256"), "processing.json"));
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("处理方案记录结构无效。");
            processing = doc.RootElement.Clone();
        }

        var source = Part(processing, "Source");
        string? sourceHash = Value(source, "Sha256");
        SameHash(adopted.InputHash, sourceHash);
        // An older processing payload without a source identity cannot contribute its own point or grid statistics.
        var selected = sourceHash != null ? SelectTraceSteps(workflow, processing, adopted) : new TraceSteps();
        var importStats = Part(selected.Import, "Statistics");
        var igrfStats = Part(selected.Igrf, "Statistics");
        var channels = Part(json, "SourceChannels");
        var mapping = sourceHash != null ? Part(source, "Channels") : default;
        var derivation = Part(json, "RigaiDerivation");
        var micro = Part(json, "microlevelling");
        var projection = Part(json, "projection");
        SameHash(adopted.InputHash, Value(importStats, "源表 SHA256"));
        string? gridInput = Same(Value(json, "gridInput"), Value(workflow, "GridInput"));
        string? gridChannel = Same(Value(workflow, "GridChannel"), Value(selected.Points, "Channel"));
        bool? levelled = Boolean(workflow, "HasMicrolevel");
        if (micro.ValueKind == JsonValueKind.Object)
        {
            if (levelled == false || Value(micro, "unit") is { } unit && unit != "nT")
                throw new InvalidDataException("微调平记录与处理方案或通道单位不一致。");
            levelled = true;
            if (gridInput == "miclev") gridChannel = Same(gridChannel, Value(micro, "quantity"));
        }
        if ((gridInput == "miclev" && (levelled == false || selected.HasMicrolevel == false)) ||
            (levelled != null && selected.HasMicrolevel != null && levelled != selected.HasMicrolevel))
            throw new InvalidDataException("微调平记录与所选成网分支不一致。");

        long? rows = Agree(sourceHash != null ? Count(source, "PointCount") : null, Count(derivation, "InputRows"));
        long? excluded = Count(derivation, "ExcludedInvalidMagRows");
        long? projected = Count(projection, "PointCount");
        long? microPoints = Agree(Count(micro, "points"), Count(workflow, "MicrolevelPoints"));
        var grid = GridEvidence(selected.Grid);
        Agree(Number(json, "cell"), Agree(Number(workflow, "Cell"), grid?.CellM));
        Agree(projected, Count(Part(selected.Points, "Statistics"), "有效测点"));
        if (excluded > rows || projected > rows || microPoints > rows || grid?.SampledPoints > projected)
            throw new InvalidDataException("成图批次记录的行数、投影点数或回采点数不相容。");
        string? igrfHash = SameHash(Value(derivation, "IgrfSha256"), Value(igrfStats, "IGRF SHA256"));
        string? altitude = Value(importStats, "输入海拔列");
        string? field = Same(Value(channels, "Field"), Value(selected.Import, "InputField"),
            Value(importStats, "输入磁场列"), Value(selected.Grid, "InputField"), Value(selected.Points, "InputField"));
        string? stage = Same(Value(json, "inputStage"), Value(workflow, "InputStage"));
        if (selected.Import.ValueKind == JsonValueKind.Object) Same(stage, field);
        var heights = Part(workflow, "HeightFromSourceM");
        string parent = products[adopted.Product].Parent;
        double? height = Agree(Number(heights, adopted.Product), Number(heights, parent));
        if (adopted.IncludeSecond) height = Agree(height, Number(heights, adopted.Product[..^1] + "2"));
        return new()
        {
            ResultSha256 = hash, ProcessingSha256 = processingHash, InputHash = adopted.InputHash,
            Product = adopted.Product, IncludeSecond = adopted.IncludeSecond, ParentGrid = parent,
            GridStep = Same(Value(workflow, "GridStep"), Value(selected.Grid, "Id")),
            ProductStep = Same(Value(Part(workflow, "ProductSteps"), adopted.Product), Value(selected.Product, "Id")),
            HeightM = Agree(height, Number(Part(selected.Product, "Statistics"), "累计上延 m")),
            InputStage = stage,
            InputQuantity = Same(Value(workflow, "InputQuantity"), Value(importStats, "通道含义")),
            InputChannel = Value(selected.Import, "Channel"),
            // Source.Field is the preflight default. A user may have selected a different working column.
            SourceColumn = field,
            RawMagColumn = Same(Value(channels, "RawMag"), Value(mapping, "RawMag")),
            DateColumn = Same(Value(channels, "Date"), Value(mapping, "Date")),
            TimeColumn = Same(Value(channels, "Time"), Value(mapping, "Time")),
            AltitudeColumn = Same(Value(channels, "Altitude"), altitude is "无" ? null : altitude),
            GridInput = gridInput, GridChannel = gridChannel,
            UsesReferenceGrid = Boolean(workflow, "UsesReferenceGrid"),
            HasMicrolevel = levelled ?? selected.HasMicrolevel, MicrolevelPoints = microPoints,
            SourceRows = rows, ExcludedRows = excluded, ProjectionPoints = projected,
            T0Nt = Agree(Number(derivation, "T0Nt"), Number(igrfStats, "T₀ nT")),
            T0Basis = Value(igrfStats, "T₀ 基准"), IgrfSha256 = igrfHash,
            IgrfFormula = Value(derivation, "Formula"), Grid = grid
        };
    }
}
