using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MagOps.Reporting;

// The adopted report is workarea-scoped. Project profiles, surveys and external files are
// sources for an explicit adoption, not automatic replacements for an author's choices.
public sealed class BasicReportData
{
    public string Schema { get; set; } = "magops-basic-report-1";
    public Dictionary<string, string> Values { get; set; } = [];
    public List<ReportMapRecord> MapRecords { get; set; } = [];
    public List<ReportTrialRecord> Trials { get; set; } = [];
    public List<ReportMetricRecord> Metrics { get; set; } = [];
    public List<ReportSharedItem> Shared { get; set; } = [];
    public bool SharedReviewed { get; set; }
    public List<ReportLineDesign> DesignLines { get; set; } = [];
    public List<ReportCorner> Corners { get; set; } = [];
    public List<ReportPerson> People { get; set; } = [];
    public List<ReportInstrument> Instruments { get; set; } = [];
    public List<ReportQualityLine> Lines { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReportCrossingSelection? CrossingSelection { get; set; }
    public ReportRepeatSelection? RepeatSelection { get; set; }
    public List<ReportCheckLine> Repeats { get; set; } = [];
    public List<ReportPlate> Plates { get; set; } = [];
    public List<ReportAttachment> Attachments { get; set; } = [];
    public List<BasicEvidence> Evidence { get; set; } = [];

    [JsonIgnore]
    public string this[string key]
    {
        get => Values.GetValueOrDefault(key)?.Trim() ?? "";
        set { if (string.IsNullOrWhiteSpace(value)) Values.Remove(key); else Values[key] = value.Trim(); }
    }

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static BasicReportData Parse(string text)
    {
        using var json = JsonDocument.Parse(text);
        if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("Schema", out _))
            throw new InvalidDataException("请选用基础成果版导出的采用快照。");
        var data = JsonSerializer.Deserialize<BasicReportData>(text, Json);
        if (data == null || data.Schema != "magops-basic-report-1" || data.Values == null ||
            data.Trials == null || data.Shared == null || data.Metrics == null || data.Corners == null || data.DesignLines == null || data.MapRecords == null || data.People == null || data.Instruments == null || data.Lines == null ||
            data.Repeats == null || data.Plates == null || data.Evidence == null || data.Attachments == null)
            throw new InvalidDataException("基础成果报告字典不完整或版本不受支持。");
        data.CrossingSelection?.Validate();
        if (data.RepeatSelection is { } repeat && (repeat.Sha256 == null || repeat.Mapping == null || repeat.CalculatedError == null ||
            repeat.Basis == null || repeat.ReviewedHash == null))
            throw new InvalidDataException("重复线点对采用记录不完整。");
        if (data.Shared.Any(s => s == null || string.IsNullOrWhiteSpace(s.Key) || s.Category == null || s.Source == null ||
                s.Label == null || s.Value == null || s.Exclusive == null || s.Parent == null || s.Conflict == null) ||
            data.Shared.GroupBy(s => s.Key, StringComparer.Ordinal).Any(g => g.Count() != 1))
            throw new InvalidDataException("共用资料的来源标识为空或重复。");
        if (data.Values.Any(kv => kv.Value == null))
            throw new InvalidDataException("字典字段值不能为空对象。");
        var unknown = data.Values.Keys.Except(BasicFields.All.Select(f => f.Key)).ToList();
        if (unknown.Count > 0) throw new InvalidDataException("无法识别的报告字段：" + string.Join("、", unknown));
        foreach (object? item in data.Corners.Cast<object>().Concat(data.DesignLines).Concat(data.Trials).Concat(data.Metrics).Concat(data.MapRecords).Concat(data.People).Concat(data.Instruments)
                     .Concat(data.Lines).Concat(data.Repeats).Concat(data.Plates).Concat(data.Attachments).Concat(data.Evidence))
            if (item == null || item.GetType().GetProperties().Any(p => p.PropertyType == typeof(string) && p.GetValue(item) is null))
                throw new InvalidDataException("字典明细行包含空对象，请检查输入。");
        foreach (var item in data.Attachments) item.Validate();
        return data;
    }
}

public sealed record BasicField(string Key, string Group, string Label, string Target, bool Required = true, bool Paragraph = false);
public static class BasicFields
{
    public const string Front = "项目与署名", Amounts = "工作量", Method = "方法与部署", Quality = "质量评价",
        Results = "处理与解释";
    public static readonly IReadOnlyList<BasicField> All = new BasicField[]
    {
        new("Title", Front, "报告项目名称（含矿区、矿种）", "封面、扉页、第一章"),
        new("Area", Front, "本报告工作区", "第一章、第五章"),
        new("Client", Front, "委托单位", "第一章"),
        new("Organization", Front, "编写单位", "封面、扉页、第一章"),
        new("Author", Front, "编写人", "扉页"),
        new("Leader", Front, "项目负责", "扉页"),
        new("Director", Front, "单位负责", "扉页"),
        new("Date", Front, "提交日期或年月", "封面、扉页"),
        new("Scale", Front, "比例尺（如 1:5000）", "第一章、表 1-1、第五章"),
        new("Scope", Front, "工作范围与资料批次", "第一章", true, true),
        new("Objectives", Front, "任务目标", "第一章", true, true),
        new("Overview", Front, "主要成果", "第一章", true, true),
        new("Planned", Amounts, "设计面积（km²）", "表 1-1"),
        new("Actual", Amounts, "已核定完成面积（km²）", "表 1-1、第五章"),
        new("AreaBasis", Amounts, "完成面积依据及范围", "表 1-1", true, true),
        new("Main", Amounts, "主测线数（条）", "表 1-1、第二章、第五章"),
        new("MainKm", Amounts, "主测线长度（km）", "表 1-1", false),
        new("Repeat", Amounts, "重复线数（条）", "表 1-1、表 2-2、第五章"),
        new("RepeatKm", Amounts, "重复线长度（km）", "表 1-1、第五章", false),
        new("RepeatPlan", Amounts, "重复线设计长度（km）", "表 1-1", false),
        new("Tie", Amounts, "联络线数（条，含切割线）", "表 1-1、第二章、第五章"),
        new("TieKm", Amounts, "联络线长度（km）", "表 1-1、第五章", false),
        new("TiePlan", Amounts, "联络线设计长度（km）", "表 1-1", false),
        new("Coverage", Amounts, "批次覆盖说明（不计入完成率）", "第一章", false, true),
        new("WorkNote", Amounts, "工作量表人工备注", "表 1-1", false, true),
        new("Standards", Method, "执行依据及版本", "第二章第一节", true, true),
        new("Deployment", Method, "测线部署、线距与设计飞高", "第二章第二节", true, true),
        new("Base", Method, "日变站选址、基值和运行记录", "第二章第三节", true, true),
        new("Methods", Method, "测线飞行与采集方法", "第二章第三节", true, true),
        new("CheckMethod", Method, "检查线布设及测量方法", "第二章第三节", true, true),
        new("Records", Method, "原始资料编录与检查", "第二章第三节", true, true),
        new("Offset", Quality, "偏航距统计依据及评价", "第二章第四节", true, true),
        new("Height", Quality, "实测离地飞高及高程依据", "第二章第四节", true, true),
        new("Gps", Quality, "GPS 平面及高程静态精度", "第二章第四节", true, true),
        new("Dynamic", Quality, "动态噪声、通道及有效窗口", "第二章第四节", true, true),
        new("Air", Quality, "机载静态试验与评价", "第二章第四节", true, true),
        new("Ground", Quality, "地面静态试验与评价", "第二章第四节", true, true),
        new("RepeatBasis", Quality, "重复线通道、改正版本及剔除依据", "表 2-2", true, true),
        new("RepeatError", Quality, "采用的总均方根误差（nT）", "表 2-2", false),
        new("RepeatRate", Quality, "采用的重复线检查率（%）", "总精度评价", false),
        new("Cross", Quality, "交叉点资料与适用范围", "总精度评价", false, true),
        new("Assessment", Quality, "质量评价结论与依据", "第二章、第五章", true, true),
        new("Processing", Results, "数据处理方法、参数与先后顺序", "第三章第一节", true, true),
        new("Mapping", Results, "制图方法、单位及成图批次", "第三章第二节", true, true),
        new("Interpretation", Results, "磁异常基本特征", "第四章第一节", true, true),
        new("Structure", Results, "断裂构造解译", "第四章第二节", true, true),
        new("Conclusions", Results, "主要结论", "第五章", true, true),
        new("Recommendations", Results, "工作建议", "第五章", true, true)
    };
    public static BasicField Get(string key) => All.First(f => f.Key == key);
}

public sealed class ReportCorner
{
    [DisplayName("区块")] public string Block { get; set; } = "";
    [DisplayName("环号（外环 1）")] public int Ring { get; set; } = 1;
    [DisplayName("拐点编号")] public string Name { get; set; } = "";
    [DisplayName("经度 °E（WGS84）")] public double? Longitude { get; set; }
    [DisplayName("纬度 °N（WGS84）")] public double? Latitude { get; set; }
}

public sealed class ReportPerson
{
    [DisplayName("姓名")] public string Name { get; set; } = "";
    [DisplayName("性别")] public string Sex { get; set; } = "";
    [DisplayName("年龄")] public string Age { get; set; } = "";
    [DisplayName("专业")] public string Specialty { get; set; } = "";
    [DisplayName("职称")] public string Title { get; set; } = "";
    [DisplayName("岗位")] public string Job { get; set; } = "";
    [DisplayName("备注")] public string Note { get; set; } = "";
    [DisplayName("共用资料 ID")] public string SourceId { get; set; } = "";
}

public sealed class ReportInstrument
{
    [DisplayName("设备类别")] public string Kind { get; set; } = "";
    [DisplayName("型号或名称")] public string Model { get; set; } = "";
    [DisplayName("性能、使用条件及批次")] public string Description { get; set; } = "";
    [DisplayName("共用资料 ID")] public string SourceId { get; set; } = "";
}

public sealed class ReportQualityLine
{
    [DisplayName("区块")] public string Block { get; set; } = "";
    [DisplayName("测线号")] public string Line { get; set; } = "";
    [DisplayName("设计线号")] public string Design { get; set; } = "";
    [DisplayName("平均偏航距 m")] public double? Offset { get; set; }
    [DisplayName("最大偏航距 m")] public double? MaxOffset { get; set; }
    [DisplayName("平均离地飞高 m")] public double? Height { get; set; }
    [DisplayName("动态噪声 nT")] public double? Noise { get; set; }
    [DisplayName("偏航有效点")] public int? OffsetPoints { get; set; }
    [DisplayName("飞高有效点")] public int? HeightPoints { get; set; }
    [DisplayName("有效窗口")] public int? Windows { get; set; }
    [DisplayName("噪声仅供参考")] public bool NoiseReference { get; set; }
    [DisplayName("母线身份")] public string MotherId { get; set; } = "";
}

public sealed class ReportCheckLine
{
    [DisplayName("线号或配对名")] public string Name { get; set; } = "";
    [DisplayName("长度 km")] public double? Km { get; set; }
    [DisplayName("总点数")] public int? Total { get; set; }
    [DisplayName("计算点数")] public int? Used { get; set; }
    [DisplayName("剔除点数")] public int? Removed { get; set; }
    [DisplayName("均方根误差 nT")] public double? Error { get; set; }
    [DisplayName("关联设计线 ID")] public string DesignId { get; set; } = "";
    [DisplayName("仅作参考")] public bool ReferenceOnly { get; set; }
}

public sealed class ReportPlate
{
    public const string Material = "实际材料", Offset = "偏航距", Height = "飞高", Dynamic = "动态噪声",
        Air = "机载静态", Ground = "地面静态", Repeat = "重复线", Field = "原场", Pole = "化极",
        Equator = "化赤", First = "一阶垂导", Second = "二阶垂导", Other = "附加成果";
    public static readonly string[] Roles = [Material, Offset, Height, Dynamic, Air, Ground, Repeat, Field, Pole, Equator, First, Second, Other];
    public static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>
    {
        [Material] = "工作区实际材料图",
        [Offset] = "逐线平均偏航距统计图",
        [Height] = "逐线平均离地飞高统计图",
        [Dynamic] = "逐线动态噪声统计图",
        [Air] = "机载磁力仪静态曲线",
        [Ground] = "地面站磁力仪静态曲线",
        [Repeat] = "原测与重复测量对比图",
        [Field] = "航磁 ΔT 异常等值线平面图",
        [Pole] = "航磁化极异常等值线平面图",
        [Equator] = "航磁化赤异常等值线平面图",
        [First] = "航磁异常垂向一阶导数图",
        [Second] = "航磁异常垂向二阶导数图",
        [Other] = "航磁成果图"
    };
    [DisplayName("图件用途")] public string Role { get; set; } = Material;
    [DisplayName("区块或线号")] public string Block { get; set; } = "";
    [DisplayName("题名（可选）")] public string Caption { get; set; } = "";
    [DisplayName("图片文件")] public string Path { get; set; } = "";
    [DisplayName("来源批次")] public string Batch { get; set; } = "";
    [DisplayName("仅作参考")] public bool ReferenceOnly { get; set; }
    [DisplayName("采用时 SHA256")] public string Sha256 { get; set; } = "";
    [DisplayName("共用资料 ID")] public string SourceId { get; set; } = "";
    [DisplayName("制图依据摘要")] public string DerivedFrom { get; set; } = "";
}

public sealed class BasicEvidence
{
    [DisplayName("资料用途")] public string Role { get; set; } = "";
    [DisplayName("来源文件")] public string Path { get; set; } = "";
    [DisplayName("采用时 SHA256")] public string Sha256 { get; set; } = "";
}
