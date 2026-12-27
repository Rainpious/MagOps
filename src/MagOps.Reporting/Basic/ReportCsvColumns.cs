using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace MagOps.Reporting;

internal enum ReportCsvField
{
    LineName, MotherLineId, Block, MeanOffsetM, MaxOffsetM, OffsetPoints, OffsetBasis, DesignName,
    MeanAboveGroundM, HeightPoints, DynamicSvNt, ValidWindows, NoiseFormula, SourceSha256, Scope,
    Pair, Segment, ChainageM, OriginalNt, RepeatNt, Include, Reason, CheckId,
    MainId, TieId, EastingM, NorthingM, TieNt, DifferenceNt, Channel, ProcessingVersion, CoordinateBasis
}

internal sealed record ReportCsvName(ReportCsvField Field, string Label, params string[] Alternate);

// An import has a local, explicit vocabulary. A statistic with a unit is a different
// quantity from a point sample or a sensor column. Do not normalise away units.
internal sealed class ReportCsvColumns
{
    public static TextFieldParser Open(string path)
    {
        var reader = new TextFieldParser(path, new UTF8Encoding(false, true), true)
        { HasFieldsEnclosedInQuotes = true };
        reader.SetDelimiters(",");
        return reader;
    }

    private readonly Dictionary<ReportCsvField, int> indices = [];
    private readonly Dictionary<ReportCsvField, ReportCsvName> names;
    private readonly string[] header;

    private static string Norm(string value) => new string(value.TrimStart('\uFEFF')
        .Where(c => !char.IsWhiteSpace(c) && c is not ('_' or '(' or ')' or '（' or '）' or '[' or ']'))
        .Select(char.ToLowerInvariant).ToArray());

    public ReportCsvColumns(TextFieldParser reader, IReadOnlyList<ReportCsvName> vocabulary)
    {
        header = (reader.ReadFields() ?? []).Select(v => v.Trim().TrimStart('\uFEFF')).ToArray();
        if (header.Length == 0 || header.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("表头存在空列，请检查 CSV 分隔符和字段名。");
        var duplicate = header.GroupBy(s => s, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null) throw new InvalidDataException("表头有重名列，请只保留一个“" + duplicate.Key + "”。");
        names = vocabulary.ToDictionary(s => s.Field);
        var aliases = new Dictionary<string, ReportCsvField>();
        foreach (var term in vocabulary)
        {
            foreach (string alias in term.Alternate.Append(term.Label).Append(term.Field.ToString()))
            {
                string normalized = Norm(alias);
                if (!aliases.TryAdd(normalized, term.Field) && aliases[normalized] != term.Field)
                    throw new InvalidOperationException("同一别名指向多个内部字段：" + alias);
            }
        }
        for (int i = 0; i < header.Length; i++)
        {
            if (!aliases.TryGetValue(Norm(header[i]), out var field)) continue;
            if (indices.TryGetValue(field, out int first))
                throw new InvalidDataException($"“{names[field].Label}”同时对应第 {first + 1} 列 {header[first]} 和第 {i + 1} 列 {header[i]}。请明确采用哪一列。");
            indices.Add(field, i);
        }
    }

    public bool Has(ReportCsvField field) => indices.ContainsKey(field);
    public string Summary => string.Join("，", indices.OrderBy(k => k.Value)
        .Select(k => header[k.Value] == names[k.Key].Label ? header[k.Value] : $"{header[k.Value]}（{names[k.Key].Label}）"));
    public string Mapping => string.Join("\n", indices.OrderBy(k => k.Value)
        .Select(k => $"第 {k.Value + 1} 列 {header[k.Value]}　{names[k.Key].Label} [{k.Key}]"));
    public string Extra => string.Join("、", header.Where((_, idx) => !indices.ContainsValue(idx)));
    public void Require(params ReportCsvField[] fields)
    {
        var missing = fields.Where(f => !Has(f)).Select(f => names[f].Label).ToArray();
        if (missing.Length != 0) throw new InvalidDataException("缺少或单位不符：" + string.Join("、", missing) + "。已有列：" + string.Join("、", header));
    }

    public ReportCsvRow Read(TextFieldParser reader)
    {
        long index = reader.LineNumber;
        var values = reader.ReadFields() ?? [];
        if (values.Length != header.Length) throw new InvalidDataException($"第 {index} 行列数与表头不符。");
        return new(index, values, indices, header);
    }
}

internal sealed class ReportCsvRow(long number, string[] values, Dictionary<ReportCsvField, int> indices, string[] header)
{
    public long Number => number;
    public string this[ReportCsvField field] => indices.TryGetValue(field, out int i) ? values[i].Trim() : "";
    public double? Numeric(ReportCsvField field)
    {
        string value = this[field];
        if (value.Length == 0) return null;
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ?
            v : throw new InvalidDataException($"第 {number} 行 {header[indices[field]]} 不是有限数值：{value}");
    }
    public bool IsIncluded()
    {
        bool use = this[ReportCsvField.Include].ToUpperInvariant() switch
        {
            "1" or "TRUE" or "是" or "保留" or "采用" or "参与" => true,
            "0" or "FALSE" or "否" or "剔除" or "排除" => false,
            _ => throw new InvalidDataException($"第 {Number} 行须逐点指定是否采用（是或否）。")
        };
        if (!use && this[ReportCsvField.Reason].Length == 0)
            throw new InvalidDataException($"第 {Number} 行缺少剔除原因。");
        return use;
    }
    public int Count(ReportCsvField field) =>
        int.TryParse(this[field], NumberStyles.None, CultureInfo.InvariantCulture, out int result) ?
            result : throw new InvalidDataException($"第 {number} 行 {header[indices[field]]} 应填写非负整数。");
}
