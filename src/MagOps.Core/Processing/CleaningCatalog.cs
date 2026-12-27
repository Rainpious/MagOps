namespace MagOps.Core.Processing;

/// <summary>Shared defaults for the editor and the numerical engine. Lengths refer to projected metres.</summary>
public static class CleaningCatalog
{
    internal static string Id(string operation) => operation.Trim().ToLowerInvariant() switch
    {
        "无效值屏蔽" => "invalid", "低位移清理" => "stationary", "尖峰修复" => "spike",
        "高程异常检查" => "altitude", "常量改正" => "constant", "阶跃修复" => "step",
        "方向改正" => "heading", "邻线直接调平" => "level", "区块拼接" => "stitch",
        "交点调平" or "联络线交点调平" => "crossover", var id => id
    };

    public static ToolParameter[] Parameters(string operation)
    {
        var id = Id(operation);
        ToolParameter[] specific = id switch
        {
            "invalid" => [
                new("mode", "检查字段", "磁场与状态", ["磁场与状态", "仅磁场", "仅状态"]),
                new("badStatus", "无效状态", "F,BAD,INVALID,ERROR,FAIL", Hint: "逗号分隔，按状态全称匹配"),
                new("sentinels", "磁场无效值", "-99999,-999999", Hint: "逗号分隔，另查空值和无穷值。磁异常零值保留"),
                new("minSignal", "低信号提示", Hint: "低于此值仅作提示，留空跳过"),
                new("action", "处理方式", "屏蔽", ["仅标记", "屏蔽"])
            ],
            "stationary" => [
                new("seconds", "持续时长 (s)", "8"), new("distanceM", "最大位移 (m)", "1"),
                new("sampleHz", "缺时间时采样率 (Hz)", Hint: "仅缺失时钟的测段使用，留空跳过该段"),
                new("action", "处理方式", "仅标记", ["仅标记", "屏蔽"])
            ],
            "spike" or "altitude" => [
                id == "spike" ? new("thresholdNt", "最小尖峰 (nT)", "15") : new("thresholdM", "最小突变 (m)", "30"),
                new("window", "窗口 (点)", "7", Hint: "5 至 101 的奇数，候选段两侧各取半窗"),
                new("maxWidth", "最大宽度 (点)", "1"),
                new("sigma", "局部噪声倍数", "6", Hint: "按两侧中位绝对偏差估计噪声"),
                new("action", "处理方式", "仅标记", ["仅标记", "屏蔽", "线性插值"],
                    id == "altitude" ? "仅更改高程掩膜或高程值，不动磁场" : "短时跳出并回归背景才可插值")
            ],
            "constant" => [
                new("offsetNt", "有符号偏移 (nT)", "0", Hint: "直接加到所选工作值，空选区将作用于全区"),
                new("taperM", "端部渐变 (m)", "0")
            ],
            "step" => [
                new("action", "修复方式", "仅标记", ["仅标记", "常量平移", "线性调整", "样条插补", "屏蔽"]),
                new("thresholdNt", "最小跳变 (nT)", "15"),
                new("window", "窗口 (点)", "7", Hint: "5 至 101 的奇数，检查跳变两端背景"),
                new("maxWidth", "最大宽度 (点)", "50", Hint: "仅处理双端受约束区段，起止行均填写时按指定段核对")
            ],
            "heading" => [
                new("method", "估计方式", "反向三线稳健估计", ["反向三线稳健估计", "同轨反向复测", "手动改正表"]),
                new("group", "分组依据", "设备与测日", ["设备与测日", "设备与架次", "测日", "全工区"]),
                new("confirmed", "已核实方向与改正历史", "否", ["否", "是"], "确认机头随航迹反转且没有重复改正，否则只估计"),
                new("reference", "基准", "两向等权", ["两向等权", "固定正向", "固定反向"]),
                new("differenceNt", "手动正向减反向 (nT)", "0", Hint: "手动模式填完整差值，两向等权时正向加负半差"),
                new("minGroups", "最少独立线组", "2", Hint: "线组之间不能共用测段"),
                new("binM", "沿线统计段长 (m)", "50", Hint: "先取分段中位数，再按线组均衡估计")
            ],
            "level" => [
                new("mode", "调平模式", "扣除横向梯度", ["扣除横向梯度", "局部常量"]),
                new("halfWindowM", "沿线半窗 (m)", "60", Hint: "中线和两侧实测均须支持，局部残差只扣半差")
            ],
            "stitch" => [
                new("referenceBlock", "参考区", Hint: "区块名，缺少区块字段时填原测线名"),
                new("targetBlock", "待调区", Hint: "仅调整此区，依据同轨重叠段估计常量")
            ],
            "crossover" => [
                new("tieLines", "固定参考线", Hint: "逗号分隔原线名，依据不同参考线的有效交点估计常量")
            ],
            _ => throw new ArgumentException($"不支持的清洗工具 {operation}。", nameof(operation))
        };
        List<ToolParameter> result = [.. specific];
        if (id is "heading" or "level" or "stitch")
        {
            result.Add(new("azimuth", "正向方位 (°)", "0", Hint: "从格网北顺时针，东西线可填 90"));
            result.Add(new("tolerance", "方位容差 (°)", "20"));
            if (id is "heading" or "level") result.Add(new("maxSpacingM", "最大单侧线距 (m)", "200"));
            if (id is "heading" or "stitch") result.Add(new("matchM", "同轨容差 (m)", "5"));
        }
        if (id is "heading" or "level" or "stitch" or "crossover")
        {
            result.Add(new("maxHeightM", "高差限制 (m)", "20", Hint: id is "heading" or "level"
                ? "三线限制中线与左右两侧横向插值高程的绝对差。逐侧高差另列供复核。同轨复测直接比较两线。"
                : "缺高程时仅允许明确选择忽略高差，或采用手动方向差"));
            result.Add(new("allowMissingHeight", "允许缺高程", "否", ["否", "是"], id is "heading" or "level"
                ? "仍排除已屏蔽高程。三线仅缺一侧时检查中线与另一侧的已知高差。"
                : "明确选择后仍将排除已屏蔽高程，已知高差仍受限"));
            result.Add(new("maxGradient", "沿线梯度上限 (nT/m)", "1"));
            result.Add(new("minPairs", id == "crossover" ? "最少参考线数" : "最少有效配对数", id == "crossover" ? "2" : "8"));
            result.Add(new("maxMadNt", "差值离散上限 (nT)", "10", Hint: "按中位绝对偏差控制估计稳定性"));
            result.Add(new("limitNt", "单侧改正限幅 (nT)", "30"));
            result.Add(new("strength", "改正强度 (%)", id == "level" ? "70" : "100", Hint: "0 至 100，仅对当前工作值估计剩余偏差"));
            result.Add(new("holdoutLines", "留出测线", Hint: id == "level"
                ? "逗号分隔原线名。留出线不参与调平，三线残差仅作输入基线，不评价改后效果"
                : "逗号分隔原线名，不参与拟合"));
        }
        result.AddRange([
            new("lines", "作用测线", Hint: "逗号分隔原线名，留空为全部。未选线仍可提供对照"),
            new("from", "起始行", Hint: "数据首行为 1，含此行，留空为首行"),
            new("to", "结束行", Hint: "含此行，留空为末行"),
            new("protectedRows", "保护行", Hint: "如 12,40-55。保护区不参与局部处理，仍沿用独立估计的方向组常量"),
            new("maxGapM", "断段距离 (m)", "100"),
            new("maxGapS", "断段时间 (s)", "10")
        ]);
        return [.. result];
    }
}
