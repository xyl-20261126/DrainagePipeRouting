using DrainagePipeRouting.Core.Rules;

namespace DrainagePipeRouting.Core.Cost;

/// <summary>目标函数与几何规则参数（单位约定：长度 mm，c_p 元/m）。</summary>
public sealed class CostParameters
{
    /// <summary>管线单位长度成本（元/m）。</summary>
    public double Cp { get; set; } = 1.0;
    /// <summary>单个转弯管件成本（45°/90° 同价，元/个，再乘管径倍数）。</summary>
    public double Cf { get; set; } = 0.5;
    /// <summary>45° 转弯水力惩罚基数（元/次，按管径乘以倍数）。</summary>
    public double W45 { get; set; } = 0.15;
    /// <summary>90° 转弯水力惩罚基数（元/次，按管径乘以倍数）。</summary>
    public double W90 { get; set; } = 0.60;
    /// <summary>转弯惩罚的管径倍数：DN50。</summary>
    public double TurnMultDn50 { get; set; } = 1.0;
    /// <summary>转弯惩罚的管径倍数：DN75。</summary>
    public double TurnMultDn75 { get; set; } = 1.8;
    /// <summary>转弯惩罚的管径倍数：DN100（大便器支管/主干管，排水顺畅优先）。</summary>
    public double TurnMultDn100 { get; set; } = 3.5;
    /// <summary>贴边敷设：离墙超过 HugClearanceMm 的部分按长度×超出距离计惩罚（元/(m·m)）。</summary>
    public double CEdge { get; set; } = 8.0;
    /// <summary>贴边敷设免罚距离（mm）：管线距最近墙面/房间边界不超过该值不罚。</summary>
    public double HugClearanceMm { get; set; } = 250.0;
    /// <summary>背向折返惩罚基数（元/m）：流向在 x/y 上远离立管的分量按此惩罚，抑制 U 形绕行。</summary>
    public double CBack { get; set; } = 10.0;
    /// <summary>普通墙穿越单价：元 / (次·米墙厚名义值)。</summary>
    public double KWall { get; set; } = 2.0;
    /// <summary>管井隔墙（紧贴 A-SHAFT 的薄普通墙）穿越单价：元 / (次·米墙厚名义值)。</summary>
    public double KShaft { get; set; } = 0.2;
    /// <summary>剪力墙穿越单价：元 / (次·米墙厚名义值)。</summary>
    public double KShear { get; set; } = 10.0;
    /// <summary>管线穿越墙体后至少出墙的距离（mm），未达到前不得转弯。</summary>
    public double WallExitStraightMm { get; set; } = 50.0;
    /// <summary>出墙距离判定容差（mm）。</summary>
    public double WallExitTolMm { get; set; } = 0.5;
    /// <summary>平行于墙体的管段距墙面的最小净距（mm）。</summary>
    public double WallClearanceMm { get; set; } = 100.0;
    /// <summary>距墙净距判定容差（mm）。</summary>
    public double WallClearanceTolMm { get; set; } = 0.5;
    /// <summary>禁止沿墙内走的判定容差：墙内弦长 ≤ √2×墙厚 + 容差。</summary>
    public double ChordToleranceMm { get; set; } = 0.5;
    /// <summary>方向判定容差（度）。</summary>
    public double AngleToleranceDeg { get; set; } = 0.5;

    public double DiameterMultiplier(PipeDiameter d) => d switch
    {
        PipeDiameter.DN50 => TurnMultDn50,
        PipeDiameter.DN75 => TurnMultDn75,
        PipeDiameter.DN100 => TurnMultDn100,
        _ => 1.0,
    };

    public double TurnCost(int diffUnits, PipeDiameter? diameter = null)
    {
        double mult = diameter.HasValue ? DiameterMultiplier(diameter.Value) : 1.0;
        return diffUnits switch
        {
            0 => 0,
            1 => (Cf + W45) * mult,
            2 => (Cf + W90) * mult,
            _ => double.PositiveInfinity,
        };
    }
}
