using DrainagePipeRouting.Core.Model;
using DrainagePipeRouting.Core.Geometry;

namespace DrainagePipeRouting.Core.Cost;

public sealed class CrossingEvent
{
    public required WallKind Kind { get; init; }
    public required double ThicknessMm { get; init; }
    public required double Price { get; init; }
    public PointD Location { get; init; }
    public bool IsShaftWall { get; init; }
}

public sealed class SegmentAnalysis
{
    public bool Valid { get; set; } = true;
    public string? InvalidReason { get; set; }
    public double CrossingCost { get; set; }
    public List<CrossingEvent> Crossings { get; } = new();
}

/// <summary>
/// 线段穿越分析：房间边界硬约束、剪力墙禁穿区、禁止沿墙内走、禁止非垂直穿墙、穿越计价。
/// 图构建与代价评估共用同一实现，保证口径一致。
/// </summary>
public static class SegmentAnalyzer
{
    private const double MergeGap = 1e-7;

    public static SegmentAnalysis Analyze(Scenario s, CostParameters p, PointD a, PointD b, bool checkRoom = true)
    {
        var result = new SegmentAnalysis();
        var len = PointD.Dist(a, b);
        if (len < 1e-9) return result;

        if (s.PointStrictlyInsideAnyWall(a, 1e-4) || s.PointStrictlyInsideAnyWall(b, 1e-4))
        {
            return Fail(result, "节点落在墙体内部（禁止沿墙内走）");
        }
        if (checkRoom && !s.SegmentInRoom(a, b))
        {
            return Fail(result, "线段超出 A-ROOM");
        }

        // VPIPE-通气 通气立管：硬禁穿圆形障碍物
        foreach (var vent in s.VentStacks)
        {
            if (PointD.Dist(a, vent.Center) < vent.Radius - 1e-6 ||
                PointD.Dist(b, vent.Center) < vent.Radius - 1e-6 ||
                Geom.DistPointSegment(vent.Center, a, b) < vent.Radius - 1e-6)
                return Fail(result, "穿越/进入 VPIPE-通气 通气立管禁穿区");
        }

        // 剪力墙端部/拐弯禁穿区
        foreach (var zone in s.ForbiddenShearZones)
        {
            foreach (var iv in Geom.ClipInsideIntervals(zone, a, b))
            {
                if (iv.Length * len > 0.05)
                    return Fail(result, "穿越剪力墙端部/拐角 200mm 禁穿区");
            }
        }

        AddCategory(p, a, b, len, result, s.OrdinaryWalls, WallKind.Ordinary,
            w => w.IsShaftWall ? p.KShaft : p.KWall, enforceChordLimit: true);
        if (!result.Valid) return result;
        AddCategory(p, a, b, len, result, s.ShearWalls, WallKind.Shear,
            w => p.KShear, enforceChordLimit: true);
        if (!result.Valid) return result;
        return result;
    }

    /// <summary>
    /// 穿越墙体必须垂直于墙面。当前墙/剪力墙/门窗洞口均按轴对齐矩形绘制：
    /// 长边为水平的横墙，管线必须竖直穿过（|dx|≈0）；长边为竖直的竖墙，管线必须水平穿过（|dy|≈0）。
    /// </summary>
    public static bool IsPerpendicularCrossing(Polygon poly, PointD a, PointD b, double angleTolDeg)
    {
        var bd = poly.Bounds;
        var d = b - a;
        double len = d.Length;
        if (len < 1e-9) return true;
        double sinTol = Math.Sin(angleTolDeg * Math.PI / 180.0);
        if (Math.Abs(bd.Width - bd.Height) < 1e-6)
            return Math.Abs(d.X) / len <= sinTol || Math.Abs(d.Y) / len <= sinTol;
        if (bd.Width > bd.Height)
            return Math.Abs(d.X) / len <= sinTol; // 横墙：管竖向穿
        return Math.Abs(d.Y) / len <= sinTol;     // 竖墙：管横向穿
    }

    private static bool IsParallelTooClose(Polygon wall, PointD a, PointD b, CostParameters p)
    {
        var d = b - a;
        double len = d.Length;
        if (len < 1e-9) return false;
        double sinTol = Math.Sin(p.AngleToleranceDeg * Math.PI / 180.0);
        int n = wall.Vertices.Count;
        for (int i = 0; i < n; i++)
        {
            var p0 = wall.Vertices[i];
            var p1 = wall.Vertices[(i + 1) % n];
            var e = p1 - p0;
            double elen = e.Length;
            if (elen < 1e-9) continue;
            if (Math.Abs(PointD.Cross(d, e)) / (len * elen) > sinTol) continue;
            double dist = Geom.DistSegmentSegment(a, b, p0, p1);
            if (dist < p.WallClearanceMm - p.WallClearanceTolMm) return true;
        }
        return false;
    }

    private static void AddCategory(
        CostParameters p, PointD a, PointD b, double len, SegmentAnalysis result,
        IEnumerable<WallRegion> walls, WallKind kind, Func<WallRegion, double> perMeterPrice,
        bool enforceChordLimit)
    {
        var raw = new List<(double T0, double T1, double Thickness, double PerM, bool IsShaft)>();
        foreach (var w in walls)
        {
            var ivs = Geom.ClipInsideIntervals(w.Polygon, a, b);
            if (ivs.Count == 0)
            {
                // 平行于墙体的管段距墙至少 WallClearanceMm（不被该墙穿越时）
                if (enforceChordLimit && IsParallelTooClose(w.Polygon, a, b, p))
                {
                    Fail(result, $"管线平行于墙体且距墙不足 {p.WallClearanceMm:F0}mm（墙层 {w.Layer} 厚 {w.Thickness:F0}mm）");
                    return;
                }
                continue;
            }

            if (!IsPerpendicularCrossing(w.Polygon, a, b, p.AngleToleranceDeg))
            {
                Fail(result, "禁止非垂直穿越墙体（穿墙管道必须垂直于墙面）");
                return;
            }

            double perM = perMeterPrice(w);
            foreach (var iv in ivs)
            {
                double chordMm = iv.Length * len;
                if (enforceChordLimit)
                {
                    double limit = Math.Sqrt(2) * w.Thickness + p.ChordToleranceMm;
                    if (chordMm > limit)
                    {
                        Fail(result, $"禁止沿墙内走（墙内弦长 {chordMm:F1}mm > √2×墙厚 {w.Thickness:F1}mm）");
                        return;
                    }
                }
                raw.Add((iv.T0, iv.T1, w.Thickness, perM, w.IsShaftWall));
            }
        }
        if (raw.Count == 0) return;

        raw.Sort((x, y) => x.T0.CompareTo(y.T0));
        var groups = new List<(double T0, double T1, double Thickness, double PerM, bool IsShaft, double BestLen)>();
        foreach (var item in raw)
        {
            double span = item.T1 - item.T0;
            if (groups.Count > 0 && item.T0 <= groups[^1].T1 + MergeGap)
            {
                var g = groups[^1];
                double newT1 = Math.Max(g.T1, item.T1);
                double newThickness = g.Thickness, newPerM = g.PerM;
                bool newShaft = g.IsShaft;
                double newBest = g.BestLen;
                if (span > g.BestLen)
                {
                    newBest = span;
                    newThickness = item.Thickness;
                    newPerM = item.PerM;
                    newShaft = item.IsShaft;
                }
                groups[^1] = (g.T0, newT1, newThickness, newPerM, newShaft, newBest);
            }
            else
            {
                groups.Add((item.T0, item.T1, item.Thickness, item.PerM, item.IsShaft, span));
            }
        }

        foreach (var g in groups)
        {
            double price = g.PerM * (g.Thickness / 1000.0);
            var mid = a.Lerp(b, (g.T0 + g.T1) / 2);
            result.Crossings.Add(new CrossingEvent
            {
                Kind = kind,
                ThicknessMm = g.Thickness,
                Price = price,
                Location = mid,
                IsShaftWall = g.IsShaft,
            });
            result.CrossingCost += price;
        }
    }

    private static SegmentAnalysis Fail(SegmentAnalysis r, string reason)
    {
        r.Valid = false;
        r.InvalidReason = reason;
        return r;
    }
}
