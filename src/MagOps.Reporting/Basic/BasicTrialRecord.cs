using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MagOps.Reporting;

public sealed partial class ReportTrialRecord
{
    [DisplayName("试验名称")] public string Name { get; set; } = "";
    [DisplayName("类型")] public string Kind { get; set; } = "";
    [JsonIgnore, DisplayName("采用状态")] public string Status { get; set; } = "";
    [DisplayName("原始点数")] public int? InputPoints { get; set; }
    [DisplayName("抽点记录数")] public int? ResampledPoints { get; set; }
    [DisplayName("有效磁值点数")] public int? ValidMagneticPoints { get; set; }
    [DisplayName("时长 s")] public double? Duration { get; set; }
    [DisplayName("间隔 s")] public double? Interval { get; set; }
    [DisplayName("有效窗口")] public int? Windows { get; set; }
    [DisplayName("静态噪声 nT")] public double? Noise { get; set; }
    [DisplayName("平面重复性 m")] public double? Plane { get; set; }
    [DisplayName("高程重复性 m")] public double? Vertical { get; set; }
    [DisplayName("开始 UTC")] public string Start { get; set; } = "";
    [DisplayName("结束 UTC")] public string End { get; set; } = "";
    [DisplayName("设备及运行条件")] public string Conditions { get; set; } = "";
    [DisplayName("核定依据")] public string Basis { get; set; } = "";
    [DisplayName("来源文件")] public string Path { get; set; } = "";
    [DisplayName("来源 SHA256")] public string Sha256 { get; set; } = "";
    [DisplayName("试验记录摘要")] public string InitialHash { get; set; } = "";
    [DisplayName("核定值摘要")] public string ReviewedHash { get; set; } = "";
    [JsonIgnore] public string EvidenceRole => "独立静态试验 · " + Kind + " · " + Name;
    [JsonIgnore] public string Field => Kind switch { "GPS" => "Gps", "AIR" => "Air", "GROUND" => "Ground", _ => "" };
    [JsonIgnore] public string Role => Kind switch { "AIR" => ReportPlate.Air, "GROUND" => ReportPlate.Ground, _ => "" };
    [JsonIgnore]
    public bool Confirmed => !string.IsNullOrWhiteSpace(Basis) &&
        InitialHash == Signature("") && ReviewedHash == Signature(Basis);
    [JsonIgnore] public bool HasResult => Kind == "GPS" ? Plane.HasValue && Vertical.HasValue : Noise.HasValue && Windows >= 2;
    [JsonIgnore] public string State => Confirmed ? "已核定" : !HasResult ? "有效数据不足" : ReviewedHash.Length > 0 ? "核定后有变化" : "待核定";

    private string Signature(string basis) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Kind,
        Name,
        Sha256,
        Conditions,
        Start,
        End,
        Interval,
        InputPoints,
        ResampledPoints,
        Duration,
        Windows,
        Noise,
        Plane,
        Vertical,
        // Older evidence has neither property and must retain its original signature.
        basis = (basis.Length == 0 || string.IsNullOrEmpty(BatchHash) ? basis : basis + "\u001f" + BatchHash)
            + (ValidMagneticPoints is int n ? "\u001fvalid=" + n.ToString(CultureInfo.InvariantCulture) : "")
    })));

    internal static ReportTrialRecord From(ReportStaticTrial input, ReportStaticResult result, ReportSource source)
    {
        var record = new ReportTrialRecord
        {
            Kind = result.Kind,
            Name = result.Name,
            Start = input.StartUtc,
            End = input.EndUtc,
            Conditions = result.Conditions,
            Interval = input.SampleIntervalSeconds,
            Path = source.Path,
            Sha256 = source.Sha256,
            InputPoints = result.InputPoints,
            ResampledPoints = result.ResampledPoints,
            ValidMagneticPoints = result.Kind == "GPS" || result.Curve == null ? null :
                result.Curve.Count(p=>p.RawMagNt is double v && double.IsFinite(v)),
            Duration = result.DurationSeconds,
            Windows = result.Kind == "GPS" ? null : result.NoiseWindows,
            Noise = result.Kind == "GPS" ? null : result.NoiseNt,
            Plane = result.PlaneRepeatabilityM,
            Vertical = result.VerticalRepeatabilityM
        };
        record.InitialHash = record.Signature("");
        return record;
    }

    public void Review(string basis)
    {
        if (string.IsNullOrWhiteSpace(basis)) throw new InvalidDataException("请填写本次静态试验的采用依据。");
        if (!HasResult) throw new InvalidDataException("本次试验有效数据不足，不能核定为交付结果。");
        if (!File.Exists(Path) || Interval is null or <= 0 || InitialHash != Signature(""))
            throw new InvalidDataException("试验记录不完整或输入已有变化，请重新引用。");
        if (!string.IsNullOrEmpty(BatchHash)) NoiseEvidence(BatchHash);
        var trial = new ReportStaticTrial
        {
            Name = Name,
            Kind = Kind,
            StartUtc = Start,
            EndUtc = End,
            SampleIntervalSeconds = Interval.Value,
            Conditions = Conditions,
            CsvPath = Path,
            Confirmed = true
        };
        var files = new List<ReportSource>();
        var result = ReportStaticStatistics.Build(new() { StaticTrials = [trial] }, files, [], []).Single();
        var check = From(trial, result, files.Single());
        if (ValidMagneticPoints == null) check.ValidMagneticPoints = null;
        if (check.Signature("") != InitialHash)
            throw new InvalidDataException("当前文件重算值或来源与已选记录不一致，请核实后重新引用。");
        Basis = basis.Trim();
        ReviewedHash = Signature(Basis);
    }

    public void Withdraw() { Basis = ""; ReviewedHash = ""; }

    public string Description()
    {
        static string F(double? v) => v?.ToString("0.######", CultureInfo.InvariantCulture) ?? "—";
        string start = Start.Replace('T', ' ').TrimEnd('Z');
        string finish = End.Replace('T', ' ').TrimEnd('Z');
        if (start.Length >= 11 && finish.Length >= 11 && start[..11] == finish[..11]) finish = finish[11..];
        string text = $"{Name}　选取 {start} 至 {finish}（UTC）的试验资料，共 {InputPoints} 个原始测点，观测历时 {F(Duration)} s。";
        if (Conditions.Length > 0) text += Conditions.TrimEnd('。') + "。";
        if (Kind == "GPS")
        {
            if (Plane != null) text += $"平面重复性为 {F(Plane)} m。";
            if (Vertical != null) text += $"高程重复性为 {F(Vertical)} m。";
            text += "平面重复性取两个水平分量样本标准差的平方和开方，高程重复性取海拔样本标准差。";
        }
        else
        {
            text += $"按 {F(Interval)} s 间隔抽取 {ResampledPoints} 条记录";
            text += ValidMagneticPoints is int n ? $"，其中 {n} 个测点的磁值有效。" : "。";
            if (Noise != null)
                text += $"以原始磁场序列的四阶差分除以 16 后求样本标准差，采用 {Windows} 个窗口，静态噪声为 {F(Noise)} nT。";
        }
        if (!HasResult) text += "有效数据不足，未取得完整试验结果。";
        return Confirmed ? text : "计算参考　" + text;
    }

    public void Remove(BasicReportData data)
    {
        if (!data.Trials.Remove(this)) throw new InvalidDataException("试验选择已变化。");
        data.Evidence.RemoveAll(e => e.Role == EvidenceRole || e.Role == NoiseBatchRole);
        data.Plates.RemoveAll(p => p.Role == Role && p.Block == Name && p.DerivedFrom.Length > 0);
        foreach (var p in data.Plates.Where(p => p.Role == Role && p.Block == Name)) p.ReferenceOnly = true;
    }

    internal static void Validate(BasicReportData data, List<BasicIssue> issues)
    {
        if (data.Trials.GroupBy(t => t.Name.Trim()).Any(g => g.Count() != 1))
            issues.Add(new("静态试验", "试验名称重复，请明确每个独立试验的名称、仪器和时段。"));
        foreach (var t in data.Trials)
        {
            if (t.Field.Length == 0 || string.IsNullOrWhiteSpace(t.Name) || string.IsNullOrWhiteSpace(t.Conditions) ||
                t.Start.Length == 0 || t.End.Length == 0 || t.Interval is null or <= 0 || t.InputPoints is null or < 1 ||
                t.InitialHash != t.Signature("") || !data.Evidence.Any(e => e.Role == t.EvidenceRole && e.Path == t.Path && e.Sha256 == t.Sha256))
                issues.Add(new("静态试验", t.Name + " 的试验条件、来源或计算记录不完整，请重新引用。"));
            if (!t.NoiseEvidenceMatches(data))
                issues.Add(new("静态试验", t.Name + " 的验算批次或附件已变更，请重新引用。"));
            if (!t.Confirmed || !t.HasResult)
                issues.Add(new("静态试验", t.Name + "　" + t.State + "，请复核仪器、运行条件、试验时段与计算方法。"));
            if (t.Role.Length > 0)
            {
                bool single = data.Trials.Count(r => r.Kind == t.Kind) == 1;
                if (data.Plates.Count(p => p.Role == t.Role && (p.Block.Trim() == t.Name.Trim() || p.Block.Trim() == "" && single)) != 1)
                    issues.Add(new("静态试验", t.Name + " 需对应一张" + t.Role + "曲线。多次试验请在图件的区块或线号栏填写试验名称。"));
            }
        }
        foreach (var group in data.Trials.Where(t => t.Role.Length > 0).GroupBy(t => (t.Sha256, t.Start, t.End)))
            if (group.Select(t => t.Kind).Distinct().Count() > 1)
                issues.Add(new("静态试验", "机载和地面站采用了文件指纹、时段完全相同的原始磁数据，请分开核实试验来源。"));
    }
}
