using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace MagOps.Reporting;

public sealed record ReportRepeatSelection(string Sha256, string Mapping, string CalculatedError,
    string ReviewedHash = "", string Basis = "")
{
    private string Signature(BasicReportData d)
    {
        var lines = d.Repeats.OrderBy(r => r.Name, StringComparer.Ordinal)
            .Select(r => new { r.Name, r.Km, r.Total, r.Used, r.Removed, r.Error, r.DesignId });
        var values = new
        {
            Sha256,
            Mapping,
            CalculatedError,
            Basis,
            Count = d["Repeat"],
            Length = d["RepeatKm"],
            Rate = d["RepeatRate"],
            Error = d["RepeatError"],
            Method = d["RepeatBasis"],
            lines
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
    }

    public bool Confirmed(BasicReportData data) => !string.IsNullOrWhiteSpace(Basis) && ReviewedHash == Signature(data);

    private void ValidateSource(BasicReportData data)
    {
        var evidence = data.Evidence.Where(e => e.Role == BasicRepeatBatch.SourceRole).ToArray();
        if (evidence.Length != 1 || evidence[0].Sha256 != Sha256 || !File.Exists(evidence[0].Path))
            throw new InvalidDataException("点对来源缺失或已更换，请重新引用。");
        var source = new BasicRepeatBatch(evidence[0].Path);
        if (source.Sha256 != Sha256 || source.Mapping != Mapping || !source.Matches(data) ||
            source.TotalErrorNt.ToString("0.######", CultureInfo.InvariantCulture) != CalculatedError)
            throw new InvalidDataException("重复线逐行结果或来源与已选点对不一致，请核实后重新引用。");
        string actual = data["RepeatError"];
        if (!decimal.TryParse(actual, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var adopted) ||
            !decimal.TryParse(CalculatedError, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var computed) ||
            Math.Round(computed, Math.Max(2, (int)adopted.Scale), MidpointRounding.AwayFromZero) != adopted || adopted == 0 && computed > 0)
            throw new InvalidDataException("采用的总误差与点对合算值 " + CalculatedError + " nT 不一致。使用其他口径请撤下点对引用。");
    }

    public void Review(BasicReportData data, string basis)
    {
        if (data.RepeatSelection != this) throw new InvalidDataException("选中的点对批次已变化。");
        if (string.IsNullOrWhiteSpace(basis) || data["RepeatBasis"].Length == 0)
            throw new InvalidDataException("请先在质量评价中填写本批实际采用的通道、改正版本及剔除依据，然后填写本次核定依据。");
        ValidateSource(data);
        var reviewed = this with { Basis = basis.Trim() };
        data.RepeatSelection = reviewed with { ReviewedHash = reviewed.Signature(data) };
        foreach (var row in data.Repeats) row.ReferenceOnly = false;
    }

    public void Withdraw(BasicReportData data, bool detach = false)
    {
        if (data.RepeatSelection != this) throw new InvalidDataException("点对批次已变化。");
        data.RepeatSelection = detach ? null : this with { Basis = "", ReviewedHash = "" };
        foreach (var row in data.Repeats) row.ReferenceOnly = true;
        foreach (var p in data.Plates.Where(p => p.Role == ReportPlate.Repeat)) p.ReferenceOnly = true;
        if (!detach) return;
        data.Evidence.RemoveAll(e => e.Role == BasicRepeatBatch.SourceRole);
        data.Plates.RemoveAll(p => p.Role == ReportPlate.Repeat && p.DerivedFrom.Length > 0);
        if (data["RepeatError"] == CalculatedError) data["RepeatError"] = "";
    }

    internal void Check(BasicReportData data, List<BasicIssue> issues)
    {
        try { ValidateSource(data); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        { issues.Add(new("表 2-2", ex.Message)); }
        if (!Confirmed(data))
            issues.Add(new("表 2-2", (ReviewedHash.Length == 0 ? "本批点对尚未核定。" : "本批点对或采用依据在核定后已变化。") +
                "请在重复线页核对方法、版本和采用依据。"));
    }
}

public static class BasicRepeatReview
{
    public static double? Weighted(BasicReportData data)
    {
        if (data.Repeats.Count == 0 || data.Repeats.Any(r => r.Used is null or <= 0 || r.Error is null or < 0)) return null;
        double sum = data.Repeats.Sum(r => r.Used!.Value * r.Error!.Value * r.Error.Value);
        double points = data.Repeats.Sum(r => (long)r.Used!.Value);
        return double.IsFinite(sum) ? Math.Sqrt(sum / points) : null;
    }

    internal static string? Difference(BasicReportData data)
    {
        if (data.RepeatSelection != null || Weighted(data) is not { } weighted ||
            !double.TryParse(data["RepeatError"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var adopted)) return null;
        // Diagnostic only. The displayed values may be rounded and the actual method
        // may differ between projects. Never replace the supplied total from this check.
        if (Math.Abs(weighted - adopted) <= 0.010001) return null;
        return $"表 2-2 的采用总误差为 {data["RepeatError"]} nT。若逐线误差口径一致，按计算点数加权合算约为 {weighted:0.###} nT。请核对逐线原值、分母和参与范围。保留采用值。";
    }

    public static string Summary(BasicReportData data)
    {
        string Sum(Func<ReportCheckLine, int?> get) => data.Repeats.Count > 0 && data.Repeats.All(p => get(p).HasValue)
            ? data.Repeats.Sum(p => (long)get(p)!.Value).ToString(CultureInfo.InvariantCulture) : "未齐";
        string value = Weighted(data) is { } weighted ? weighted.ToString("0.######", CultureInfo.InvariantCulture) + " nT" : "无法合算";
        string adopted = data["RepeatError"].Length > 0 ? data["RepeatError"] + " nT" : "未填写";
        string basis = data.RepeatSelection is { } batch ?
            $"明细合算　{batch.CalculatedError} nT　{(batch.Confirmed(data) ? "已核定" : "未核定或有变化")}\n{BasicRepeatBatch.Formula}\n核定依据　{batch.Basis}\n{batch.Mapping}" :
            "按同一误差口径试算，每条线的均方根误差平方按计算点数加权后再开方。原始数值、分母和参与范围须另行核实。";
        return $"{data.Repeats.Count} 条重复线　总点数 {Sum(p => p.Total)}　计算 {Sum(p => p.Used)}　剔除 {Sum(p => p.Removed)}\n" +
            $"采用总误差　{adopted}\n按各线计算点数加权试算　{value}\n" + basis;
    }
}
