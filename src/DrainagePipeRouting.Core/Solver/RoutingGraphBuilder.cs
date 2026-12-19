using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;

namespace DrainagePipeRouting.Core.Solver;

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

        void RegisterExactLines(int id, PointD pt)
        {
            foreach (var l in xLines)
                if (Math.Abs(l.Value - pt.X) <= 2e-4) AddToLine(l, id);
            foreach (var l in yLines)
                if (Math.Abs(l.Value - pt.Y) <= 2e-4) AddToLine(l, id);
            foreach (var l in d45Lines)
                if (Math.Abs(l.Value - (pt.Y - pt.X)) <= 2e-4) AddToLine(l, id);
            foreach (var l in d135Lines)
                if (Math.Abs(l.Value - (pt.Y + pt.X)) <= 2e-4) AddToLine(l, id);
        }

        // 墙退出偏移锚点：穿过墙体的候选直线在出墙 50mm 处补充节点，
        // 允许在此按 45°/135° 斜接，避免候选图只能给出绕行折返的近似线形。
        var exitOffsets = new[] { p.WallExitStraightMm }
            .Where(d => d > 1e-6)
            .Distinct()
            .ToArray();
        var anchors = new Dictionary<int, int>();
        void AddAnchor(PointD pt, bool fromVerticalLine)
        {
            if (!IsCandidatePoint(pt)) return;
            int id = AddNode(pt);
            RegisterExactLines(id, pt);
            anchors.TryGetValue(id, out int mask);
            anchors[id] = mask | (fromVerticalLine ? 1 : 2);
        }
        if (exitOffsets.Length > 0)
        {
            foreach (var w in scenario.Walls)
            {
                var verts = w.Polygon.Vertices;
                if (verts.Count == 0) continue;
                double minX = verts.Min(v => v.X), maxX = verts.Max(v => v.X);
                double minY = verts.Min(v => v.Y), maxY = verts.Max(v => v.Y);
                foreach (var x in xs)
                {
                    if (x <= minX + 1e-4 || x >= maxX - 1e-4) continue;
                    foreach (var d in exitOffsets)
                    {
                        AddAnchor(new PointD(x, minY - d), true);
                        AddAnchor(new PointD(x, maxY + d), true);
                    }
                }
                foreach (var y in ys)
                {
                    if (y <= minY + 1e-4 || y >= maxY - 1e-4) continue;
                    foreach (var d in exitOffsets)
                    {
                        AddAnchor(new PointD(minX - d, y), false);
                        AddAnchor(new PointD(maxX + d, y), false);
                    }
                }
            }
        }

        // 从锚点沿四个斜方向投射射线到与锚点所在直线平行的正交线族，生成斜接补充节点与边
        var rayLines = new List<List<int>>();
        const double maxRayMm = 1200.0;
        const double maxRayT = maxRayMm / 1.4142135623730951;
        if (anchors.Count > 0)
        {
            int[][] diagDirs =
            {
                new[] { 1, 1 }, new[] { 1, -1 }, new[] { -1, 1 }, new[] { -1, -1 }
            };
            foreach (var kv in anchors)
            {
                int aId = kv.Key;
                int mask = kv.Value;
                var pa = graph.Nodes[aId];
                foreach (var dir in diagDirs)
                {
                    double dx = dir[0], dy = dir[1];
                    var hits = new List<(double T, int Id)> { (0, aId) };
                    void TryRayPoint(double t, double px, double py)
                    {
                        if (t <= 1e-4 || t > maxRayT) return;
                        var pt = new PointD(px, py);
                        if (!IsCandidatePoint(pt)) return;
                        int id = AddNode(pt);
                        RegisterExactLines(id, pt);
                        hits.Add((t, id));
                    }
                    if ((mask & 1) != 0)
                    {
                        foreach (var x in xs)
                        {
                            double t = (x - pa.X) / dx;
                            if (t <= 1e-4 || t > maxRayT) continue;
                            TryRayPoint(t, x, pa.Y + dy * t);
                        }
                    }
                    if ((mask & 2) != 0)
                    {
                        foreach (var y in ys)
                        {
                            double t = (y - pa.Y) / dy;
                            if (t <= 1e-4 || t > maxRayT) continue;
                            TryRayPoint(t, pa.X + dx * t, y);
                        }
                    }
                    hits.Sort((u, v) => u.T.CompareTo(v.T));
                    var ids = new List<int>();
                    foreach (var (_, id) in hits)
                    {
                        if (ids.Count > 0)
                        {
                            if (ids[^1] == id) continue;
                            if (PointD.Dist(graph.Nodes[ids[^1]], graph.Nodes[id]) <= 1.0) continue;
                        }
                        ids.Add(id);
                    }
                    if (ids.Count >= 2) rayLines.Add(ids);
                }
            }
        }

        var hugCalc = new HugCalculator(scenario);
        log?.Invoke($"候选图：关键点 {cps.Count}，线族 X={xs.Count} Y={ys.Count} D45={c45.Count} D135={c135.Count}，候选节点 {graph.Nodes.Count}");

        // 沿每条线排序、相邻连边
        var neighbor = new int[graph.Nodes.Count][];
        for (int i = 0; i < neighbor.Length; i++)
        {
            neighbor[i] = new[] { -1, -1, -1, -1, -1, -1, -1, -1 };
        }

        void ConnectPair(int a, int b)
        {
            var pa = graph.Nodes[a];
            var pb = graph.Nodes[b];
            double len = PointD.Dist(pa, pb);
            if (len < 1e-3) return;
            var ana = SegmentAnalyzer.Analyze(scenario, p, pa, pb);
            if (!ana.Valid) return;
            int h = HeadingUtil.HeadingOf(pb - pa, p.AngleToleranceDeg);
            if (h < 0) return;
            if (neighbor[a][h] != -1 || neighbor[b][(h + 4) % 8] != -1) return;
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

        void ConnectLine(LineData line, Func<PointD, double> key)
        {
            var ids = line.Nodes.Distinct().ToList();
            if (ids.Count < 2) return;
            ids.Sort((a, b) => key(graph.Nodes[a]).CompareTo(key(graph.Nodes[b])));
            for (int i = 0; i + 1 < ids.Count; i++)
                ConnectPair(ids[i], ids[i + 1]);
        }

        foreach (var l in xLines) ConnectLine(l, pt => pt.Y);
        foreach (var l in yLines) ConnectLine(l, pt => pt.X);
        foreach (var l in d45Lines) ConnectLine(l, pt => pt.X);
        foreach (var l in d135Lines) ConnectLine(l, pt => pt.X);
        foreach (var ids in rayLines)
            for (int i = 0; i + 1 < ids.Count; i++)
                ConnectPair(ids[i], ids[i + 1]);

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
