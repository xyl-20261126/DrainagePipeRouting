using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Rules;

namespace DrainagePipeRouting.Core.Cost;

/// <summary>
/// 排水顺畅：背向折返惩罚。管段沿流向在 x 或 y 坐标上出现"远离立管"的分量时，
/// 按 CBack × 管径倍数 × 长度(m) × 远离分量 计罚，用于抑制 U 形/回头路（先下后上等）。
/// </summary>
public static class FlowCosts
{
    public static double BackCost(PointD from, PointD to, double lengthMm, PointD stackPos, PipeDiameter diameter, CostParameters p)
    {
        if (p.CBack <= 0 || lengthMm < 1e-9) return 0;
        var dir = (to - from) / lengthMm;
        var mid = from.Lerp(to, 0.5);
        double tx = stackPos.X - mid.X;
        double ty = stackPos.Y - mid.Y;

        double away = 0;
        const double eps = 1e-9;
        if (tx > eps && dir.X < 0) away += -dir.X;
        else if (tx < -eps && dir.X > 0) away += dir.X;
        if (ty > eps && dir.Y < 0) away += -dir.Y;
        else if (ty < -eps && dir.Y > 0) away += dir.Y;
        if (away <= 0) return 0;

        return p.CBack * p.DiameterMultiplier(diameter) * (lengthMm / 1000.0) * Math.Min(away, 1.0);
    }
}
