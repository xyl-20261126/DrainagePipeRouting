using DrainageDesign.Core.Cost;
using DrainageDesign.Core.Dxf;
using DrainageDesign.Core.Geometry;
using DrainageDesign.Core.Model;
using DrainageDesign.Core.Parsing;
using DrainageDesign.Core.Rules;
using DrainageDesign.Core.Solver;

namespace DrainageDesign.Tests;

public class GeometryAndAnalyzerTests
{
    private static Polygon Rect(double x0, double y0, double x1, double y1) => Polygon.Rectangle(x0, y0, x1, y1);

    private static Scenario RoomWithWalls(params (WallKind Kind, Polygon Poly)[] walls)
    {
        var s = new Scenario();
        s.Rooms.Add(Rect(-1000, -1000, 5000, 5000));
        foreach (var (kind, poly) in walls)
        {
            s.Walls.Add(new WallRegion { Kind = kind, Polygon = poly, Thickness = poly.NominalThickness(), Layer = "TEST" });
        }
        s.ForbiddenShearZones.AddRange(ShearForbiddenZones.Build(s.Walls.Where(w => w.Kind == WallKind.Shear).ToList()));
        return s;
    }

    [Fact]
    public void Polygon_Locate_And_ClipInside()
    {
        var rect = Rect(0, 100, 200, 300);
        Assert.Equal(PointLocation.Inside, rect.Locate(new PointD(100, 200), 1e-6));
        Assert.Equal(PointLocation.Boundary, rect.Locate(new PointD(0, 200), 1e-6));
        Assert.Equal(PointLocation.Outside, rect.Locate(new PointD(250, 200), 1e-6));
        Assert.True(rect.ContainsStrict(new PointD(100, 200)));
        Assert.False(rect.ContainsStrict(new PointD(0, 200)));

        var ivs = Geom.ClipInsideIntervals(rect, new PointD(-100, 200), new PointD(300, 200));
        Assert.Single(ivs);
        Assert.Equal(0.25, ivs[0].T0, 6);
        Assert.Equal(0.75, ivs[0].T1, 6);

        Assert.Equal(200, rect.NominalThickness(), 6);
    }

    [Fact]
    public void Analyzer_OrdinaryWall_CrossingPriceByThickness_And45NoExtra()
    {
        var wall = Rect(100, 0, 200, 1000); // 厚 100
        var s = RoomWithWalls((WallKind.Ordinary, wall));
        var p = new CostParameters { KWall = 2.0 };

        var horiz = SegmentAnalyzer.Analyze(s, p, new PointD(0, 500), new PointD(300, 500));
        Assert.True(horiz.Valid);
        Assert.Single(horiz.Crossings);
        Assert.Equal(2.0 * 0.1, horiz.CrossingCost, 6);

        // 45° 斜穿同一堵墙：禁止非垂直穿越墙体
        var diag = SegmentAnalyzer.Analyze(s, p, new PointD(0, 350), new PointD(300, 650));
        Assert.False(diag.Valid);
        Assert.Contains("非垂直", diag.InvalidReason);
    }

    [Fact]
    public void Analyzer_ShaftWall_UsesKShaftPrice_AndMustBePerpendicular()
    {
        var wall = Rect(100, 0, 200, 1000);
        var s = RoomWithWalls((WallKind.Ordinary, wall));
        s.Walls[0].IsShaftWall = true;
        var p = new CostParameters { KWall = 2.0, KShaft = 0.5 };

        var horiz = SegmentAnalyzer.Analyze(s, p, new PointD(0, 500), new PointD(300, 500));
        Assert.True(horiz.Valid);
        Assert.Equal(0.5 * 0.1, horiz.CrossingCost, 6);
        Assert.True(horiz.Crossings[0].IsShaftWall);

        var diag = SegmentAnalyzer.Analyze(s, p, new PointD(0, 350), new PointD(300, 650));
        Assert.False(diag.Valid);
    }

    [Fact]
    public void Analyzer_ForbidsLongChordInsideWall_ButAllowsAlongFace()
    {
        var wall = Rect(100, 0, 200, 1000);
        var s = RoomWithWalls((WallKind.Ordinary, wall));
        var p = new CostParameters();

        // 沿长边穿过墙体内部（端点都在墙外）：禁止沿墙内走
        var along = SegmentAnalyzer.Analyze(s, p, new PointD(150, -10), new PointD(150, 1010));
        Assert.False(along.Valid);

        // 贴墙外表面走：距墙 0 <100mm，新规则下非法（应保持至少 100mm 净距）
        var face = SegmentAnalyzer.Analyze(s, p, new PointD(100, -100), new PointD(100, 1100));
        Assert.False(face.Valid);
        Assert.Contains("100mm", face.InvalidReason);
    }

    [Fact]
    public void Analyzer_ShearWall_EndAndCornerForbidden_MiddleAllowed()
    {
        var shearV = Rect(0, 0, 200, 3000);
        var shearH = Rect(200, 2800, 700, 3000); // 与竖墙组成 L 形拐弯
        var s = RoomWithWalls((WallKind.Shear, shearV), (WallKind.Shear, shearH));
        var p = new CostParameters { KShear = 10.0 };

        // 中间段可穿，按 次×墙厚 计价：10 * 0.2
        var mid = SegmentAnalyzer.Analyze(s, p, new PointD(-200, 1500), new PointD(400, 1500));
        Assert.True(mid.Valid);
        Assert.Equal(10.0 * 0.2, mid.CrossingCost, 6);

        // 端部 200mm 内禁穿
        var end = SegmentAnalyzer.Analyze(s, p, new PointD(-200, 100), new PointD(400, 100));
        Assert.False(end.Valid);
        Assert.Contains("剪力墙端部", end.InvalidReason);

        // L 形拐弯沿两肢 200mm 内禁穿（竖墙拐弯以下 200mm 内）
        var corner = SegmentAnalyzer.Analyze(s, p, new PointD(-200, 2750), new PointD(400, 2750));
        Assert.False(corner.Valid);
    }

    [Fact]
    public void Analyzer_ShearEndZoneIsHard_ButPassingOutsideWallNearCornerAllowed()
    {
        var shearV = Rect(0, 0, 200, 3000);
        var shearH = Rect(200, 2800, 700, 3000);
        var s = RoomWithWalls((WallKind.Shear, shearV), (WallKind.Shear, shearH));
        var p = new CostParameters();
        // 从剪力墙禁穿区外侧经过（不穿墙）：应合法
        var seg = SegmentAnalyzer.Analyze(s, p, new PointD(350, 1500), new PointD(350, 2500));
        Assert.True(seg.Valid);
        Assert.Empty(seg.Crossings);
    }

    [Fact]
    public void Analyzer_SegmentLeavingRoom_Invalid()
    {
        var s = new Scenario();
        s.Rooms.Add(Rect(0, 0, 1000, 1000));
        var ana = SegmentAnalyzer.Analyze(s, new CostParameters(), new PointD(100, 500), new PointD(1200, 500));
        Assert.False(ana.Valid);
        Assert.Contains("A-ROOM", ana.InvalidReason);
    }

    [Fact]
    public void DiameterRules_Cases()
    {
        Assert.Equal(PipeDiameter.DN100, DiameterRules.ForServed(new[] { "大便器" }));
        Assert.Equal(PipeDiameter.DN50, DiameterRules.ForServed(new[] { "台盆" }));
        Assert.Equal(PipeDiameter.DN75, DiameterRules.ForServed(new[] { "台盆", "地漏" }));
        Assert.Equal(PipeDiameter.DN100, DiameterRules.ForServed(new[] { "台盆", "地漏", "浴缸" }));
        Assert.Equal(PipeDiameter.DN100, DiameterRules.ForServed(new[] { "台盆", "大便器" }));
        Assert.Equal(PipeDiameter.DN100, DiameterRules.ForServed(new[] { "台盆", "地漏", "浴缸", "地漏" }));
    }

    [Fact]
    public void InstallationLength_RequiredIsDouble()
    {
        Assert.Equal(120, InstallationLengthRules.RequiredStraightMm(PipeDiameter.DN50));
        Assert.Equal(150, InstallationLengthRules.RequiredStraightMm(PipeDiameter.DN75));
        Assert.Equal(180, InstallationLengthRules.RequiredStraightMm(PipeDiameter.DN100));
    }

    [Fact]
    public void DxfParser_ParsesCoreEntities()
    {
        var path = Path.Combine(Path.GetTempPath(), "dd_test_" + Guid.NewGuid().ToString("N") + ".dxf");
        var dxf = string.Join("\n", new[]
        {
            "0","SECTION","2","ENTITIES",
            "0","LWPOLYLINE","8","A-ROOM","70","1","10","0","20","0","10","1000","20","0","10","1000","20","1000","10","0","20","1000",
            "0","LINE","8","PIPE-污水","10","10","20","20","11","30","21","40",
            "0","CIRCLE","8","VPIPE-污水","10","500","20","500","40","25",
            "0","INSERT","8","EQUIP_地漏","10","300","20","400","2","BLK1",
            "0","ENDSEC","0","EOF",
        });
        File.WriteAllText(path, dxf);
        try
        {
            var ents = DxfParser.ParseEntities(path);
            Assert.Equal(4, ents.Count);
            Assert.Equal(DxfEntityType.LwPolyline, ents[0].Type);
            Assert.True(ents[0].Closed);
            Assert.Equal(4, ents[0].Vertices.Count);
            Assert.Equal("PIPE-污水", ents[1].Layer);
            Assert.Equal(new PointD(30, 40), ents[1].P2);
            Assert.Equal(25, ents[2].Radius);
            Assert.Equal("EQUIP_地漏", ents[3].Layer);
            Assert.Equal(new PointD(300, 400), ents[3].P1);
        }
        finally { File.Delete(path); }
    }
}

public class SolverTests
{
    private static Scenario MakeRoomScenario()
    {
        var s = new Scenario { Name = "synthetic", HasStack = true, StackCenter = new PointD(1500, 1800), StackRadius = 25 };
        s.Rooms.Add(Polygon.Rectangle(0, 0, 3000, 2000));
        s.Drains.Add(new DrainPoint { Index = 0, Position = new PointD(500, 500), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "台盆" });
        s.Drains.Add(new DrainPoint { Index = 1, Position = new PointD(2500, 500), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "大便器" });
        s.Drains.Add(new DrainPoint { Index = 2, Position = new PointD(1500, 500), Kind = DrainKind.FloorDrain, SymbolRadius = 47, FixtureType = "地漏" });
        return s;
    }

    [Fact]
    public void Solver_SmallRoom_ProducesFeasibleTree()
    {
        var s = MakeRoomScenario();
        var p = new CostParameters();
        var graph = RoutingGraphBuilder.Build(s, p);
        var outcome = RouterPipeline.Solve(s, graph, p);
        Assert.True(outcome.Solution.Success, outcome.Solution.Error);
        var eval = outcome.Evaluation!;
        Assert.True(eval.IsFeasible, string.Join("; ", eval.Violations));
        Assert.Equal(3, eval.ConnectedDrainCount);
        Assert.True(eval.LengthMm > 0);
        Assert.All(outcome.Solution.Network.Edges, e => Assert.NotNull(e.Diameter));
    }

    [Fact]
    public void Graph_Contract_RemovesTurningAtNode_ButKeepsStraightPass()
    {
        var s = MakeRoomScenario();
        var p = new CostParameters();
        var graph = RoutingGraphBuilder.Build(s, p);
        // 找一个直线中间节点：x 固定、y 方向有上下邻居
        int target = -1, hUp = -1;
        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            for (int h = 0; h < 8; h++)
            {
                if (graph.NeighborEdge[i][h] < 0) continue;
                if (graph.NeighborEdge[i][(h + 4) % 8] < 0) continue;
                var pos = graph.Nodes[i];
                if (pos.X > 100 && pos.X < 2900 && pos.Y > 100 && pos.Y < 1900)
                { target = i; hUp = h; break; }
            }
            if (target >= 0) break;
        }
        Assert.True(target >= 0);
        var contracted = graph.Contract(new HashSet<int> { target });
        Assert.All(contracted.NeighborEdge[target], e => Assert.Equal(-1, e));
        // 原来上下两个邻居应被一条长边直接连通
        int e0 = graph.NeighborEdge[target][hUp];
        int up = graph.OtherNode(e0, target);
        int e1 = graph.NeighborEdge[target][(hUp + 4) % 8];
        int down = graph.OtherNode(e1, target);
        Assert.True(contracted.NeighborEdge[up][(hUp + 4) % 8] >= 0);
        int newEdge = contracted.NeighborEdge[up][(hUp + 4) % 8];
        Assert.Equal(down, contracted.OtherNode(newEdge, up));
        Assert.Equal(graph.Edges[e0].LengthMm + graph.Edges[e1].LengthMm, contracted.Edges[newEdge].LengthMm, 4);
    }
}

public class NewConstraintTests
{
    [Fact]
    public void Analyzer_VentStack_IsForbiddenObstacle()
    {
        var s = new Scenario();
        s.Rooms.Add(Polygon.Rectangle(0, 0, 1000, 1000));
        s.VentStacks.Add(new ObstacleCircle { Center = new PointD(500, 500), Radius = 25 });
        var p = new CostParameters();

        var through = SegmentAnalyzer.Analyze(s, p, new PointD(300, 500), new PointD(700, 500));
        Assert.False(through.Valid);
        Assert.Contains("通气立管", through.InvalidReason);

        var passBy = SegmentAnalyzer.Analyze(s, p, new PointD(300, 530), new PointD(700, 530));
        Assert.True(passBy.Valid);
    }

    [Fact]
    public void Evaluator_ForbidsTurningAtDrainPoint()
    {
        var s = new Scenario { HasStack = true, StackCenter = new PointD(500, 500) };
        s.Rooms.Add(Polygon.Rectangle(-500, -500, 2000, 2000));
        s.Drains.Add(new DrainPoint { Index = 0, Position = new PointD(0, 0), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "台盆" });
        s.Drains.Add(new DrainPoint { Index = 1, Position = new PointD(500, 0), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "台盆" });

        var net = new RouteNetwork();
        int n0 = net.AddNode(new PointD(0, 0));
        int n1 = net.AddNode(new PointD(500, 0));
        int st = net.AddNode(new PointD(500, 500));
        net.AddEdge(n0, n1);
        net.AddEdge(n1, st);
        net.StackNodeIndex = st;
        net.DrainToNode[0] = n0;
        net.DrainToNode[1] = n1;
        net.DrainNodeIndices.Add(n0);
        net.DrainNodeIndices.Add(n1);

        var eval = CostEvaluator.Evaluate(s, net, new CostParameters());
        Assert.Contains(eval.Violations, v => v.Contains("排水点") && v.Contains("禁止转弯"));
    }

    [Fact]
    public void Evaluator_AllowsStraightInlineDrain()
    {
        var s = new Scenario { HasStack = true, StackCenter = new PointD(1000, 0) };
        s.Rooms.Add(Polygon.Rectangle(-500, -500, 2000, 2000));
        s.Drains.Add(new DrainPoint { Index = 0, Position = new PointD(0, 0), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "台盆" });
        s.Drains.Add(new DrainPoint { Index = 1, Position = new PointD(500, 0), Kind = DrainKind.FloorDrain, SymbolRadius = 47, FixtureType = "地漏" });

        var net = new RouteNetwork();
        int n0 = net.AddNode(new PointD(0, 0));
        int n1 = net.AddNode(new PointD(500, 0));
        int st = net.AddNode(new PointD(1000, 0));
        net.AddEdge(n0, n1);
        net.AddEdge(n1, st);
        net.StackNodeIndex = st;
        net.DrainToNode[0] = n0;
        net.DrainToNode[1] = n1;
        net.DrainNodeIndices.Add(n0);
        net.DrainNodeIndices.Add(n1);

        var eval = CostEvaluator.Evaluate(s, net, new CostParameters());
        Assert.DoesNotContain(eval.Violations, v => v.Contains("排水点"));
    }
}

public class WallClearanceAndDrainExemptionTests
{
    [Fact]
    public void Analyzer_ParallelPipeMustKeep100mmFromWall()
    {
        var s = new Scenario();
        s.Rooms.Add(Polygon.Rectangle(0, -500, 3000, 2000));
        var wall = Polygon.Rectangle(1000, 0, 2000, 100);
        s.Walls.Add(new WallRegion { Polygon = wall, Kind = WallKind.Ordinary, Thickness = 100, Layer = "A-WALL" });
        var p = new CostParameters { WallClearanceMm = 100, WallClearanceTolMm = 0.5 };

        // 距墙 50mm 平行走：非法
        var tooClose = SegmentAnalyzer.Analyze(s, p, new PointD(1000, 150), new PointD(2000, 150));
        Assert.False(tooClose.Valid);
        Assert.Contains("100mm", tooClose.InvalidReason);

        // 距墙 100mm 平行走：合法
        var ok = SegmentAnalyzer.Analyze(s, p, new PointD(1000, 200), new PointD(2000, 200));
        Assert.True(ok.Valid);

        // 垂直穿墙：不受平行净距限制
        var cross = SegmentAnalyzer.Analyze(s, p, new PointD(1500, -200), new PointD(1500, 300));
        Assert.True(cross.Valid);
    }

    [Fact]
    public void Evaluator_LeafDrainFirstSegmentExemptFromInstallLength()
    {
        var s = new Scenario { HasStack = true, StackCenter = new PointD(50, 500) };
        s.Rooms.Add(Polygon.Rectangle(-500, -500, 2000, 2000));
        s.Drains.Add(new DrainPoint { Index = 0, Position = new PointD(0, 0), Kind = DrainKind.FloorDrain, SymbolRadius = 47, FixtureType = "地漏" });

        var net = new RouteNetwork();
        int d = net.AddNode(new PointD(0, 0));
        int elbow = net.AddNode(new PointD(50, 0));
        int st = net.AddNode(new PointD(50, 500));
        net.AddEdge(d, elbow);   // 首段仅 50mm < DN50 要求的 120mm，但分支起始排水点豁免
        net.AddEdge(elbow, st);  // 500mm ≥ 120mm
        net.StackNodeIndex = st;
        net.DrainToNode[0] = d;
        net.DrainNodeIndices.Add(d);

        var eval = CostEvaluator.Evaluate(s, net, new CostParameters());
        Assert.DoesNotContain(eval.Violations, v => v.Contains("安装长度"));
    }

    [Fact]
    public void Evaluator_InlineDrainStillEnforcesInstallLength()
    {
        var s = new Scenario { HasStack = true, StackCenter = new PointD(50, 500) };
        s.Rooms.Add(Polygon.Rectangle(-500, -500, 2000, 2000));
        s.Drains.Add(new DrainPoint { Index = 0, Position = new PointD(0, 0), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "台盆" });
        s.Drains.Add(new DrainPoint { Index = 1, Position = new PointD(50, 0), Kind = DrainKind.FloorDrain, SymbolRadius = 47, FixtureType = "地漏" });

        var net = new RouteNetwork();
        int d0 = net.AddNode(new PointD(0, 0));
        int d1 = net.AddNode(new PointD(50, 0)); // 线上地漏（直通）
        int st = net.AddNode(new PointD(50, 500));
        net.AddEdge(d0, d1);
        net.AddEdge(d1, st);
        net.StackNodeIndex = st;
        net.DrainToNode[0] = d0;
        net.DrainToNode[1] = d1;
        net.DrainNodeIndices.Add(d0);
        net.DrainNodeIndices.Add(d1);

        var eval = CostEvaluator.Evaluate(s, net, new CostParameters());
        // 线上地漏不是分支起始叶子，d1→stack 500 合格；d0 是叶子豁免；不应有安装长度违规
        Assert.DoesNotContain(eval.Violations, v => v.Contains("安装长度"));
    }
}

public class TraceTests
{
    [Fact]
    public void Pipeline_RecordTrace_EmitsMaskAndRepairSnapshots()
    {
        var s = new Scenario { Name = "trace", HasStack = true, StackCenter = new PointD(1500, 1800), StackRadius = 25 };
        s.Rooms.Add(Polygon.Rectangle(0, 0, 3000, 2000));
        s.Drains.Add(new DrainPoint { Index = 0, Position = new PointD(500, 500), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "台盆" });
        s.Drains.Add(new DrainPoint { Index = 1, Position = new PointD(2500, 500), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "大便器" });
        s.Drains.Add(new DrainPoint { Index = 2, Position = new PointD(1500, 500), Kind = DrainKind.FloorDrain, SymbolRadius = 47, FixtureType = "地漏" });
        var p = new CostParameters();
        var graph = RoutingGraphBuilder.Build(s, p);
        var outcome = RouterPipeline.Solve(s, graph, p, 80, null, 6, recordTrace: true);
        Assert.True(outcome.Solution.Success);
        Assert.NotEmpty(outcome.DpMaskTraces);
        Assert.Contains(outcome.DpMaskTraces, t => t.Mask == 7 && t.Network.Edges.Count > 0 && t.CostField.Length == graph.Nodes.Count);
        Assert.NotEmpty(outcome.RepairTraces);
        Assert.Contains(outcome.RepairTraces, t => t.IsFinal);
        Assert.NotNull(outcome.BaseGraph);
    }
}

public class JsonSerializationTests
{
    [Fact]
    public void SaveLoad_RoundTripsScenarioAndReference()
    {
        var s = new Scenario { Name = "json样例", HasStack = true, StackCenter = new PointD(1500, 1800), StackRadius = 25 };
        s.Rooms.Add(Polygon.Rectangle(0, 0, 3000, 2000));
        s.Walls.Add(new WallRegion { Polygon = Polygon.Rectangle(0, 1900, 3000, 2000), Kind = WallKind.Ordinary, Thickness = 100, Layer = "A-WALL" });
        s.Shafts.Add(Polygon.Rectangle(1400, 1600, 1600, 1800));
        s.Fixtures.Add(new Fixture { Type = "台盆", Outline = Polygon.Rectangle(400, 400, 900, 800) });
        s.Drains.Add(new DrainPoint { Index = 0, Position = new PointD(650, 600), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "台盆" });
        s.Drains.Add(new DrainPoint { Index = 1, Position = new PointD(1800, 600), Kind = DrainKind.FloorDrain, SymbolRadius = 47, FixtureType = "地漏" });
        s.VentStacks.Add(new ObstacleCircle { Center = new PointD(2200, 1200), Radius = 25 });
        var p = new CostParameters();

        var path = Path.Combine(Path.GetTempPath(), "dd_json_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var refSegs = new[]
            {
                new RefSegment { A = new PointD(650, 600), B = new PointD(650, 1800) },
                new RefSegment { A = new PointD(650, 1800), B = new PointD(1500, 1800) },
                new RefSegment { A = new PointD(1800, 600), B = new PointD(1800, 1800) },
                new RefSegment { A = new PointD(1800, 1800), B = new PointD(1500, 1800) },
            };
            DrainageDesign.Core.Serialization.ScenarioJsonSerializer.Save(path, s, refSegs, null, p);
            var loaded = DrainageDesign.Core.Serialization.ScenarioJsonSerializer.Load(path);
            Assert.Equal("json样例", loaded.Name);
            Assert.Single(loaded.Rooms);
            Assert.Equal(WallKind.Ordinary, loaded.Walls[0].Kind);
            Assert.Equal(100, loaded.Walls[0].Thickness, 6);
            Assert.Single(loaded.Shafts);
            Assert.Single(loaded.Fixtures);
            Assert.Equal(2, loaded.Drains.Count);
            Assert.Equal(DrainKind.FloorDrain, loaded.Drains[1].Kind);
            Assert.Equal("台盆", loaded.Drains[0].FixtureType);
            Assert.Equal("地漏", loaded.Drains[1].FixtureType);
            Assert.True(loaded.HasStack);
            Assert.Single(loaded.VentStacks);
            Assert.Equal(4, loaded.RefPipes.Count);

            var net = ReferenceNetworkBuilder.Build(loaded, out _);
            Assert.Equal(4, net.Edges.Count);
            Assert.True(net.StackNodeIndex >= 0);
            Assert.Equal(2, net.DrainToNode.Count);

            var clone = DrainageDesign.Core.Serialization.ScenarioJsonSerializer.CloneScenario(loaded);
            Assert.Equal(loaded.Drains.Count, clone.Drains.Count);
            Assert.Equal(loaded.Walls.Count, clone.Walls.Count);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}

public class ValidatorTests
{
    private static Scenario MakeValidScenario()
    {
        var s = new Scenario { Name = "valid", HasStack = true, StackCenter = new PointD(1500, 1800), StackRadius = 25 };
        s.Rooms.Add(Polygon.Rectangle(0, 0, 3000, 2000));
        s.Fixtures.Add(new Fixture { Type = "台盆", Outline = Polygon.Rectangle(400, 400, 900, 800) });
        s.Drains.Add(new DrainPoint { Index = 0, Position = new PointD(500, 500), Kind = DrainKind.Sewage, SymbolRadius = 12.5, FixtureType = "台盆" });
        s.RefPipes.Add(new RefSegment { A = new PointD(500, 500), B = new PointD(500, 1800) });
        s.RefPipes.Add(new RefSegment { A = new PointD(500, 1800), B = new PointD(1500, 1800) });
        DrainageDesign.Core.Parsing.ScenarioLoader.FinalizeScenario(s);
        return s;
    }

    [Fact]
    public void Validator_ValidScenario_HasNoIssues()
    {
        var s = MakeValidScenario();
        var r = DrainageDesign.Core.Validation.ScenarioValidator.Validate(s, new CostParameters());
        Assert.False(r.HasIssues, r.ToPlainText());
    }

    [Fact]
    public void Validator_MissingStructure_ReportsErrors()
    {
        var s = new Scenario { Name = "empty" };
        var r = DrainageDesign.Core.Validation.ScenarioValidator.Validate(s, new CostParameters());
        Assert.True(r.ErrorCount >= 3);
        Assert.Contains(r.Issues, i => i.Message.Contains("A-ROOM"));
        Assert.Contains(r.Issues, i => i.Message.Contains("VPIPE-污水"));
        Assert.Contains(r.Issues, i => i.Message.Contains("排水点"));
    }

    [Fact]
    public void Validator_ObsoleteLayer_IsReportedByParserAndValidator()
    {
        var ents = new[]
        {
            new DrainageDesign.Core.Dxf.DxfEntity
            {
                Type = DrainageDesign.Core.Dxf.DxfEntityType.LwPolyline,
                RawType = "LWPOLYLINE",
                Layer = "P-FIXTURE-淋浴",
                Closed = true,
                Vertices = { new PointD(0, 0), new PointD(200, 0), new PointD(200, 200), new PointD(0, 200) },
            },
            new DrainageDesign.Core.Dxf.DxfEntity
            {
                Type = DrainageDesign.Core.Dxf.DxfEntityType.LwPolyline,
                RawType = "LWPOLYLINE",
                Layer = "A-ROOM",
                Closed = false,
                Vertices = { new PointD(0, 0), new PointD(1000, 0), new PointD(1000, 1000) },
            },
        };
        var s = DrainageDesign.Core.Parsing.ScenarioLoader.LoadFromEntities(ents, "obs");
        var r = DrainageDesign.Core.Validation.ScenarioValidator.Validate(s, new CostParameters());
        Assert.Contains(r.Issues, i => i.Message.Contains("已废止"));
        Assert.Contains(r.Issues, i => i.Message.Contains("未闭合"));
    }
}

public class WallExitStraightTests
{
    private static EvaluationResult EvalWithTurnOffset(double offsetAfterWall)
    {
        var s = new Scenario { HasStack = true, StackCenter = new PointD(500, 450 + offsetAfterWall), StackRadius = 25 };
        s.Rooms.Add(Polygon.Rectangle(-500, -500, 2000, 2000));
        s.Walls.Add(new WallRegion { Polygon = Polygon.Rectangle(0, 0, 400, 100), Kind = WallKind.Ordinary, Thickness = 100, Layer = "A-WALL" });
        s.Drains.Add(new DrainPoint { Index = 0, Position = new PointD(150, -300), Kind = DrainKind.FloorDrain, SymbolRadius = 47, FixtureType = "地漏" });

        var net = new RouteNetwork();
        int d = net.AddNode(new PointD(150, -300));
        int elbow = net.AddNode(new PointD(150, 100 + offsetAfterWall));
        int st = net.AddNode(new PointD(500, 450 + offsetAfterWall));
        net.AddEdge(d, elbow);   // 竖直穿墙，出墙点 y=100，出墙后直行 offsetAfterWall 才转弯
        net.AddEdge(elbow, st);  // 45° 转向
        net.StackNodeIndex = st;
        net.DrainToNode[0] = d;
        net.DrainNodeIndices.Add(d);
        return CostEvaluator.Evaluate(s, net, new CostParameters { WallExitStraightMm = 50, WallExitTolMm = 0.5 });
    }

    [Fact]
    public void Evaluator_TurnWithin50mmAfterWallExit_IsViolation()
    {
        var eval = EvalWithTurnOffset(10);
        Assert.NotEmpty(eval.WallTurnViolations);
        Assert.Contains(eval.Violations, v => v.Contains("出墙后不足"));
        Assert.False(eval.IsFeasible);
    }

    [Fact]
    public void Evaluator_TurnAfter50mmOutsideWall_IsAllowed()
    {
        var eval = EvalWithTurnOffset(60);
        Assert.Empty(eval.WallTurnViolations);
        Assert.DoesNotContain(eval.Violations, v => v.Contains("出墙后不足"));
    }
}

public class HeuristicSolverTests
{
    [Fact]
    public void Pipeline_MoreThan7Drains_UsesHeuristicAndIsFeasible()
    {
        var s = new Scenario { Name = "many", HasStack = true, StackCenter = new PointD(2000, 2700), StackRadius = 25 };
        s.Rooms.Add(Polygon.Rectangle(0, 0, 4000, 3000));
        var pts = new[]
        {
            new PointD(500, 500), new PointD(1000, 500), new PointD(1500, 500), new PointD(2500, 500),
            new PointD(3000, 500), new PointD(500, 2000), new PointD(3500, 2000), new PointD(3500, 700),
        };
        for (int i = 0; i < pts.Length; i++)
        {
            s.Drains.Add(new DrainPoint
            {
                Index = i, Position = pts[i], Kind = DrainKind.FloorDrain, SymbolRadius = 47, FixtureType = "地漏",
            });
        }
        s.Notes.Clear();
        DrainageDesign.Core.Parsing.ScenarioLoader.FinalizeScenario(s);
        var p = new CostParameters();
        var graph = RoutingGraphBuilder.Build(s, p);
        var outcome = RouterPipeline.Solve(s, graph, p, 80, null, 6, recordTrace: true);
        Assert.True(outcome.Solution.Success, outcome.Solution.Error);
        Assert.Equal("Heuristic", outcome.Solution.Mode);
        Assert.NotNull(outcome.Evaluation);
        Assert.True(outcome.Evaluation!.IsFeasible, string.Join("; ", outcome.Evaluation.Violations));
        Assert.NotEmpty(outcome.DpMaskTraces);
        Assert.Equal(8, outcome.DpMaskTraces.Last().DrainIndices.Length);
        Assert.All(outcome.DpMaskTraces, t => Assert.Empty(t.CostField));
    }
}

public class StackBranchRuleTests
{
    private static EvaluationResult EvalBranches(params (double X, double Y)[] ends)
    {
        var s = new Scenario { HasStack = true, StackCenter = new PointD(0, 0), StackRadius = 25 };
        s.Rooms.Add(Polygon.Rectangle(-2000, -2000, 2000, 2000));
        var net = new RouteNetwork();
        int st = net.AddNode(new PointD(0, 0));
        net.StackNodeIndex = st;
        for (int i = 0; i < ends.Length; i++)
        {
            s.Drains.Add(new DrainPoint { Index = i, Position = new PointD(ends[i].X, ends[i].Y), Kind = DrainKind.FloorDrain, SymbolRadius = 47, FixtureType = "地漏" });
            int dn = net.AddNode(new PointD(ends[i].X, ends[i].Y));
            net.AddEdge(dn, st);
            net.DrainToNode[i] = dn;
            net.DrainNodeIndices.Add(dn);
        }
        return CostEvaluator.Evaluate(s, net, new CostParameters());
    }

    [Fact]
    public void Stack_TwoParallelOppositeBranches_Allowed()
    {
        var eval = EvalBranches((-400, 0), (400, 0));
        Assert.DoesNotContain(eval.Violations, v => v.Contains("立管"));
        Assert.True(eval.IsFeasible, string.Join("; ", eval.Violations));
    }

    [Fact]
    public void Stack_TwoNonParallelBranches_Violation()
    {
        var eval = EvalBranches((-400, 0), (0, 400));
        Assert.Contains(eval.Violations, v => v.Contains("立管处 2 个支管方向不平行"));
    }

    [Fact]
    public void Stack_ThreeBranches_Violation()
    {
        var eval = EvalBranches((-400, 0), (400, 0), (0, 400));
        Assert.Contains(eval.Violations, v => v.Contains("立管处支管数量为 3"));
    }
}
