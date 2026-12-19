using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;
using DrainagePipeRouting.Core.Parsing;

namespace DrainagePipeRouting.Core.Serialization;

public sealed class JsonPoint
{
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class JsonPolygon
{
    public List<JsonPoint> Points { get; set; } = new();
}

public sealed class JsonWall
{
    public string Kind { get; set; } = "ordinary";
    public List<JsonPoint> Points { get; set; } = new();
}

public sealed class JsonFixture
{
    public string Type { get; set; } = string.Empty;
    public List<JsonPoint> Points { get; set; } = new();
}

public sealed class JsonDrain
{
    public double X { get; set; }
    public double Y { get; set; }
    public string Kind { get; set; } = "sewage";
    public double SymbolRadius { get; set; } = 12.5;
    public string FixtureType { get; set; } = "污水";
}

public sealed class JsonCircle
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Radius { get; set; } = 25;
}

public sealed class JsonSegment
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
}

/// <summary>一个 WPF 测试样例 JSON：除参考路径外的场景输入 + 人工参考路径/算法路径 + 参数快照。</summary>
public sealed class ScenarioDto
{
    public string Name { get; set; } = string.Empty;
    public List<JsonPolygon> Rooms { get; set; } = new();
    public List<JsonPolygon> Shafts { get; set; } = new();
    public List<JsonWall> Walls { get; set; } = new();
    public List<JsonFixture> Fixtures { get; set; } = new();
    public List<JsonDrain> Drains { get; set; } = new();
    public JsonCircle? Stack { get; set; }
    public List<JsonCircle> VentStacks { get; set; } = new();
    public List<JsonSegment> ReferenceSegments { get; set; } = new();
    public List<JsonSegment> AlgorithmSegments { get; set; } = new();
    public CostParameters? Parameters { get; set; }
}

public static class ScenarioJsonSerializer
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static void Save(string path, Scenario scenario, IEnumerable<RefSegment> referenceSegments,
        IEnumerable<RefSegment>? algorithmSegments, CostParameters? parameters)
    {
        var dto = ToDto(scenario, referenceSegments, algorithmSegments, parameters);
        var json = JsonSerializer.Serialize(dto, WriteOptions);
        File.WriteAllText(path, json, new System.Text.UTF8Encoding(false));
    }

    public static Scenario Load(string path)
    {
        var json = File.ReadAllText(path, System.Text.Encoding.UTF8);
        var dto = JsonSerializer.Deserialize<ScenarioDto>(json, ReadOptions) ?? new ScenarioDto();
        var s = FromDto(dto, path);
        ScenarioLoader.FinalizeScenario(s);
        return s;
    }

    public static Scenario CloneScenario(Scenario s)
    {
        var clone = new Scenario { Name = s.Name, SourcePath = s.SourcePath };
        foreach (var r in s.Rooms) clone.Rooms.Add(ClonePoly(r));
        foreach (var sh in s.Shafts) clone.Shafts.Add(ClonePoly(sh));
        foreach (var w in s.Walls)
            clone.Walls.Add(new WallRegion { Polygon = ClonePoly(w.Polygon), Kind = w.Kind, Thickness = w.Thickness, Layer = w.Layer, IsShaftWall = w.IsShaftWall });
        foreach (var f in s.Fixtures) clone.Fixtures.Add(new Fixture { Type = f.Type, Outline = ClonePoly(f.Outline) });
        foreach (var d in s.Drains)
            clone.Drains.Add(new DrainPoint
            {
                Index = d.Index, Position = d.Position, Kind = d.Kind, SymbolRadius = d.SymbolRadius,
                FixtureType = d.FixtureType, FixtureIndex = d.FixtureIndex,
            });
        clone.StackCenter = s.StackCenter;
        clone.StackRadius = s.StackRadius;
        clone.HasStack = s.HasStack;
        foreach (var v in s.VentStacks) clone.VentStacks.Add(new ObstacleCircle { Center = v.Center, Radius = v.Radius });
        foreach (var seg in s.RefPipes) clone.RefPipes.Add(new RefSegment { A = seg.A, B = seg.B });
        foreach (var n in s.Notes) clone.Notes.Add(n);
        return clone;
    }

    private static Polygon ClonePoly(Polygon p) => new(p.Vertices.ToList());

    private static ScenarioDto ToDto(Scenario s, IEnumerable<RefSegment> referenceSegments, IEnumerable<RefSegment>? algorithmSegments, CostParameters? parameters)
    {
        var dto = new ScenarioDto
        {
            Name = s.Name,
            Parameters = parameters,
            Stack = s.HasStack ? new JsonCircle { X = s.StackCenter.X, Y = s.StackCenter.Y, Radius = s.StackRadius } : null,
        };
        foreach (var r in s.Rooms) dto.Rooms.Add(ToPoly(r));
        foreach (var sh in s.Shafts) dto.Shafts.Add(ToPoly(sh));
        foreach (var w in s.Walls)
            dto.Walls.Add(new JsonWall { Kind = w.Kind == WallKind.Shear ? "shear" : "ordinary", Points = w.Polygon.Vertices.Select(v => new JsonPoint { X = v.X, Y = v.Y }).ToList() });
        foreach (var f in s.Fixtures)
            dto.Fixtures.Add(new JsonFixture { Type = f.Type, Points = f.Outline.Vertices.Select(v => new JsonPoint { X = v.X, Y = v.Y }).ToList() });
        foreach (var d in s.Drains)
            dto.Drains.Add(new JsonDrain { X = d.Position.X, Y = d.Position.Y, Kind = d.Kind == DrainKind.FloorDrain ? "floorDrain" : "sewage", SymbolRadius = d.SymbolRadius, FixtureType = d.FixtureType });
        foreach (var v in s.VentStacks)
            dto.VentStacks.Add(new JsonCircle { X = v.Center.X, Y = v.Center.Y, Radius = v.Radius });
        foreach (var seg in referenceSegments)
            dto.ReferenceSegments.Add(new JsonSegment { X1 = seg.A.X, Y1 = seg.A.Y, X2 = seg.B.X, Y2 = seg.B.Y });
        if (algorithmSegments != null)
            foreach (var seg in algorithmSegments)
                dto.AlgorithmSegments.Add(new JsonSegment { X1 = seg.A.X, Y1 = seg.A.Y, X2 = seg.B.X, Y2 = seg.B.Y });
        return dto;
    }

    private static JsonPolygon ToPoly(Polygon p) => new()
    {
        Points = p.Vertices.Select(v => new JsonPoint { X = v.X, Y = v.Y }).ToList(),
    };

    private static Scenario FromDto(ScenarioDto dto, string? sourcePath)
    {
        var s = new Scenario { Name = dto.Name, SourcePath = sourcePath };
        foreach (var r in dto.Rooms) s.Rooms.Add(ToPolygon(r.Points));
        foreach (var sh in dto.Shafts) s.Shafts.Add(ToPolygon(sh.Points));
        foreach (var w in dto.Walls)
        {
            var poly = ToPolygon(w.Points);
            var kind = w.Kind.Equals("shear", StringComparison.OrdinalIgnoreCase) ? WallKind.Shear : WallKind.Ordinary;
            s.Walls.Add(new WallRegion { Polygon = poly, Kind = kind, Thickness = poly.NominalThickness(), Layer = kind == WallKind.Shear ? "A-SHEAR" : "A-WALL" });
        }
        foreach (var f in dto.Fixtures)
            s.Fixtures.Add(new Fixture { Type = f.Type, Outline = ToPolygon(f.Points) });
        int idx = 0;
        foreach (var d in dto.Drains)
        {
            var kind = d.Kind.Equals("floorDrain", StringComparison.OrdinalIgnoreCase) ? DrainKind.FloorDrain : DrainKind.Sewage;
            s.Drains.Add(new DrainPoint
            {
                Index = idx++,
                Position = new PointD(d.X, d.Y),
                Kind = kind,
                SymbolRadius = d.SymbolRadius > 0 ? d.SymbolRadius : (kind == DrainKind.FloorDrain ? 47 : 12.5),
                FixtureType = string.IsNullOrEmpty(d.FixtureType) ? (kind == DrainKind.FloorDrain ? "地漏" : "污水") : d.FixtureType,
            });
        }
        if (dto.Stack != null)
        {
            s.HasStack = true;
            s.StackCenter = new PointD(dto.Stack.X, dto.Stack.Y);
            s.StackRadius = dto.Stack.Radius > 1 ? dto.Stack.Radius : 25;
        }
        foreach (var v in dto.VentStacks)
            s.VentStacks.Add(new ObstacleCircle { Center = new PointD(v.X, v.Y), Radius = v.Radius > 1 ? v.Radius : 25 });
        foreach (var seg in dto.ReferenceSegments)
            s.RefPipes.Add(new RefSegment { A = new PointD(seg.X1, seg.Y1), B = new PointD(seg.X2, seg.Y2) });
        return s;
    }

    private static Polygon ToPolygon(List<JsonPoint> pts)
    {
        var list = new List<PointD>();
        foreach (var p in pts)
        {
            var pt = new PointD(p.X, p.Y);
            if (list.Count == 0 || PointD.Dist(list[^1], pt) > 1e-6) list.Add(pt);
        }
        if (list.Count > 1 && PointD.Dist(list[0], list[^1]) <= 1e-6) list.RemoveAt(list.Count - 1);
        if (list.Count < 3) throw new InvalidDataException("JSON 多边形顶点不足 3 个");
        return new Polygon(list);
    }
}
