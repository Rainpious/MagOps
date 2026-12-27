namespace MagOps.Core.Processing;

/// <summary>The same catalogue drives the editor, defaults and plan validation.</summary>
public static class ProcessingCatalog
{
    public static readonly ToolDefinition[] All = Build();
    private static readonly Dictionary<string, ToolDefinition> Index = All.ToDictionary(t => t.Id, StringComparer.Ordinal);
    public static ToolDefinition Get(string tool) => Index.TryGetValue(tool, out var t) ? t :
        throw new InvalidDataException($"找不到处理工具 {tool}，请检查方案版本。");
    public static ProcessingStep Create(string tool) => new()
    {
        Tool = tool, Parameters = Get(tool).Parameters.ToDictionary(p => p.Key, p => p.Default, StringComparer.Ordinal)
    };

    public static bool IsCleaning(string tool) => tool is "invalid" or "stationary" or "spike" or "altitude"
        or "heading" or "constant" or "step" or "level" or "crossover" or "stitch";
    public static bool IsGrid(string tool) => tool is "grid" or "hanning" or "area" or "clip" or "reduce"
        or "rtp" or "rte" or "up" or "dz1" or "dz2";

    private static ToolDefinition[] Build()
    {
        const string data = "输入与磁场", clean = "测点清理", line = "测线改正", grid = "网格计算", fft = "地球物理变换";
        ToolDefinition Clean(string id, string label, string group, string detail) =>
            new(id, label, group, detail, CleaningCatalog.Parameters(id));
        ToolParameter spacing = new("spacing", "测线间距 m", "100");
        ToolParameter azimuth = new("azimuth", "测线方位角 °", "0", Hint: "格网北顺时针，0 至小于 180。");
        ToolParameter amplitude = new("amplitude", "振幅倾角 °", "20", Hint: "沿用原 REDP 参数。化赤不传入此项。");
        return
        [
            new("import","输入测点",data,"保留原始记录号和未选通道。多通道时请复核实际物理量，尤其是历史 rigai。",
                [new("field","输入列","自动"), new("quantity","通道含义","自动", ["自动","原始总场","站差","日变校正总场","调平前异常","已调平异常","网格回采异常"]),
                 new("altitudeField","海拔列","自动", Hint:"IGRF 使用海拔，不要填入离地高。")]),
            new("igrf","IGRF 与异常基准",data,"按当前有效测点的日期、经纬度和海拔计算主场。站差用 T₀ 定基准，已日改总场直接扣除主场。",
                [new("reference","站差基准","有效点居中",["有效点居中","固定 T₀"]), new("t0","固定 T₀ nT","0")]),
            Clean("invalid","无效值屏蔽",clean,"检查磁场、仪器状态和信号，保留原记录号。"),
            Clean("stationary","低位移清理",clean,"按时间和位移识别停留，不跨测段。"),
            Clean("spike","尖峰修复",clean,"识别局部窄尖峰，可只标记，避免损伤真实异常。"),
            Clean("altitude","高程异常检查",clean,"独立检查高程，磁场保持原值。需重算主场时放在 IGRF 前。"),
            Clean("heading","方向改正",line,"正向减反向。默认仅估计，核实机头方向和既有改正后才能应用。"),
            Clean("constant","常量改正",line,"按指定测线、区段叠加有符号改正量。"),
            Clean("step","阶跃修复",line,"检查异常段两端，限制跨缺测插补。"),
            Clean("level","邻线直接调平",line,"用邻线残差估计修正量，留出独立测线复核。"),
            Clean("crossover","交点调平",line,"以指定联络线作为参考，按有效交点约束测线。"),
            Clean("stitch","区块拼接",line,"按重叠点估计目标区块的偏移，参考区块保持原值。"),
            new("microlevel","Oasis 微调平",line,"DECORR 和 MICLEV，按点号核验回读。仅用于尚未微调平的磁异常。",[spacing,azimuth]),
            new("grid","最小曲率网格化",grid,"Oasis RANGRID 逐候选格距和空白半径试算，检查线间空隙。",
                [new("sourceGrd","回采母网格",Hint:"仅供网格回采异常。选 GRD 或含唯一 GRD 的 ZIP，逐点核对后直接引用母网格，跳过插值。"),
                 spacing, azimuth,new("firstCell","起始格距 m","5"),new("cellStep","格距步长 m","1"),
                 new("lastCell","最大格距 m","15"),new("stripLength","连续空隙上限 m","100"),
                 new("holdoutLines","插值留出测线",Hint:"逗号分隔的线号。单独重建核验网格，保留正式网格及其格距和空白半径。"),
                 new("protectedRows","复核保护行",Hint:"用原始数据行号或范围指定弱异常，如 12,40-55。叠加上游保护行，跟踪回采和滤波变化。")]),
            new("hanning","汉宁滤波",grid,"沿用原 GRIDFILT 权重和边缘插值。数值处理可选保留输入无效区。",
                [new("passes","遍数","3"),new("mask","边界","成图兼容",["成图兼容","保留原掩膜"])]),
            new("area","面积开闭",grid,"按连通分量面积抑制孤立亮峰或暗谷。保留无效区，检查弱异常变号。",
                [new("size","最小面积","8"),new("unit","面积单位","格",["格","平方米"]),
                 new("order","处理顺序","先开后闭",["先开后闭","先闭后开","只开","只闭"]),new("connectivity","邻接","8",["4","8"])]),
            new("clip","网格裁切",grid,"在原格网上屏蔽指定范围之外的节点。支持测区投影坐标，不改变原点和格距。",
                [new("minX","最小 X"),new("maxX","最大 X"),new("minY","最小 Y"),new("maxY","最大 Y"),
                 new("polygon","多边形 XY",Hint:"可选。用空格分隔 X Y，逗号分隔顶点。至少三个不同顶点。")]),
            new("reduce","自动化极／化赤",fft,"平均磁倾角绝对值不超过阈值时化赤，其余化极。",
                [new("threshold","倾角阈值 °","30"),amplitude]),
            new("rtp","化极",fft,"Oasis MAGMAP REDP。低纬区请检查噪声放大。",[amplitude]),
            new("rte","化赤",fft,"Oasis MAGMAP REDE，沿用本机默认参数。",[]),
            new("up","上延",fft,"相对所选输入上延。多高度默认共用同一母网格，指定输入可串联。",
                [new("height","相对上延 m","20")]),
            new("dz1","一阶垂向导数",fft,"对输入磁场网格执行一次 DRVZ 1，单位 nT/m。",[]),
            new("dz2","二阶垂向导数",fft,"对输入磁场网格执行一次 DRVZ 2，单位 nT/m²。",[])
        ];
    }
}
