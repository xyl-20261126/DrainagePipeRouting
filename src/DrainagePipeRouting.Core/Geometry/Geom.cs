namespace DrainagePipeRouting.Core.Geometry;

public readonly record struct Interval(double T0, double T1)
{
    public double Length => T1 - T0;
}

public static class Geom
{
    /// <summary>两条线段之间的最小距离（相交或接触为 0）。</summary>
    public static double DistSegmentSegment(PointD a, PointD b, PointD c, PointD d)
    {
        if (SegmentIntersectionParams(a, b, c, d, out _, out _)) return 0;
        double d1 = DistPointSegment(a, c, d);
        double d2 = DistPointSegment(b, c, d);
        double d3 = DistPointSegment(c, a, b);
        double d4 = DistPointSegment(d, a, b);
        return Math.Min(Math.Min(d1, d2), Math.Min(d3, d4));
    }

    public static double DistPointSegment(PointD p, PointD a, PointD b)
    {
        var ab = b - a;
        var len2 = PointD.Dot(ab, ab);
        if (len2 < 1e-18) return PointD.Dist(p, a);
        var t = PointD.Dot(p - a, ab) / len2;
        t = Math.Clamp(t, 0.0, 1.0);
        var q = a + ab * t;
        return PointD.Dist(p, q);
    }

    /// <summary>求线段 AB 与线段 PQ 的交点参数 t（在 AB 上）与 u（在 PQ 上）。</summary>
    public static bool SegmentIntersectionParams(PointD a, PointD b, PointD p, PointD q, out double t, out double u)
    {
        var r = b - a;
        var s = q - p;
        var denom = PointD.Cross(r, s);
        t = 0;
        u = 0;
        if (Math.Abs(denom) < 1e-12) return false;
        var qp = p - a;
        t = PointD.Cross(qp, s) / denom;
        u = PointD.Cross(qp, r) / denom;
        return t >= -1e-9 && t <= 1 + 1e-9 && u >= -1e-9 && u <= 1 + 1e-9;
    }

    /// <summary>
    /// 返回线段 AB 落在多边形严格内部的参数区间列表（升序）。沿着边界走不算内部。
    /// </summary>
    public static List<Interval> ClipInsideIntervals(Polygon poly, PointD a, PointD b)
    {
        var ts = new List<double> { 0.0, 1.0 };
        var ab = b - a;
        int n = poly.Vertices.Count;
        for (int i = 0; i < n; i++)
        {
            var p = poly.Vertices[i];
            var q = poly.Vertices[(i + 1) % n];
            var pq = q - p;
            var denom = PointD.Cross(ab, pq);
            if (Math.Abs(denom) < 1e-12)
            {
                // 平行：若共线则把端点投影进参数轴，用于切分边界贴合段
                if (Geom.DistPointSegment(p, a, b) < 1e-7 || Geom.DistPointSegment(q, a, b) < 1e-7)
                {
                    var len2 = PointD.Dot(ab, ab);
                    if (len2 > 1e-18)
                    {
                        AddT(ts, PointD.Dot(p - a, ab) / len2);
                        AddT(ts, PointD.Dot(q - a, ab) / len2);
                    }
                }
                continue;
            }
            var r = p - a;
            var t = PointD.Cross(r, pq) / denom;
            var u = PointD.Cross(r, ab) / denom;
            if (t >= -1e-9 && t <= 1 + 1e-9 && u >= -1e-9 && u <= 1 + 1e-9)
                AddT(ts, Math.Clamp(t, 0.0, 1.0));
        }
        ts.Sort();
        var merged = new List<double>();
        foreach (var t in ts)
            if (merged.Count == 0 || t - merged[^1] > 1e-9) merged.Add(t);

        var result = new List<Interval>();
        for (int i = 0; i + 1 < merged.Count; i++)
        {
            var t0 = merged[i];
            var t1 = merged[i + 1];
            if (t1 - t0 < 1e-9) continue;
            var mid = a.Lerp(b, (t0 + t1) / 2);
            if (poly.Locate(mid, 1e-7) == PointLocation.Inside)
            {
                if (result.Count > 0 && Math.Abs(result[^1].T1 - t0) < 1e-7)
                    result[^1] = new Interval(result[^1].T0, t1);
                else
                    result.Add(new Interval(t0, t1));
            }
        }
        return result;
    }

    private static void AddT(List<double> ts, double t)
    {
        if (t >= -1e-7 && t <= 1 + 1e-7) ts.Add(t);
    }

    /// <summary>线段 AB 是否整段位于多边形内或边界上。</summary>
    public static bool SegmentInsidePolygon(Polygon poly, PointD a, PointD b)
    {
        var ts = new List<double> { 0.0, 1.0 };
        var ab = b - a;
        int n = poly.Vertices.Count;
        for (int i = 0; i < n; i++)
        {
            var p = poly.Vertices[i];
            var q = poly.Vertices[(i + 1) % n];
            var pq = q - p;
            var denom = PointD.Cross(ab, pq);
            if (Math.Abs(denom) < 1e-12)
            {
                var len2 = PointD.Dot(ab, ab);
                if (len2 > 1e-18 && Geom.DistPointSegment(p, a, b) < 1e-7)
                {
                    AddT(ts, PointD.Dot(p - a, ab) / len2);
                    AddT(ts, PointD.Dot(q - a, ab) / len2);
                }
                continue;
            }
            var r = p - a;
            var t = PointD.Cross(r, pq) / denom;
            var u = PointD.Cross(r, ab) / denom;
            if (t >= -1e-7 && t <= 1 + 1e-7 && u >= -1e-7 && u <= 1 + 1e-7) AddT(ts, Math.Clamp(t, 0.0, 1.0));
        }
        ts.Sort();
        for (int i = 0; i + 1 < ts.Count; i++)
        {
            if (ts[i + 1] - ts[i] < 1e-9) continue;
            var mid = a.Lerp(b, (ts[i] + ts[i + 1]) / 2);
            if (poly.Locate(mid, 1e-6) == PointLocation.Outside) return false;
        }
        return true;
    }

    /// <summary>线段是否与多边形内部有正长度交集。</summary>
    public static bool SegmentTouchesInterior(Polygon poly, PointD a, PointD b, double minLengthT = 1e-9)
    {
        foreach (var iv in ClipInsideIntervals(poly, a, b))
            if (iv.Length > minLengthT) return true;
        return false;
    }

    /// <summary>点是否在多边形内部（严格），或按给定容差判定。</summary>
    public static bool PointInsideStrict(Polygon poly, PointD p, double eps = 1e-4) => poly.Locate(p, eps) == PointLocation.Inside;
}
