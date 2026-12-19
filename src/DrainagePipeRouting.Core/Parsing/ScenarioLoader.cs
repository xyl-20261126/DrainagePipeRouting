using DrainagePipeRouting.Core.Dxf;
using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;

namespace DrainagePipeRouting.Core.Parsing;

public static class ScenarioLoader
{
    public const string LayerRoom = "A-ROOM";
    public const string LayerWall = "A-WALL";
    public const string LayerShear = "A-SHEAR";
    public const string LayerShaft = "A-SHAFT";
    public const string LayerFixturePrefix = "P-FIXTURE-";
    public const string LayerEquipSewage = "EQUIP_污水";
    public const string LayerEquipFloorDrain = "EQUIP_地漏";
    public const string LayerStack = "VPIPE-污水";
    public const string LayerVentStack = "VPIPE-通气";
    public const string LayerPipe = "PIPE-污水";

    public const double SewageSymbolRadius = 12.5;
    public const double FloorDrainSymbolRadius = 47.0;

    public static Scenario LoadFromDxf(string dxfPath, string name)
    {
        var entities = DxfParser.ParseEntities(dxfPath);
        var scenario = new Scenario { Name = name, SourcePath = dxfPath };
        ParseEntitiesInto(scenario, entities);
        FinalizeScenario(scenario);
        return scenario;
    }

    public static Scenario LoadFromEntities(IEnumerable<DxfEntity> entities, string name)
    {
        var scenario = new Scenario { Name = name };
        ParseEntitiesInto(scenario, entities);
        FinalizeScenario(scenario);
        return scenario;
    }

    private static bool IsRoutingRelevantLayer(string layer)
    {
        return layer.Equals(LayerRoom, StringComparison.Ordinal)
            || layer.Equals(LayerWall, StringComparison.Ordinal)
            || layer.Equals(LayerShear, StringComparison.Ordinal)
            || layer.Equals(LayerShaft, StringComparison.Ordinal)
            || layer.StartsWith(LayerFixturePrefix, StringComparison.Ordinal)
            || layer.Equals(LayerEquipSewage, StringComparison.Ordinal)
            || layer.Equals(LayerEquipFloorDrain, StringComparison.Ordinal)
            || layer.Equals(LayerStack, StringComparison.Ordinal)
            || layer.Equals(LayerVentStack, StringComparison.Ordinal)
            || layer.Equals(LayerPipe, StringComparison.Ordinal);
    }

    private static bool IsObsoleteLayer(string layer)
    {
        if (layer.Equals("A-DOORWINDOW", StringComparison.Ordinal) || layer.Equals("P-SHOWERAREA", StringComparison.Ordinal))
            return true;
        if (layer.StartsWith(LayerFixturePrefix, StringComparison.Ordinal))
        {
            var type = layer.Substring(LayerFixturePrefix.Length);
            return type is "淋浴" or "洗菜盆" or "洗衣机";
        }
        return false;
    }

    private static readonly HashSet<string> AllowedFixtureTypes = new() { "大便器", "台盆", "浴缸" };

    private static void ParseEntitiesInto(Scenario scenario, IEnumerable<DxfEntity> entities)
    {
        var proxyCounts = new Dictionary<string, int>();
        var misplacedPolyCounts = new Dictionary<string, int>();
        var obsoleteCounts = new Dictionary<string, int>();
        var openPolyCounts = new Dictionary<string, int>();
        var badVertexCounts = new Dictionary<string, int>();
        var unknownFixtureCounts = new Dictionary<string, int>();
        var badTypeCounts = new Dictionary<(string Layer, string RawType), int>();

        bool TryGetPoly(DxfEntity e, string layer, out Polygon poly)
        {
            poly = null!;
            if (e.Type != DxfEntityType.LwPolyline)
            {
                var key = (layer, string.IsNullOrEmpty(e.RawType) ? e.Type.ToString() : e.RawType);
                badTypeCounts[key] = badTypeCounts.GetValueOrDefault(key) + 1;
                return false;
            }
            if (!e.Closed)
                openPolyCounts[layer] = openPolyCounts.GetValueOrDefault(layer) + 1;
            if (e.Vertices.Count < 3)
            {
                badVertexCounts[layer] = badVertexCounts.GetValueOrDefault(layer) + 1;
                return false;
            }
            poly = MakePolygon(e.Vertices);
            return true;
        }

        void AddBadType(string layer, DxfEntity e)
        {
            var key = (layer, string.IsNullOrEmpty(e.RawType) ? e.Type.ToString() : e.RawType);
            badTypeCounts[key] = badTypeCounts.GetValueOrDefault(key) + 1;
        }

        foreach (var e in entities)
        {
            var layer = e.Layer.Trim();
            if (IsObsoleteLayer(layer))
            {
                obsoleteCounts[layer] = obsoleteCounts.GetValueOrDefault(layer) + 1;
                continue;
            }
            if (!IsRoutingRelevantLayer(layer)) continue;

            if (e.Type == DxfEntityType.Other && e.RawType.Equals("ACAD_PROXY_ENTITY", StringComparison.OrdinalIgnoreCase))
            {
                proxyCounts[layer] = proxyCounts.GetValueOrDefault(layer) + 1;
                continue;
            }

            if (layer.Equals(LayerRoom, StringComparison.Ordinal))
            {
                if (TryGetPoly(e, layer, out var poly)) scenario.Rooms.Add(poly);
            }
            else if (layer.Equals(LayerWall, StringComparison.Ordinal))
            {
                if (TryGetPoly(e, layer, out var poly)) AddWall(scenario, poly, layer, WallKind.Ordinary);
            }
            else if (layer.Equals(LayerShear, StringComparison.Ordinal))
            {
                if (TryGetPoly(e, layer, out var poly)) AddWall(scenario, poly, layer, WallKind.Shear);
            }
            else if (layer.Equals(LayerShaft, StringComparison.Ordinal))
            {
                if (TryGetPoly(e, layer, out var poly)) scenario.Shafts.Add(poly);
            }
            else if (layer.StartsWith(LayerFixturePrefix, StringComparison.Ordinal))
            {
                if (TryGetPoly(e, layer, out var poly))
                {
                    var type = layer.Substring(LayerFixturePrefix.Length);
                    scenario.Fixtures.Add(new Fixture { Type = type, Outline = poly });
                    if (!AllowedFixtureTypes.Contains(type))
                        unknownFixtureCounts[type] = unknownFixtureCounts.GetValueOrDefault(type) + 1;
                }
            }
            else if (layer.Equals(LayerEquipSewage, StringComparison.Ordinal) || layer.Equals(LayerEquipFloorDrain, StringComparison.Ordinal))
            {
                var kind = layer.Equals(LayerEquipFloorDrain, StringComparison.Ordinal) ? DrainKind.FloorDrain : DrainKind.Sewage;
                var radius = kind == DrainKind.FloorDrain ? FloorDrainSymbolRadius : SewageSymbolRadius;
                if (e.Type == DxfEntityType.Insert)
                {
                    AddDrain(scenario, e.P1, kind, radius);
                }
                else if (e.Type == DxfEntityType.Circle)
                {
                    AddDrain(scenario, e.P1, kind, e.Radius > 1 ? e.Radius : radius);
                }
                else if (e.Type == DxfEntityType.LwPolyline)
                {
                    misplacedPolyCounts[layer] = misplacedPolyCounts.GetValueOrDefault(layer) + 1;
                }
                else
                {
                    AddBadType(layer, e);
                }
            }
            else if (layer.Equals(LayerStack, StringComparison.Ordinal))
            {
                if (e.Type == DxfEntityType.Circle)
                {
                    if (!scenario.HasStack)
                    {
                        scenario.StackCenter = e.P1;
                        scenario.StackRadius = e.Radius > 1 ? e.Radius : 25;
                        scenario.HasStack = true;
                    }
                    else
                    {
                        scenario.Notes.Add("WARN: 发现多个立管圆，仅使用第一个（按单立管处理）");
                    }
                }
                else AddBadType(layer, e);
            }
            else if (layer.Equals(LayerVentStack, StringComparison.Ordinal))
            {
                if (e.Type == DxfEntityType.Circle)
                    scenario.VentStacks.Add(new ObstacleCircle { Center = e.P1, Radius = e.Radius > 1 ? e.Radius : 25 });
                else AddBadType(layer, e);
            }
            else if (layer.Equals(LayerPipe, StringComparison.Ordinal))
            {
                if (e.Type == DxfEntityType.Line)
                    scenario.RefPipes.Add(new RefSegment { A = e.P1, B = e.P2 });
                else AddBadType(layer, e);
            }
        }
        foreach (var (layer, count) in obsoleteCounts)
            scenario.Notes.Add($"WARN: 图层 {layer} 属于已废止/与寻路无关的元素，共 {count} 个，请删除（约定仅保留房间/墙/剪力墙/管井/洁具/排水点/立管/通气立管/参考管线）");
        foreach (var (layer, count) in proxyCounts)
            scenario.Notes.Add($"WARN: 图层 {layer} 存在 {count} 个无法解析的 ACAD_PROXY_ENTITY，场景/参考解可能缺失，请在 CAD 中分解或重画为普通图元");
        foreach (var (layer, count) in misplacedPolyCounts)
            scenario.Notes.Add($"WARN: 图层 {layer} 出现 {count} 个多段线（疑似误放到排水点图层的洁具轮廓），已忽略；请移至 P-FIXTURE-* 图层");
        foreach (var (layer, count) in openPolyCounts)
            scenario.Notes.Add($"WARN: 图层 {layer} 有 {count} 个未闭合多段线（约定要求闭合多段线）");
        foreach (var (layer, count) in badVertexCounts)
            scenario.Notes.Add($"WARN: 图层 {layer} 有 {count} 个多段线顶点不足 3 个，已忽略");
        foreach (var (key, count) in badTypeCounts)
            scenario.Notes.Add($"WARN: 图层 {key.Layer} 存在 {count} 个非约定图元类型 {key.RawType}，已忽略");
    }

    private static void AddWall(Scenario s, Polygon poly, string layer, WallKind kind)
    {
        s.Walls.Add(new WallRegion
        {
            Polygon = poly,
            Kind = kind,
            Thickness = poly.NominalThickness(),
            Layer = layer,
        });
    }

    private static void AddDrain(Scenario s, PointD pos, DrainKind kind, double radius)
    {
        s.Drains.Add(new DrainPoint
        {
            Index = s.Drains.Count,
            Position = pos,
            Kind = kind,
            SymbolRadius = radius,
        });
    }

    private static Polygon MakePolygon(List<PointD> verts)
    {
        var cleaned = new List<PointD>();
        foreach (var v in verts)
        {
            if (cleaned.Count == 0 || PointD.Dist(cleaned[^1], v) > 1e-6) cleaned.Add(v);
        }
        if (cleaned.Count > 1 && PointD.Dist(cleaned[0], cleaned[^1]) <= 1e-6) cleaned.RemoveAt(cleaned.Count - 1);
        return new Polygon(cleaned);
    }

    public static void FinalizeScenario(Scenario s)
    {
        s.ForbiddenShearZones.Clear();
        foreach (var w in s.Walls) w.IsShaftWall = false;
        foreach (var d in s.Drains) d.FixtureIndex = -1;
        if (s.Rooms.Count == 0) s.Notes.Add("WARN: 缺少 A-ROOM 房间边界");
        if (!s.HasStack) s.Notes.Add("WARN: 缺少 VPIPE-污水 立管圆");

        // 排水点归属：地漏类型固定为"地漏"；污水点找包含它的洁具
        foreach (var d in s.Drains)
        {
            if (d.Kind == DrainKind.FloorDrain)
            {
                d.FixtureType = "地漏";
                for (int i = 0; i < s.Fixtures.Count; i++)
                {
                    if (s.Fixtures[i].Outline.Locate(d.Position, 0.05) != PointLocation.Outside)
                    {
                        d.FixtureIndex = i;
                        break;
                    }
                }
                continue;
            }

            int found = -1;
            for (int i = 0; i < s.Fixtures.Count; i++)
            {
                if (s.Fixtures[i].Outline.Locate(d.Position, 0.05) != PointLocation.Outside)
                {
                    found = i;
                    break;
                }
            }
            if (found >= 0)
            {
                d.FixtureIndex = found;
                d.FixtureType = s.Fixtures[found].Type;
            }
            else
            {
                d.FixtureType = "污水";
                s.Notes.Add($"WARN: 排水点 #{d.Index} ({d.Position}) 未落入任何 P-FIXTURE 洁具矩形内，类型按“污水”处理（管径按非马桶规则）");
            }
        }

        s.ForbiddenShearZones.AddRange(ShearForbiddenZones.Build(s.Walls.Where(w => w.Kind == WallKind.Shear).ToList()));

        // 管井隔墙识别：普通墙中厚度 ≤100mm 且与某个 A-SHAFT 区域贴边相连的薄墙
        foreach (var w in s.Walls.Where(w => w.Kind == WallKind.Ordinary && w.Thickness <= 100.0 + 1e-6))
        {
            if (s.Shafts.Any(sh => TouchesAlongEdge(w.Polygon.Bounds, sh.Bounds)))
                w.IsShaftWall = true;
        }

        s.Notes.Add($"INFO: 洁具 {s.Fixtures.Count} 个，排水点 {s.Drains.Count} 个（污水 {s.Drains.Count(d => d.Kind == DrainKind.Sewage)}，地漏 {s.Drains.Count(d => d.Kind == DrainKind.FloorDrain)}），立管 {(s.HasStack ? 1 : 0)} 个");
    }

    private static bool TouchesAlongEdge(Bounds a, Bounds b, double eps = 1e-3)
    {
        double ox = Math.Min(a.MaxX, b.MaxX) - Math.Max(a.MinX, b.MinX);
        double oy = Math.Min(a.MaxY, b.MaxY) - Math.Max(a.MinY, b.MinY);
        if (ox < -eps || oy < -eps) return false;
        return Math.Max(ox, oy) > 1.0;
    }
}
