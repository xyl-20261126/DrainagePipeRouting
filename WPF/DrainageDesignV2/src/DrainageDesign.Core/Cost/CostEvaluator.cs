using DrainageDesign.Core.Model;
using DrainageDesign.Core.Geometry;
using DrainageDesign.Core.Rules;

namespace DrainageDesign.Core.Cost;

public sealed class WallTurnViolation
{
    public int Node { get; init; }
    public double DistanceMm { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class InstallViolation
{
    public int FromNode { get; init; }
    public int ToNode { get; init; }
    public double LengthMm { get; init; }
    public PipeDiameter Diameter { get; init; }
    public double RequiredMm { get; init; }
}

public sealed class EvaluationResult
{
    public bool TreeValid { get; set; }
    public string? StructureError { get; set; }
    public double LengthMm { get; set; }
    public double LengthCost { get; set; }
    public double TurnCost { get; set; }
    public double CrossingCost { get; set; }
    public double HugCost { get; set; }
    public double BackCost { get; set; }
    public double J { get; set; }
    public int Turn45Count { get; set; }
    public int Turn90Count { get; set; }
    public int WallCrossingCount { get; set; }
    public int ShearCrossingCount { get; set; }
    public int ConnectedDrainCount { get; set; }
    public List<string> Violations { get; } = new();
    public List<InstallViolation> InstallViolations { get; } = new();
    public List<WallTurnViolation> WallTurnViolations { get; } = new();
    public bool IsFeasible => TreeValid && Violations.Count == 0;
}

public static class CostEvaluator
{
    public static EvaluationResult Evaluate(Scenario scenario, RouteNetwork net, CostParameters p)
    {
        var res = new EvaluationResult();
        int n = net.Nodes.Count;
        int root = net.StackNodeIndex;
        if (root < 0 || root >= n)
        {
            res.TreeValid = false;
            res.StructureError = "缺少立管节点";
            return res;
        }

        var adj = new List<(int Edge, int Other)>[n];
        for (int i = 0; i < n; i++) adj[i] = new();
        foreach (var e in net.Edges)
        {
            if (e.NodeA < 0 || e.NodeA >= n || e.NodeB < 0 || e.NodeB >= n || e.NodeA == e.NodeB)
            {
                res.TreeValid = false;
                res.StructureError = $"非法边 {e.Id}";
                return res;
            }
            adj[e.NodeA].Add((e.Id, e.NodeB));
            adj[e.NodeB].Add((e.Id, e.NodeA));
        }

        // 从立管 DFS，检查连通与无环
        var parentNode = Enumerable.Repeat(-1, n).ToArray();
        var parentEdge = Enumerable.Repeat(-1, n).ToArray();
        var visited = new bool[n];
        var order = new List<int>();
        bool hasCycle = false;
        var stack = new Stack<int>();
        stack.Push(root);
        visited[root] = true;
        while (stack.Count > 0)
        {
            int v = stack.Pop();
            order.Add(v);
            foreach (var (ei, u) in adj[v])
            {
                if (u == parentNode[v]) continue;
                if (visited[u]) { hasCycle = true; continue; }
                visited[u] = true;
                parentNode[u] = v;
                parentEdge[u] = ei;
                stack.Push(u);
            }
        }

        res.TreeValid = !hasCycle && order.Count == n;
        if (!res.TreeValid)
        {
            res.StructureError = hasCycle ? "管网存在环" : "存在未连通到立管的节点";
        }

        var children = new List<(int Child, int Edge)>[n];
        for (int i = 0; i < n; i++) children[i] = new();
        for (int v = 0; v < n; v++)
        {
            if (v == root || parentNode[v] < 0) continue;
            children[parentNode[v]].Add((v, parentEdge[v]));
        }

        // 立管处限制：最多 2 个支管；若为 2 个，两支管方向必须平行（共线反向）
        {
            var rootChildren = children[root];
            if (rootChildren.Count > 2)
            {
                res.Violations.Add($"立管处支管数量为 {rootChildren.Count}，最多允许 2 个");
            }
            else if (rootChildren.Count == 2 && res.TreeValid)
            {
                var sp = net.Nodes[root].Position;
                int h1 = HeadingUtil.HeadingOf(net.Nodes[rootChildren[0].Child].Position - sp, p.AngleToleranceDeg);
                int h2 = HeadingUtil.HeadingOf(net.Nodes[rootChildren[1].Child].Position - sp, p.AngleToleranceDeg);
                if (h1 < 0 || h2 < 0 || HeadingUtil.DiffUnits(h1, h2) != 4)
                    res.Violations.Add($"立管处 2 个支管方向不平行（夹角 {HeadingUtil.DiffUnits(Math.Max(h1, 0), Math.Max(h2, 0)) * 45}°）");
            }
        }

        // 排水点归属
        var drainBitsAtNode = new ulong[n];
        int connectedDrains = 0;
        foreach (var d in scenario.Drains)
        {
            if (net.DrainToNode.TryGetValue(d.Index, out int nodeIdx) && nodeIdx >= 0 && nodeIdx < n && visited[nodeIdx] && nodeIdx != root)
            {
                drainBitsAtNode[nodeIdx] |= 1UL << d.Index;
                connectedDrains++;
            }
            else
            {
                res.Violations.Add($"排水点 #{d.Index} 未接入立管");
            }
        }
        res.ConnectedDrainCount = connectedDrains;

        // 子树服务集合
        var servedMask = new ulong[n];
        for (int i = order.Count - 1; i >= 0; i--)
        {
            int v = order[i];
            ulong mask = drainBitsAtNode[v];
            foreach (var (c, _) in children[v]) mask |= servedMask[c];
            servedMask[v] = mask;
        }

        // 管径赋值
        double totalLen = 0;
        for (int v = 0; v < n; v++)
        {
            if (v == root || parentEdge[v] < 0) continue;
            var e = net.Edges[parentEdge[v]];
            ulong mask = servedMask[v];
            if (mask == 0)
            {
                res.Violations.Add($"边 {e.Id} 没有服务任何洁具");
                continue;
            }
            var types = new List<string>();
            for (int i = 0; i < scenario.Drains.Count; i++)
                if ((mask & (1UL << i)) != 0) types.Add(scenario.Drains[i].FixtureType);
            try { e.Diameter = DiameterRules.ForServed(types); }
            catch { res.Violations.Add($"边 {e.Id} 管径赋值失败"); }
        }
        foreach (var e in net.Edges) totalLen += e.LengthMm;
        res.LengthMm = totalLen;
        res.LengthCost = p.Cp * totalLen / 1000.0;

        // 背向折返惩罚（沿流向远离立管的部分）
        for (int v = 0; v < n; v++)
        {
            if (v == root || parentNode[v] < 0 || parentEdge[v] < 0) continue;
            var e = net.Edges[parentEdge[v]];
            if (e.Diameter == null) continue;
            res.BackCost += FlowCosts.BackCost(net.Nodes[v].Position, net.Nodes[parentNode[v]].Position, e.LengthMm, net.Nodes[root].Position, e.Diameter.Value, p);
        }

        // 转向（每条上游管段转入下游管段的夹角非 0 即计一次）
        var headingToParent = new int[n];
        for (int v = 0; v < n; v++) headingToParent[v] = -1;
        for (int v = 0; v < n; v++)
        {
            if (v == root || parentNode[v] < 0) continue;
            var dv = net.Nodes[v].Position;
            var dp = net.Nodes[parentNode[v]].Position;
            int hp = HeadingUtil.HeadingOf(dp - dv, p.AngleToleranceDeg);
            headingToParent[v] = hp;
            if (hp < 0)
            {
                res.Violations.Add($"边 {parentEdge[v]} 方向不是 0/45/90/135°");
                continue;
            }
            foreach (var (c, ei) in children[v])
            {
                var dc = net.Nodes[c].Position;
                int hc = HeadingUtil.HeadingOf(dv - dc, p.AngleToleranceDeg);
                if (hc < 0)
                {
                    res.Violations.Add($"边 {ei} 方向不是 0/45/90/135°");
                    continue;
                }
                int diff = HeadingUtil.DiffUnits(hc, hp);
                if (diff == 0) continue;
                if (diff > 2)
                {
                    res.Violations.Add($"节点 {v} 处转向 {diff * 45}° 超过 90°");
                    continue;
                }
                if (diff == 1) res.Turn45Count++;
                else res.Turn90Count++;
                res.TurnCost += p.TurnCost(diff, net.Edges[ei].Diameter);
            }
        }

        // 出墙后至少 WallExitStraightMm 才允许转弯（硬约束）
        var exitViolNodes = new HashSet<int>();
        for (int v = 0; v < n; v++)
        {
            if (v == root || parentNode[v] < 0 || parentEdge[v] < 0) continue;
            var pPos = net.Nodes[v].Position;
            var parentPos = net.Nodes[parentNode[v]].Position;
            double edgeLen = PointD.Dist(pPos, parentPos);
            if (edgeLen < 1e-9) continue;
            int incomingHeading = HeadingUtil.HeadingOf(parentPos - pPos, p.AngleToleranceDeg);
            if (incomingHeading < 0) continue;
            foreach (var w in scenario.Walls)
            {
                foreach (var iv in Geom.ClipInsideIntervals(w.Polygon, pPos, parentPos))
                {
                    double dist = (1.0 - iv.T1) * edgeLen; // 出墙点到父节点的直行距离
                    int cur = parentNode[v];
                    int curIncomingHeading = incomingHeading;
                    int guard = 0;
                    while (cur >= 0 && cur != root && guard++ <= n)
                    {
                        int parentOfCur = parentNode[cur];
                        if (parentOfCur < 0) break;
                        int outH = HeadingUtil.HeadingOf(net.Nodes[parentOfCur].Position - net.Nodes[cur].Position, p.AngleToleranceDeg);
                        bool turnAtCur = outH < 0 || outH != curIncomingHeading;
                        if (!turnAtCur && children[cur].Count > 1)
                        {
                            foreach (var (c2, _) in children[cur])
                            {
                                int hc = HeadingUtil.HeadingOf(net.Nodes[cur].Position - net.Nodes[c2].Position, p.AngleToleranceDeg);
                                if (hc < 0 || hc != outH) { turnAtCur = true; break; }
                            }
                        }
                        if (turnAtCur)
                        {
                            double need = p.WallExitStraightMm;
                            if (dist + 1e-6 < need - p.WallExitTolMm && exitViolNodes.Add(cur))
                            {
                                string msg = $"出墙后不足 {need:F0}mm 即转弯: 节点{cur}{net.Nodes[cur].Position} 距出墙 {dist:F1}mm";
                                res.Violations.Add(msg);
                                res.WallTurnViolations.Add(new WallTurnViolation { Node = cur, DistanceMm = dist, Message = msg });
                            }
                            break;
                        }
                        int pe = parentEdge[cur];
                        if (pe < 0) break;
                        dist += net.Edges[pe].LengthMm;
                        cur = parentOfCur;
                        curIncomingHeading = outH;
                    }
                }
            }
        }

        // 排水点处禁止转弯：排水点是管件，管线经过排水点必须直通（线上源）或作为端点，不得转弯或汇合分支
        foreach (int dvIdx in net.DrainNodeIndices)
        {
            if (dvIdx == root || dvIdx < 0 || dvIdx >= n || !visited[dvIdx] || parentNode[dvIdx] < 0) continue;
            var ch = children[dvIdx];
            if (ch.Count > 1)
            {
                res.Violations.Add($"排水点 {dvIdx} 处禁止转弯/汇合分支");
            }
            else if (ch.Count == 1)
            {
                int hp = headingToParent[dvIdx];
                if (hp >= 0)
                {
                    var dv = net.Nodes[dvIdx].Position;
                    var dc = net.Nodes[ch[0].Child].Position;
                    int hc = HeadingUtil.HeadingOf(dv - dc, p.AngleToleranceDeg);
                    if (hc >= 0 && HeadingUtil.DiffUnits(hc, hp) != 0)
                        res.Violations.Add($"排水点 {dvIdx} 处禁止转弯（流经排水点必须直通）");
                }
            }
        }

        // 穿越（重新用 SegmentAnalyzer 独立评估每条边）
        var hugCalc = new HugCalculator(scenario);
        foreach (var e in net.Edges)
        {
            var a = net.Nodes[e.NodeA].Position;
            var b = net.Nodes[e.NodeB].Position;
            e.LengthMm = PointD.Dist(a, b);
            var ana = SegmentAnalyzer.Analyze(scenario, p, a, b);
            e.Crossings = ana.Crossings;
            res.CrossingCost += ana.CrossingCost;
            res.HugCost += hugCalc.Cost(a, b, p);
            foreach (var c in ana.Crossings)
            {
                if (c.Kind == WallKind.Ordinary) res.WallCrossingCount++;
                else res.ShearCrossingCount++;
            }
            if (!ana.Valid) res.Violations.Add($"边 {e.Id}: {ana.InvalidReason}");
        }

        // 安装长度约束（管件间直管段 ≥ 安装长度×2）
        bool IsRealNode(int v)
        {
            if (v == root) return true;
            if (drainBitsAtNode[v] != 0) return true;
            int cc = children[v].Count;
            if (cc != 1) return true;
            int hp = headingToParent[v];
            if (hp < 0) return true;
            var dv = net.Nodes[v].Position;
            foreach (var (c, _) in children[v])
            {
                int hc = HeadingUtil.HeadingOf(dv - net.Nodes[c].Position, p.AngleToleranceDeg);
                if (hc < 0 || hc != hp) return true;
            }
            return false;
        }

        for (int a = 0; a < n; a++)
        {
            if (a == root || parentNode[a] < 0 || !IsRealNode(a)) continue;
            // 分支起始的排水点（叶子源）：首段直管不考虑管件最短距离限制
            if (net.DrainNodeIndices.Contains(a) && children[a].Count == 0) continue;
            double acc = 0;
            int cur = a;
            int guard = 0;
            int b = root;
            while (cur != root && guard++ <= n)
            {
                int eIdx = parentEdge[cur];
                if (eIdx < 0) break;
                acc += net.Edges[eIdx].LengthMm;
                int up = parentNode[cur];
                if (up == root || IsRealNode(up)) { b = up; break; }
                cur = up;
            }
            var diam = net.Edges[parentEdge[a]].Diameter;
            if (diam != null)
            {
                double required = InstallationLengthRules.RequiredStraightMm(diam.Value);
                if (acc + 1e-6 < required)
                {
                    var pa = net.Nodes[a].Position;
                    res.Violations.Add($"安装长度不足: 节点{a}{pa} 前方直管段 {acc:F1}mm < {required:F0}mm ({diam.Value})");
                    res.InstallViolations.Add(new InstallViolation
                    {
                        FromNode = a,
                        ToNode = b,
                        LengthMm = acc,
                        Diameter = diam.Value,
                        RequiredMm = required,
                    });
                }
            }
        }

        // 管径沿流向单调不减检查
        for (int v = 0; v < n; v++)
        {
            if (v == root || parentEdge[v] < 0) continue;
            var dp = net.Edges[parentEdge[v]].Diameter;
            if (dp == null) continue;
            foreach (var (c, ei) in children[v])
            {
                var dc = net.Edges[ei].Diameter;
                if (dc == null) continue;
                if (DiameterRules.Millimeters(dc.Value) > DiameterRules.Millimeters(dp.Value))
                    res.Violations.Add($"节点 {v} 处管径沿流向减小（{dc} → {dp}）");
            }
        }

        res.J = res.LengthCost + res.TurnCost + res.CrossingCost + res.HugCost + res.BackCost;
        return res;
    }
}
