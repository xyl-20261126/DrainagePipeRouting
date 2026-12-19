using DrainageDesign.Core.Cost;
using DrainageDesign.Core.Geometry;
using DrainageDesign.Core.Model;

namespace DrainageDesign.Core.Solver;

/// <summary>
/// 八方向候选图：过关键点（排水点、立管、房间/墙/剪力墙/门窗/禁穿区顶点）作 0°/45°/90°/135° 直线，
/// 取房间内、非墙内部的交点作为候选节点，沿直线相邻节点连边（穿越墙/门窗可带代价）。
/// </summary>
public static class RoutingGraphBuilder
{
    private sealed class LineData
    {
        public double Value;
        public List<int> Nodes = new();
    }

    public static RoutingGraph Build(Scenario scenario, CostParameters p, Action<string>? log = null)
    {
        if (scenario.Rooms.Count == 0) throw new InvalidOperationException("场景缺少房间");
        if (!scenario.HasStack) throw new InvalidOperationException("场景缺少立管");
        if (scenario.Drains.Count == 0) throw new InvalidOperationException("场景缺少排水点");

        var cps = new List<PointD>();
        foreach (var r in scenario.Rooms) cps.AddRange(r.Vertices);
        foreach (var w in scenario.Walls) cps.AddRange(w.Polygon.Vertices);
        foreach (var z in scenario.ForbiddenShearZones) cps.AddRange(z.Vertices);
        foreach (var d in scenario.Drains) cps.Add(d.Position);
        cps.Add(scenario.StackCenter);

        var xs = new List<double>();
        var ys = new List<double>();
        var c45 = new List<double>();
        var c135 = new List<double>();
        foreach (var pt in cps)
        {
            AddUnique(xs, pt.X);
            AddUnique(ys, pt.Y);
            AddUnique(c45, pt.Y - pt.X);
            AddUnique(c135, pt.Y + pt.X);
        }
        xs.Sort(); ys.Sort(); c45.Sort(); c135.Sort();

        var xLines = xs.Select(v => new LineData { Value = v }).ToList();
        var yLines = ys.Select(v => new LineData { Value = v }).ToList();
        var d45Lines = c45.Select(v => new LineData { Value = v }).ToList();
        var d135Lines = c135.Select(v => new LineData { Value = v }).ToList();

        var graph = new RoutingGraph();
        var grid = new Dictionary<(long, long), List<int>>();
        const double cell = 1.0;
        const double dedupTol = 1.0;

        int AddNode(PointD pt)
        {
            long cx = (long)Math.Floor(pt.X / cell), cy = (long)Math.Floor(pt.Y / cell);
            for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
            {
                if (!grid.TryGetValue((cx + dx, cy + dy), out var list)) continue;
                foreach (int id in list)
                    if (PointD.Dist(graph.Nodes[id], pt) <= dedupTol) return id;
            }
            int nid = graph.Nodes.Count;
            graph.Nodes.Add(pt);
            if (!grid.TryGetValue((cx, cy), out var l)) grid[(cx, cy)] = l = new List<int>();
            l.Add(nid);
            return nid;
        }

        bool IsCandidatePoint(PointD pt)
        {
            bool inRoom = false;
            foreach (var r in scenario.Rooms)
            {
                if (r.Locate(pt, 1e-4) != PointLocation.Outside) { inRoom = true; break; }
            }
            if (!inRoom) return false;
            foreach (var vent in scenario.VentStacks)
                if (PointD.Dist(pt, vent.Center) < vent.Radius - 1e-6) return false;
            return !scenario.PointStrictlyInsideAnyWall(pt, 1e-4);
        }

        void AddToLine(LineData line, int nodeId)
        {
            if (!line.Nodes.Contains(nodeId)) line.Nodes.Add(nodeId);
        }

        static LineData FindLine(List<LineData> lines, double v)
        {
            foreach (var l in lines)
                if (Math.Abs(l.Value - v) <= 2e-4) return l;
            return lines.OrderBy(l => Math.Abs(l.Value - v)).First();
        }

        // 关键点（排水点、立管、多边形顶点等）先作为精确节点加入，避免被 1mm 去重挪位
        foreach (var pt in cps)
        {
            if (!IsCandidatePoint(pt)) continue;
            int id = AddNode(pt);
            AddToLine(FindLine(xLines, pt.X), id);
            AddToLine(FindLine(yLines, pt.Y), id);
            AddToLine(FindLine(d45Lines, pt.Y - pt.X), id);
            AddToLine(FindLine(d135Lines, pt.Y + pt.X), id);
        }

        // 六组交点
        for (int i = 0; i < xs.Count; i++)
            for (int j = 0; j < ys.Count; j++)
                TryAdd(new PointD(xs[i], ys[j]), xLines[i], yLines[j]);

        for (int i = 0; i < ys.Count; i++)
            for (int j = 0; j < d45Lines.Count; j++)
                TryAdd(new PointD(ys[i] - c45[j], ys[i]), yLines[i], d45Lines[j]);

        for (int i = 0; i < ys.Count; i++)
            for (int j = 0; j < d135Lines.Count; j++)
                TryAdd(new PointD(c135[j] - ys[i], ys[i]), yLines[i], d135Lines[j]);

        for (int i = 0; i < xs.Count; i++)
            for (int j = 0; j < d45Lines.Count; j++)
                TryAdd(new PointD(xs[i], xs[i] + c45[j]), xLines[i], d45Lines[j]);

        for (int i = 0; i < xs.Count; i++)
            for (int j = 0; j < d135Lines.Count; j++)
                TryAdd(new PointD(xs[i], c135[j] - xs[i]), xLines[i], d135Lines[j]);

        for (int i = 0; i < d45Lines.Count; i++)
            for (int j = 0; j < d135Lines.Count; j++)
            {
                double x = (c135[j] - c45[i]) / 2.0;
                double y = (c135[j] + c45[i]) / 2.0;
                TryAdd(new PointD(x, y), d45Lines[i], d135Lines[j]);
            }

        void TryAdd(PointD pt, LineData l1, LineData l2)
        {
            if (!IsCandidatePoint(pt)) return;
            int id = AddNode(pt);
            AddToLine(l1, id);
            AddToLine(l2, id);
        }

        var hugCalc = new HugCalculator(scenario);
        log?.Invoke($"候选图：关键点 {cps.Count}，线族 X={xs.Count} Y={ys.Count} D45={c45.Count} D135={c135.Count}，候选节点 {graph.Nodes.Count}");

        // 沿每条线排序、相邻连边
        var neighbor = new int[graph.Nodes.Count][];
        for (int i = 0; i < neighbor.Length; i++)
        {
            neighbor[i] = new[] { -1, -1, -1, -1, -1, -1, -1, -1 };
        }

        void ConnectLine(LineData line, Func<PointD, double> key)
        {
            var ids = line.Nodes.Distinct().ToList();
            if (ids.Count < 2) return;
            ids.Sort((a, b) => key(graph.Nodes[a]).CompareTo(key(graph.Nodes[b])));
            for (int i = 0; i + 1 < ids.Count; i++)
            {
                int a = ids[i], b = ids[i + 1];
                var pa = graph.Nodes[a];
                var pb = graph.Nodes[b];
                double len = PointD.Dist(pa, pb);
                if (len < 1e-3) continue;
                var ana = SegmentAnalyzer.Analyze(scenario, p, pa, pb);
                if (!ana.Valid) continue;
                int h = HeadingUtil.HeadingOf(pb - pa, p.AngleToleranceDeg);
                if (h < 0) continue;
                if (neighbor[a][h] != -1 || neighbor[b][(h + 4) % 8] != -1) continue;
                double baseCost = p.Cp * (len / 1000.0) + ana.CrossingCost + hugCalc.Cost(pa, pb, p);
                var e = new GraphEdge
                {
                    Id = graph.Edges.Count,
                    NodeA = a,
                    NodeB = b,
                    HeadingAB = h,
                    LengthMm = len,
                    BaseCost = baseCost,
                    Crossings = ana.Crossings,
                };
                graph.Edges.Add(e);
                neighbor[a][h] = e.Id;
                neighbor[b][(h + 4) % 8] = e.Id;
            }
        }

        foreach (var l in xLines) ConnectLine(l, pt => pt.Y);
        foreach (var l in yLines) ConnectLine(l, pt => pt.X);
        foreach (var l in d45Lines) ConnectLine(l, pt => pt.X);
        foreach (var l in d135Lines) ConnectLine(l, pt => pt.X);

        graph.NeighborEdge = neighbor;

        int FindNode(PointD pt)
        {
            long cx = (long)Math.Floor(pt.X / cell), cy = (long)Math.Floor(pt.Y / cell);
            int best = -1;
            double bd = 0.05;
            for (long dx = -2; dx <= 2; dx++)
            for (long dy = -2; dy <= 2; dy++)
            {
                if (!grid.TryGetValue((cx + dx, cy + dy), out var list)) continue;
                foreach (int id in list)
                {
                    double d = PointD.Dist(graph.Nodes[id], pt);
                    if (d < bd) { bd = d; best = id; }
                }
            }
            return best;
        }

        graph.StackNode = FindNode(scenario.StackCenter);
        if (graph.StackNode < 0) throw new InvalidOperationException("立管位置未能加入候选图节点");
        graph.DrainFixtureTypes = scenario.Drains.Select(d => d.FixtureType).ToArray();
        graph.DrainNodes = scenario.Drains.Select(d =>
        {
            int id = FindNode(d.Position);
            if (id < 0) throw new InvalidOperationException($"排水点 #{d.Index} 未能加入候选图节点");
            return id;
        }).ToArray();

        log?.Invoke($"候选图：节点 {graph.Nodes.Count}，边 {graph.Edges.Count}");
        return graph;
    }

    private static void AddUnique(List<double> list, double v)
    {
        foreach (var x in list)
            if (Math.Abs(x - v) <= 1e-4) return;
        list.Add(v);
    }
}
