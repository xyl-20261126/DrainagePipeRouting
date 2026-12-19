using DrainagePipeRouting.Core.Geometry;

namespace DrainagePipeRouting.Core.Model;

public enum WallKind
{
    Ordinary,
    Shear,
}

public sealed class WallRegion
{
    public required Polygon Polygon { get; init; }
    public required WallKind Kind { get; init; }
    public required double Thickness { get; init; }
    public required string Layer { get; init; }
    /// <summary>普通墙中紧贴管井区域的薄墙（管井隔墙），穿越单价用 KShaft。</summary>
    public bool IsShaftWall { get; set; }
}

public enum DrainKind
{
    Sewage,
    FloorDrain,
}

public sealed class DrainPoint
{
    public required int Index { get; init; }
    public required PointD Position { get; init; }
    public required DrainKind Kind { get; init; }
    public required double SymbolRadius { get; init; }
    public string FixtureType { get; set; } = "污水";
    public int FixtureIndex { get; set; } = -1;
}

public sealed class Fixture
{
    public required string Type { get; init; }
    public required Polygon Outline { get; init; }
}

public sealed class ObstacleCircle
{
    public required PointD Center { get; init; }
    public required double Radius { get; init; }
}

public sealed class RefSegment
{
    public required PointD A { get; init; }
    public required PointD B { get; init; }
}

public sealed class Scenario
{
    public string Name { get; set; } = string.Empty;
    public string? SourcePath { get; init; }
    public List<Polygon> Rooms { get; } = new();
    public List<WallRegion> Walls { get; } = new();
    public List<Fixture> Fixtures { get; } = new();
    public List<DrainPoint> Drains { get; } = new();
    public PointD StackCenter { get; set; }
    public double StackRadius { get; set; } = 25;
    public bool HasStack { get; set; }
    public List<Polygon> Shafts { get; } = new();
    /// <summary>VPIPE-通气 通气立管：硬禁穿圆形障碍物。</summary>
    public List<ObstacleCircle> VentStacks { get; } = new();
    public List<RefSegment> RefPipes { get; } = new();
    public List<Polygon> ForbiddenShearZones { get; } = new();
    public List<string> Notes { get; } = new();

    public IEnumerable<WallRegion> OrdinaryWalls => Walls.Where(w => w.Kind == WallKind.Ordinary);
    public IEnumerable<WallRegion> ShearWalls => Walls.Where(w => w.Kind == WallKind.Shear);

    public bool PointInRoom(PointD p, double eps = 1e-4)
    {
        foreach (var r in Rooms)
            if (r.Locate(p, eps) != PointLocation.Outside) return true;
        return false;
    }

    public bool SegmentInRoom(PointD a, PointD b)
    {
        // 多个房间时取并集：只要每一小段都落在某个房间内即可
        if (Rooms.Count == 1) return Geom.SegmentInsidePolygon(Rooms[0], a, b);
        foreach (var r in Rooms)
            if (Geom.SegmentInsidePolygon(r, a, b)) return true;
        // 跨多个房间的线段（罕见）：按断点检查
        var ts = new List<double> { 0.0, 1.0 };
        foreach (var r in Rooms)
        {
            foreach (var poly in new[] { r })
            {
                int n = poly.Vertices.Count;
                for (int i = 0; i < n; i++)
                {
                    var p = poly.Vertices[i];
                    var q = poly.Vertices[(i + 1) % n];
                    if (Geom.SegmentIntersectionParams(a, b, p, q, out var t, out _)) ts.Add(Math.Clamp(t, 0, 1));
                }
            }
        }
        ts.Sort();
        for (int i = 0; i + 1 < ts.Count; i++)
        {
            if (ts[i + 1] - ts[i] < 1e-9) continue;
            var mid = a.Lerp(b, (ts[i] + ts[i + 1]) / 2);
            if (!PointInRoom(mid, 1e-5)) return false;
        }
        return true;
    }

    public bool PointStrictlyInsideAnyWall(PointD p, double eps = 1e-4)
    {
        foreach (var w in Walls)
            if (w.Polygon.Locate(p, eps) == PointLocation.Inside) return true;
        return false;
    }
}
