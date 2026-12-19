using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;

namespace DrainagePipeRouting.Core.Cost;

/// <summary>
/// 贴边敷设惩罚：计算管线到最近墙面/房间边界线段的距离超出免罚距离的部分，
/// 按 ∫ max(0, d(s)-clearance) ds（单位 m·m）积分，乘以 CEdge 得到该边贴边惩罚。
/// </summary>
public sealed class HugCalculator
{
    private readonly List<(PointD A, PointD B)> _edges = new();

    public HugCalculator(Scenario s)
    {
        foreach (var r in s.Rooms) AddPolygonEdges(r);
        foreach (var w in s.Walls) AddPolygonEdges(w.Polygon);
    }

    private void AddPolygonEdges(Polygon poly)
    {
        int n = poly.Vertices.Count;
        for (int i = 0; i < n; i++)
            _edges.Add((poly.Vertices[i], poly.Vertices[(i + 1) % n]));
    }

    public double DistanceToNearest(PointD p)
    {
        double best = double.MaxValue;
        foreach (var (a, b) in _edges)
        {
            double d = Geom.DistPointSegment(p, a, b);
            if (d < best) best = d;
        }
        return best;
    }

    /// <summary>返回贴边惩罚（元）。</summary>
    public double Cost(PointD a, PointD b, CostParameters p)
    {
        if (_edges.Count == 0 || p.CEdge <= 0) return 0;
        double len = PointD.Dist(a, b);
        if (len < 1e-9) return 0;
        int n = Math.Max(1, (int)Math.Ceiling(len / 25.0));
        double dsM = len / n / 1000.0;
        double clearanceM = p.HugClearanceMm / 1000.0;
        double integral = 0;
        double prev = Math.Max(0, DistanceToNearest(a) / 1000.0 - clearanceM);
        for (int i = 1; i <= n; i++)
        {
            var pt = a.Lerp(b, (double)i / n);
            double cur = Math.Max(0, DistanceToNearest(pt) / 1000.0 - clearanceM);
            integral += (prev + cur) * 0.5 * dsM;
            prev = cur;
        }
        return p.CEdge * integral;
    }
}
