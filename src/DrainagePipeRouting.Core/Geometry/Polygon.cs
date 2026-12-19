namespace DrainagePipeRouting.Core.Geometry;

public enum PointLocation
{
    Outside,
    Boundary,
    Inside,
}

public sealed class Polygon
{
    public IReadOnlyList<PointD> Vertices { get; }
    public Bounds Bounds { get; }
    public double SignedArea { get; }
    public double Area => Math.Abs(SignedArea);

    public Polygon(IReadOnlyList<PointD> vertices)
    {
        if (vertices.Count < 3) throw new ArgumentException("Polygon needs at least 3 vertices");
        Vertices = vertices;
        double s = 0;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < vertices.Count; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Count];
            s += a.X * b.Y - b.X * a.Y;
            if (a.X < minX) minX = a.X;
            if (a.Y < minY) minY = a.Y;
            if (a.X > maxX) maxX = a.X;
            if (a.Y > maxY) maxY = a.Y;
        }
        SignedArea = s / 2;
        Bounds = new Bounds(minX, minY, maxX, maxY);
    }

    public static Polygon Rectangle(double minX, double minY, double maxX, double maxY) => new(new[]
    {
        new PointD(minX, minY), new PointD(maxX, minY), new PointD(maxX, maxY), new PointD(minX, maxY),
    });

    public bool IsAxisAlignedRectangle()
    {
        if (Vertices.Count != 4) return false;
        for (int i = 0; i < 4; i++)
        {
            var a = Vertices[i];
            var b = Vertices[(i + 1) % 4];
            if (Math.Abs(a.X - b.X) > 1e-3 && Math.Abs(a.Y - b.Y) > 1e-3) return false;
        }
        return Area > 0 && Math.Abs(Area - Bounds.Width * Bounds.Height) < 1.0;
    }

    /// <summary>墙厚名义值：轴对齐矩形取短边，其余多边形退回 2*面积/外接矩形长边。</summary>
    public double NominalThickness()
    {
        if (IsAxisAlignedRectangle()) return Math.Min(Bounds.Width, Bounds.Height);
        var w = Bounds.Width;
        var h = Bounds.Height;
        var longSide = Math.Max(w, h);
        return longSide > 1e-9 ? Area / longSide : 0;
    }

    public PointLocation Locate(PointD p, double boundaryEps = 1e-6)
    {
        if (p.X < Bounds.MinX - boundaryEps || p.X > Bounds.MaxX + boundaryEps ||
            p.Y < Bounds.MinY - boundaryEps || p.Y > Bounds.MaxY + boundaryEps)
            return PointLocation.Outside;

        for (int i = 0; i < Vertices.Count; i++)
        {
            var a = Vertices[i];
            var b = Vertices[(i + 1) % Vertices.Count];
            if (Geom.DistPointSegment(p, a, b) <= boundaryEps) return PointLocation.Boundary;
        }

        bool inside = false;
        for (int i = 0, j = Vertices.Count - 1; i < Vertices.Count; j = i++)
        {
            var pi = Vertices[i];
            var pj = Vertices[j];
            if ((pi.Y > p.Y) != (pj.Y > p.Y))
            {
                var xCross = pj.X + (p.Y - pj.Y) * (pi.X - pj.X) / (pi.Y - pj.Y);
                if (p.X < xCross) inside = !inside;
            }
        }
        return inside ? PointLocation.Inside : PointLocation.Outside;
    }

    public bool ContainsStrict(PointD p, double eps = 1e-4) => Locate(p, eps) == PointLocation.Inside;

    public bool ContainsInsideOrBoundary(PointD p, double eps = 1e-4) => Locate(p, eps) != PointLocation.Outside;

    public double DistanceToBoundary(PointD p)
    {
        double best = double.MaxValue;
        for (int i = 0; i < Vertices.Count; i++)
        {
            var d = Geom.DistPointSegment(p, Vertices[i], Vertices[(i + 1) % Vertices.Count]);
            if (d < best) best = d;
        }
        return best;
    }
}
