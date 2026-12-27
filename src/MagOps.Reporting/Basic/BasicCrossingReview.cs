using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace MagOps.Reporting;

public sealed record ReportCrossingSelection(
    string ProjectId, string AreaId, bool Archive, string Channel, string Version, string Crs,
    string Mapping, string SourceFingerprint, string Sha256, IReadOnlyList<ReportCrossingPoint> Points,
    string Basis = "", string ReviewedHash = "")
{
    public CrossingStats Stats() => CrossingStats.From(Points);

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(ProjectId) || string.IsNullOrWhiteSpace(AreaId) ||
            string.IsNullOrWhiteSpace(Channel) || string.IsNullOrWhiteSpace(Mapping) ||
            Version == null || Crs == null || SourceFingerprint == null || Sha256 is not { Length: 64 } ||
            Basis == null || ReviewedHash == null ||
            (Archive ? SourceFingerprint.Length != 64 : Version.Length == 0 || Crs.Length == 0) ||
            Points is not { Count: > 0 } || Points.Any(p => p == null || string.IsNullOrWhiteSpace(p.Main) ||
                string.IsNullOrWhiteSpace(p.Tie) || string.IsNullOrWhiteSpace(p.Id) || p.Reason == null ||
                !p.Included && string.IsNullOrWhiteSpace(p.Reason) || p.CsvRow < 2 ||
                !double.IsFinite(p.DifferenceNt * p.DifferenceNt)) || Stats().Used < 1)
            throw new InvalidDataException("联络线交点采用记录不完整，请检查原始明细和采用快照。");
    }

    internal bool SameInput(ReportCrossingSelection other) =>
        (this with { Points = other.Points, Basis = "", ReviewedHash = "" }) == other && Points.SequenceEqual(other.Points);

    private string Signature(BasicReportData d)
    {
        var values = new
        {
            Selection = this with { ReviewedHash = "" },
            Work = new[] { d["Area"], d["Main"], d["MainKm"], d["Tie"], d["TieKm"], d["Cross"] },
            Lines = d.Lines.Select(l => new { l.Block, l.Line, l.MotherId }),
            Sources = d.Evidence.Where(BasicCrossingBatch.IsSource).OrderBy(e => e.Role, StringComparer.Ordinal)
                .Select(e => new { e.Role, e.Sha256 })
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
    }

    public bool Confirmed(BasicReportData data) => !Archive && !string.IsNullOrWhiteSpace(Basis) &&
        ReviewedHash.Length > 0 && ReviewedHash == Signature(data);

    internal ReportCrossingSelection Review(BasicReportData data, string basis)
    {
        if (Archive) throw new InvalidDataException("历史检查线验算只供参考，不能在报告内转为已核定。");
        if (data["Cross"].Length == 0 || string.IsNullOrWhiteSpace(basis))
            throw new InvalidDataException("请说明交叉点资料与适用范围，并填写本次核定依据。");
        var reviewed = this with { Basis = basis.Trim() };
        return reviewed with { ReviewedHash = reviewed.Signature(data) };
    }

    internal string? ScopeProblem(BasicReportData data)
    {
        var numbers = new BasicAmounts(data, []);
        if (numbers["Main"] is not { } main || numbers["Tie"] is not { } tie)
            return "请核对本工区的实测主测线与联络线条数，未填写时不能核定交点范围。";
        var names = Points.Select(p => p.Main).Distinct().ToArray();
        if (names.Length > main || Points.Select(p => p.Tie).Distinct().Count() > tie)
            return "交点明细涉及的主测线或联络线条数超过表 1-1 的实测工作量，请核实统计范围。";
        if (data.Lines.Count > 0)
        {
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var line in data.Lines)
            {
                string[] keys = [line.Line.Trim(), line.MotherId.Trim(), line.Block.Trim() + "/" + line.Line.Trim()];
                foreach (string key in keys.Distinct().Where(k => k.Length > 0)) ids[key] = ids.GetValueOrDefault(key) + 1;
            }
            foreach (string name in names)
                if (ids.GetValueOrDefault(name) != 1)
                    return $"主测线“{name}”无法唯一对应逐线统计。多区块可用区块/测线号或母线身份。";
        }
        return null;
    }

    public void Withdraw(BasicReportData data, bool detach = false)
    {
        if (data.CrossingSelection != this) throw new InvalidDataException("交点采用批次已变化。");
        data.CrossingSelection = detach ? null : this with { Basis = "", ReviewedHash = "" };
        if (detach) data.Evidence.RemoveAll(BasicCrossingBatch.IsSource);
    }

    public string Summary(BasicReportData d)
    {
        var s = Stats();
        string scope = Archive ? "历史验算仅供参考。仅复核已配对记录，原始剔除情况未知。" :
            $"{Version}　{Crs}　剔除 {s.Removed} 个　{(Confirmed(d) ? "已核定，装配时复验来源" : "未核定或已变化")}";
        return $"{Channel}　列入 {s.Total} 个　计算 {s.Used} 个　差值均方根 {Format(s.RmsNt)} nT\n{scope}";
    }

    internal static string Format(double? value) => value is not { } v ? "—" :
        v.ToString(v != 0 && Math.Abs(v) < 0.000001 ? "G4" : "0.######", CultureInfo.InvariantCulture);
}

public sealed partial class BasicReportStore
{
    public BasicCrossingBatch ReadCrossings(string path)
    {
        CheckContext();
        return new(path, projectId, areaId);
    }

    private void VerifyCrossings(BasicReportData data, ReportCrossingSelection current)
    {
        var files = data.Evidence.Where(e => e.Role == BasicCrossingBatch.Detail).ToArray();
        if (current.ProjectId != projectId || current.AreaId != areaId || files.Length != 1 ||
            files[0].Sha256 != current.Sha256 || !File.Exists(files[0].Path))
            throw new InvalidDataException("联络线交点来源缺失、已更换或来自其他工区，请重新引用。");
        if (!ReadCrossings(files[0].Path).Matches(data, current))
            throw new InvalidDataException("交点明细、来源或复算结果与采用记录不符，请核实后重新引用。");
    }

    public void ReviewCrossings(BasicReportData data, string basis)
    {
        var current = data.CrossingSelection ?? throw new InvalidDataException("尚未引用联络线交点明细。");
        VerifyCrossings(data, current);
        var reviewed = current.Review(data, basis);
        if (current.ScopeProblem(data) is { } problem) throw new InvalidDataException(problem);
        data.CrossingSelection = reviewed;
    }

    private IEnumerable<string> CrossingIssues(BasicReportData data)
    {
        if (data.CrossingSelection is not { } c)
        {
            if (data.Evidence.Any(BasicCrossingBatch.IsSource)) yield return "已登记交点来源，请在联络线交点页重新引用明细。";
            yield break;
        }
        string? warning = null;
        try { VerifyCrossings(data, c); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        { warning = ex.Message; }
        if (warning != null) yield return warning;
        if (c.Archive)
        {
            yield return "原检查线验算为参考结果。仅复核已配对交点，未核定上游处理版本、坐标系和剔除情况。";
            yield break;
        }
        if (c.ScopeProblem(data) is { } problem) yield return problem;
        if (!c.Confirmed(data))
            yield return c.ReviewedHash.Length == 0 ? "请核对交点的通道、处理版本、剔除理由及适用范围，核定本批统计。" :
                "交点采用记录、工作量或适用范围在核定后变化，请重新核定。";
    }
}
