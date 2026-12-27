using Microsoft.VisualBasic.FileIO;
using static MagOps.Reporting.ReportCsvField;
using static MagOps.Reporting.ReportPlate;

namespace MagOps.Reporting;

public static partial class BasicReportAdoption
{
    private static readonly ReportCsvName[] LineNames =
    [
        new(LineName,"测线号","线号","母线身份","母测线号","母线号","Line","LineNo","MotherLineName"),
        new(MotherLineId,"母测线身份","母线ID","MotherId","MotherLineStableId"),
        new(Block,"区块","区块名","BlockName"),
        new(MeanOffsetM,"平均偏航距_m","平均偏航距_米","平均偏航距离_m","AvgOffsetM","MeanCrossTrackDistanceM"),
        new(MaxOffsetM,"最大偏航距_m","最大偏航距_米","最大偏航距离_m","MaximumOffsetM","MaxCrossTrackDistanceM"),
        new(OffsetPoints,"可计算点数","偏航有效点数","偏航距有效点数","ValidOffsetPoints"),
        new(OffsetBasis,"统计口径","偏航距口径","偏航参考","OffsetReferenceMode","OffsetMethod"),
        new(DesignName,"参考线名称","设计线名称","设计线号","ReferenceLineName"),
        new(MeanAboveGroundM,"平均飞高（m）","平均实际飞高_米","平均实际飞高_m","平均离地飞高_m","平均离地高度_m",
            "平均离地飞高_米","MeanAglM","AvgAglM","MeanHeightAglM","AvgHeightAglM"),
        new(HeightPoints,"有效点数","实际飞高有效点数","飞高有效点数","ValidHeightPoints","ValidAglPoints"),
        new(DynamicSvNt,"动态噪声Sv_nT","动态噪声Sv参考值_nT","动态噪声_nT","Sv_nT","DynamicNoiseNt","DynamicNoiseSvNt"),
        new(ValidWindows,"有效窗口数","有效噪声窗口数","有效窗口","NoiseWindows","ValidNoiseWindows"),
        new(NoiseFormula,"计算公式","噪声计算公式","Formula"),
        new(SourceSha256,"来源SHA256","来源文件SHA256","SourceFileSha256"),
        new(Scope,"范围说明","ScopeNote")
    ];

    public static string FromLineCsv(BasicReportData data, string path, string block = "") =>
        FromLineTables(data, [path], block);

    // Import the whole selection as one transaction. A problem in the last file must
    // not remove the editor's previous columns or their reviewed status.
    public static string FromLineTables(BasicReportData data, IReadOnlyList<string> paths, string block = "")
    {
        if (paths.Count == 0) throw new InvalidDataException("请选择逐线统计 CSV。");
        var draft = BasicReportData.Parse(data.ToJson());
        var selected = new HashSet<string>();
        var notes = new List<string>();
        foreach (string path in paths)
        {
            try { notes.Add(ReadLines(draft, path, block.Trim(), selected)); }
            catch (Exception ex) when (ex is MalformedLineException or InvalidDataException or System.Text.DecoderFallbackException)
            { throw new InvalidDataException(Path.GetFileName(path) + "　" + ex.Message, ex); }
        }
        if (selected.Count == 0) throw new InvalidDataException("所选逐线表没有有效的可引用指标，已保留原有统计和核定记录。");
        data.Lines = draft.Lines;
        data.Metrics = draft.Metrics;
        data.Evidence = draft.Evidence;
        data.Plates = draft.Plates;
        return string.Join("\n\n", notes);
    }

    private static string ReadLines(BasicReportData data, string path, string block, HashSet<string> selected)
    {
        string hash = ReportSnapshotBuilder.Hash(path);
        using var reader = ReportCsvColumns.Open(path);
        var columns = new ReportCsvColumns(reader, LineNames);
        bool hasOffset = columns.Has(MeanOffsetM) || columns.Has(MaxOffsetM);
        bool hasHeight = columns.Has(MeanAboveGroundM);
        bool hasNoise = columns.Has(DynamicSvNt);
        bool motherTable = hasOffset && hasHeight && hasNoise && columns.Has(MotherLineId) && columns.Has(LineName) && columns.Has(Scope);
        if (hasOffset || hasNoise || columns.Extra.Contains("MagOps质量批次", StringComparison.Ordinal))
        {
            string metric = hasOffset ? "OFFSET" : "DYNAMIC";
            var batch = QualityLineTrace.OpenTable(Path.GetFullPath(path), metric);
            if (batch != null)
            {
                var notes = new List<string> { Path.GetFileName(path), "识别列　" + columns.Summary };
                ReadQualityResult(data, path, block, selected, notes, batch, metric, hash, columns.Mapping);
                return string.Join("\n", notes);
            }
        }
        if (!hasOffset && !hasHeight && !hasNoise)
            throw new InvalidDataException("未识别逐线平均偏航距（m）、平均离地飞高（m）或动态噪声 Sv（nT）。" +
                "请明确单位。海拔、高程偏差、磁场原始值及改正量均不作为逐线指标。已有列：" + columns.Summary + " " + columns.Extra);
        if (!columns.Has(MotherLineId)) columns.Require(LineName);
        if (hasOffset)
        {
            columns.Require(MeanOffsetM, MaxOffsetM, OffsetPoints);
            if (!motherTable) columns.Require(OffsetBasis);
        }
        if (hasHeight) columns.Require(HeightPoints);
        if (hasNoise) columns.Require(ValidWindows);
        var rows = new List<ReportQualityLine>();
        var inputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var methods = new HashSet<string>();
        var formulas = new HashSet<string>();
        var seenIds = new HashSet<string>();
        while (!reader.EndOfData)
        {
            var row = columns.Read(reader);
            var id = row[MotherLineId];
            if (columns.Has(MotherLineId) && (id.Length == 0 || !seenIds.Add(id)))
                throw new InvalidDataException($"第 {row.Number} 行缺少唯一的母线身份：{id}");
            string name = columns.Has(LineName) ? row[LineName] : id;
            if (name.Length == 0) throw new InvalidDataException($"第 {row.Number} 行缺少测线号。");
            if (columns.Has(Block) && row[Block] != block)
                throw new InvalidDataException($"第 {row.Number} 行区块“{row[Block]}”与本次选择“{block}”不同，请按区块分别引用。");
            if (columns.Has(SourceSha256)) inputs.Add(row[SourceSha256]);
            var line = new ReportQualityLine { Line = name, MotherId = id, Block = block };
            if (hasOffset)
            {
                string basis = row[OffsetBasis];
                if (basis.Contains("拟合") || basis.Contains("FIT", StringComparison.OrdinalIgnoreCase) || basis.Contains("残差"))
                    throw new InvalidDataException("实测拟合残差不能用于设计偏航距。请选取有设计基准的逐线表。");
                if (basis.Length == 0)
                {
                    if (!motherTable || !row[Scope].Contains("SURVEY", StringComparison.Ordinal))
                        throw new InvalidDataException($"第 {row.Number} 行缺少偏航参考线的统计口径。");
                    basis = "来自已映射的正式 SURVEY 母线统计。请核对设计参考线与计算口径。";
                }
                methods.Add(basis);
                line.Offset = row.Numeric(MeanOffsetM);
                line.MaxOffset = row.Numeric(MaxOffsetM);
                line.OffsetPoints = row.Count(OffsetPoints);
                line.Design = row[DesignName];
            }
            if (hasHeight)
            {
                line.Height = row.Numeric(MeanAboveGroundM);
                line.HeightPoints = row.Count(HeightPoints);
            }
            if (hasNoise)
            {
                formulas.Add(row[NoiseFormula]);
                line.Noise = row.Numeric(DynamicSvNt);
                line.Windows = row.Count(ValidWindows);
                line.NoiseReference = line.Noise != null;
            }
            rows.Add(line);
        }
        if (inputs.Count > 1 || inputs.Any(v => v.Length > 0 && (v.Length != 64 || !v.All(Uri.IsHexDigit))))
            throw new InvalidDataException("来源指纹不完整、格式错误或一表含多个批次，请分批导入。");
        if (methods.Count > 1 || formulas.Count > 1)
            throw new InvalidDataException("同一张逐线表含多种计算口径，请核对后分批引用。");
        if (ReportSnapshotBuilder.Hash(path) != hash) throw new IOException("逐线表在读取时发生变化。");
        var primary = new ReportSource("逐线表", Path.GetFullPath(path), hash);
        var messages = new List<string> { Path.GetFileName(path), "识别列　" + columns.Summary };
        void Add(string role, string method, QualityHeightTrace.Reference? trace = null)
        {
            if (!selected.Add(role)) throw new InvalidDataException("同一区块重复选择了" + role + "表，请只选一批。");
            string mapping = trace == null ? columns.Mapping : "逐线表\n" + columns.Mapping + "\n" + trace.Columns;
            messages.Add(ReplaceSeries(data, block, role, rows, method, primary,
                trace?.SourceHash ?? inputs.FirstOrDefault() ?? "", trace?.Sources, mapping));
            if (trace != null) data.Metrics.Single(m => m.Metric == role && m.Block == block).BindEvidence(data);
        }
        if (hasOffset)
        {
            messages.Add("偏航距来源　人工引用，仅核对逐线表。未核验原始实飞数据和设计对应关系。");
            Add(Offset, "偏航距按逐母线统计表人工引用，仅核对统计表。请核对实飞数据和设计对应关系。" +
                methods.FirstOrDefault()?.Replace('；', '。'));
        }
        if (hasHeight)
        {
            var trace = QualityHeightTrace.Read(primary, inputs.FirstOrDefault() ?? "", rows.Any(row => row.Height.HasValue));
            if (ReportSnapshotBuilder.Hash(path) != hash) throw new IOException("飞高表在核对批次时发生变化。");
            if (trace == null)
            {
                messages.Add("飞高来源　人工引用，仅核对逐线表。未核验原始实飞数据、计算依据和 DEM。");
                Add(Height, "飞高按外部逐线表人工引用，仅核对统计表。请核对实测海拔、DEM 高程基准和来源批次。");
            }
            else
            {
                messages.Add(trace.HasDem
                    ? "飞高来源　原生批次，已核对逐线表、计算依据、实飞测点和 DEM。请复核高程基准及有效点范围。"
                    : "飞高来源　原生批次，已核对逐线表、计算依据和实飞测点。计算时没有可用 DEM。");
                Add(Height, trace.HasDem
                    ? "实测海拔减去 DEM 高程得到离地飞高，按测线统计有效点的算术平均值。"
                    : "飞高计算缺少可用 DEM，未取得离地飞高。", trace);
            }
        }
        if (hasNoise)
        {
            messages.Add("动态噪声来源　人工引用，仅核对逐线表。未核验原始实飞数据和计算记录。");
            Add(Dynamic, "动态噪声按逐线表的 Sv 及有效窗口数人工引用，仅核对统计表。请核对实飞数据和计算口径。" +
                NoiseMethod(formulas.FirstOrDefault() ?? ""));
        }
        return string.Join("\n", messages);
    }
}
