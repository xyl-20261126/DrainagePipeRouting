namespace DrainagePipeRouting.Core.Rules;

public enum PipeDiameter
{
    DN50,
    DN75,
    DN100,
}

public static class DiameterRules
{
    public const string WcType = "大便器";

    /// <summary>
    /// 管径规则：
    /// 单支路：大便器 DN100，其余 DN50；
    /// 多路汇合：含大便器 → DN100；否则 2 个 → DN75；≥3 个 → DN100。
    /// </summary>
    public static PipeDiameter ForServed(IReadOnlyCollection<string> fixtureTypes)
    {
        if (fixtureTypes.Count == 0)
            throw new ArgumentException("管段没有服务任何洁具");
        if (fixtureTypes.Count == 1)
            return fixtureTypes.First().Contains(WcType, StringComparison.Ordinal) ? PipeDiameter.DN100 : PipeDiameter.DN50;
        if (fixtureTypes.Any(t => t.Contains(WcType, StringComparison.Ordinal)))
            return PipeDiameter.DN100;
        return fixtureTypes.Count == 2 ? PipeDiameter.DN75 : PipeDiameter.DN100;
    }

    public static int Millimeters(PipeDiameter d) => d switch
    {
        PipeDiameter.DN50 => 50,
        PipeDiameter.DN75 => 75,
        PipeDiameter.DN100 => 100,
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };
}

public static class InstallationLengthRules
{
    /// <summary>单侧安装长度（mm）：DN50=60，DN75=75，DN100=90。</summary>
    public static double OneSideInstallMm(PipeDiameter d) => d switch
    {
        PipeDiameter.DN50 => 60,
        PipeDiameter.DN75 => 75,
        PipeDiameter.DN100 => 90,
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    /// <summary>相邻两个管件节点之间的直管段最小长度 = 安装长度 × 2。</summary>
    public static double RequiredStraightMm(PipeDiameter d) => OneSideInstallMm(d) * 2;
}
