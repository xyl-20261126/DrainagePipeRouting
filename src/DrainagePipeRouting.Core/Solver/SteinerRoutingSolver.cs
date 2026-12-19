using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Rules;

namespace DrainagePipeRouting.Core.Solver;

/// <summary>
/// 带方向状态的 Dreyfus–Wagner 子集 DP：
/// 状态 (节点 v, 出水方向 h) 表示一棵覆盖子集 S 的子树挂接在 v、并准备沿 h 方向接入下游；
/// 节点处按"每条上游管段转入下游管段的夹角非 0 即计一次转向"计费，立管处不计转向。
/// </summary>
public sealed class SteinerRoutingSolver
{
    private readonly RoutingGraph _g;
    private readonly CostParameters _p;
    private readonly HashSet<int> _bannedFittings;
    private readonly HashSet<int> _drainNodeSet;
    private readonly bool _recordMaskTrace;

    public List<MaskTrace> MaskTraces { get; } = new();

    public SteinerRoutingSolver(RoutingGraph graph, CostParameters p, HashSet<int>? bannedFittingNodes = null, bool recordMaskTrace = false)
    {
        _g = graph;
        _p = p;
        _bannedFittings = bannedFittingNodes ?? new HashSet<int>();
        _drainNodeSet = new HashSet<int>(graph.DrainNodes);
        _recordMaskTrace = recordMaskTrace;
    }

    public RoutingSolution Solve(CancellationToken ct = default)
    {
        var solution = new RoutingSolution
        {
            GraphNodeCount = _g.Nodes.Count,
            GraphEdgeCount = _g.Edges.Count,
        };
        int k = _g.DrainNodes.Length;
        int nodeCount = _g.Nodes.Count;
        int S = nodeCount * 8;
        int stack = _g.StackNode;
        if (stack < 0 || k == 0)
        {
            solution.Error = "立管或排水点缺失";
            return solution;
        }

        const int ExactDpMaxTerminals = 7;
        if (k > ExactDpMaxTerminals)
            return SolveHeuristic(solution, k, nodeCount, stack, ct);

        int maskCount = 1 << k;
        var maskDia = new PipeDiameter[maskCount];
        for (int m = 1; m < maskCount; m++)
        {
            var types = new List<string>();
            for (int i = 0; i < k; i++)
                if ((m & (1 << i)) != 0)
                    types.Add(i < _g.DrainFixtureTypes.Length ? _g.DrainFixtureTypes[i] : "污水");
            maskDia[m] = DiameterRules.ForServed(types);
        }
        var dists = new double[maskCount][];
        var predType = new byte[maskCount][];
        var predData = new int[maskCount][];   // merge: submask; edge: prevState
        var predEdge = new int[maskCount][];   // edge transition: edgeId

        const double Inf = double.PositiveInfinity;

        // 回溯给定 mask 的最优树（覆盖该子集并连到立管）
        RouteNetwork? BuildNetwork(int targetMask, int startState, out bool ok)
        {
            ok = true;
            var edgeSet = new HashSet<int>();
            var nodeSet = new HashSet<int>();
            var stackRec = new Stack<(int Mask, int State)>();
            stackRec.Push((targetMask, startState));
            var visited = new HashSet<(int, int)>();
            while (stackRec.Count > 0)
            {
                var (m, st) = stackRec.Pop();
                if (!visited.Add((m, st))) continue;
                byte t = predType[m][st];
                if (t == 1)
                {
                    nodeSet.Add(st >> 3);
                }
                else if (t == 2)
                {
                    int sub = predData[m][st];
                    int other = m ^ sub;
                    nodeSet.Add(st >> 3);
                    stackRec.Push((sub, st));
                    stackRec.Push((other, st));
                }
                else if (t == 3)
                {
                    int prev = predData[m][st];
                    int e = predEdge[m][st];
                    edgeSet.Add(e);
                    nodeSet.Add(st >> 3);
                    nodeSet.Add(prev >> 3);
                    stackRec.Push((m, prev));
                }
                else
                {
                    ok = false;
                    return null;
                }
            }

            var net = new RouteNetwork();
            var map = new Dictionary<int, int>();
            var netToGraph = new Dictionary<int, int>();
            foreach (var gi in nodeSet.OrderBy(x => x))
            {
                map[gi] = net.AddNode(_g.Nodes[gi]);
                netToGraph[map[gi]] = gi;
            }
            solution.NetToGraphNode = Enumerable.Range(0, net.Nodes.Count).Select(i => netToGraph[i]).ToList();
            foreach (var ei in edgeSet.OrderBy(x => x))
            {
                var ge = _g.Edges[ei];
                int na = map[ge.NodeA], nb = map[ge.NodeB];
                int ne = net.AddEdge(na, nb);
                net.Edges[ne].Crossings = ge.Crossings;
            }
            if (map.TryGetValue(stack, out int stackNet))
                net.StackNodeIndex = stackNet;
            for (int i = 0; i < k; i++)
            {
                if ((targetMask & (1 << i)) == 0) continue;
                int gn = _g.DrainNodes[i];
                if (map.TryGetValue(gn, out int nn))
                {
                    net.DrainToNode[i] = nn;
                    net.DrainNodeIndices.Add(nn);
                }
            }
            return net;
        }

        for (int mask = 1; mask < maskCount; mask++)
        {
            ct.ThrowIfCancellationRequested();
            var dist = new double[S];
            Array.Fill(dist, Inf);
            var pType = new byte[S];
            var pData = new int[S];
            var pEdge = new int[S];
            for (int i = 0; i < S; i++) { pEdge[i] = -1; pData[i] = -1; }

            // 单源基态
            if ((mask & (mask - 1)) == 0)
            {
                int bit = System.Numerics.BitOperations.TrailingZeroCount(mask);
                int t = _g.DrainNodes[bit];
                for (int h = 0; h < 8; h++)
                {
                    if (_g.NeighborEdge[t][h] < 0 && t != stack) continue;
                    int st = t * 8 + h;
                    dist[st] = 0;
                    pType[st] = 1; // base
                }
            }

            // 子集合并：两棵子树在 (v,h) 处共用同一出水方向
            for (int sub = (mask - 1) & mask; sub > 0; sub = (sub - 1) & mask)
            {
                int other = mask ^ sub;
                if (other == 0 || sub > other) continue;
                var d1 = dists[sub];
                var d2 = dists[other];
                for (int st = 0; st < S; st++)
                {
                    if (_bannedFittings.Contains(st >> 3)) continue;
                    double a = d1[st], b = d2[st];
                    if (double.IsPositiveInfinity(a) || double.IsPositiveInfinity(b)) continue;
                    double cand = a + b;
                    if (cand < dist[st] - 1e-12)
                    {
                        dist[st] = cand;
                        pType[st] = 2; // merge
                        pData[st] = sub;
                        pEdge[st] = -1;
                    }
                }
            }

            // 带方向状态的 Dijkstra（沿边移动 + 到达节点后转弯）
            var pq = new PriorityQueue<int, double>();
            for (int st = 0; st < S; st++)
                if (!double.IsPositiveInfinity(dist[st])) pq.Enqueue(st, dist[st]);

            while (pq.TryDequeue(out int st, out double d))
            {
                if (d > dist[st] + 1e-12) continue;
                int v = st >> 3;
                int h = st & 7;
                if (v == stack) continue; // 立管为根，不再向外延伸
                int edgeIdx = _g.NeighborEdge[v][h];
                if (edgeIdx < 0) continue;
                var edge = _g.Edges[edgeIdx];
                int u = edge.NodeA == v ? edge.NodeB : edge.NodeA;
                double nd = d + edge.BaseCost + FlowCosts.BackCost(_g.Nodes[v], _g.Nodes[u], edge.LengthMm, _g.Nodes[stack], maskDia[mask], _p);
                if (u == stack)
                {
                    // 立管处不计转向：到达后可取任意朝向状态参与合并
                    for (int h2 = 0; h2 < 8; h2++)
                    {
                        int st2 = u * 8 + h2;
                        if (nd < dist[st2] - 1e-12)
                        {
                            dist[st2] = nd;
                            pType[st2] = 3;
                            pData[st2] = st;
                            pEdge[st2] = edgeIdx;
                            pq.Enqueue(st2, nd);
                        }
                    }
                    continue;
                }
                for (int h2 = 0; h2 < 8; h2++)
                {
                    if (_g.NeighborEdge[u][h2] < 0) continue;
                    int diff = HeadingUtil.DiffUnits(h, h2);
                    if (diff > 2) continue;
                    if (diff != 0 && _bannedFittings.Contains(u)) continue; // 禁作转弯管件
                    if (diff != 0 && _drainNodeSet.Contains(u)) continue; // 禁止在排水点处转弯
                    double tc = _p.TurnCost(diff, maskDia[mask]);
                    double cand = nd + tc;
                    int st2b = u * 8 + h2;
                    if (cand < dist[st2b] - 1e-12)
                    {
                        dist[st2b] = cand;
                        pType[st2b] = 3;
                        pData[st2b] = st;
                        pEdge[st2b] = edgeIdx;
                        pq.Enqueue(st2b, cand);
                    }
                }
            }

            dists[mask] = dist;
            predType[mask] = pType;
            predData[mask] = pData;
            predEdge[mask] = pEdge;

            if (_recordMaskTrace)
            {
                int mBestState = -1;
                double mBest = Inf;
                for (int h = 0; h < 8; h++)
                {
                    int st = stack * 8 + h;
                    if (dist[st] < mBest) { mBest = dist[st]; mBestState = st; }
                }
                if (mBestState >= 0 && !double.IsPositiveInfinity(mBest))
                {
                    var net = BuildNetwork(mask, mBestState, out bool ok);
                    if (ok && net != null)
                    {
                        var costField = new double[nodeCount];
                        for (int v = 0; v < nodeCount; v++)
                        {
                            double best = Inf;
                            for (int h = 0; h < 8; h++)
                            {
                                double dv = dist[v * 8 + h];
                                if (dv < best) best = dv;
                            }
                            costField[v] = best;
                        }
                        var bits = new List<int>();
                        for (int i = 0; i < k; i++)
                            if ((mask & (1 << i)) != 0) bits.Add(i);
                        MaskTraces.Add(new MaskTrace
                        {
                            Mask = mask,
                            DrainIndices = bits.ToArray(),
                            BestCost = mBest,
                            Network = net,
                            CostField = costField,
                        });
                    }
                }
            }
        }

        int full = maskCount - 1;
        int bestState = -1;
        double bestCost = Inf;
        for (int h = 0; h < 8; h++)
        {
            int st = stack * 8 + h;
            if (dists[full][st] < bestCost)
            {
                bestCost = dists[full][st];
                bestState = st;
            }
        }
        if (bestState < 0 || double.IsPositiveInfinity(bestCost))
        {
            solution.Error = "候选图上未找到连通的可行管网";
            return solution;
        }
        var fullNet = BuildNetwork(full, bestState, out bool fullOk);
        if (!fullOk || fullNet == null)
        {
            solution.Error = "回溯失败：遇到未定义前驱状态";
            return solution;
        }
        solution.Success = true;
        solution.SolverCost = bestCost;
        solution.Network = fullNet;
        return solution;
    }

    /// <summary>
    /// 多排水点（k &gt; 7）启发式生长：
    /// 1) 用普通图距离 Prim 式选择离当前树最近的未连接排水点；
    /// 2) 以方向状态 Dijkstra 求该排水点到当前树（含接入转向）的最优路径；
    /// 3) 合并进树、更新朝向，重复直到全部排水点连通。
    /// 代价口径与精确 DP 一致；输出树再交评估器/束搜索修复。
    /// </summary>
    private RoutingSolution SolveHeuristic(RoutingSolution solution, int k, int nodeCount, int stack, CancellationToken ct)
    {
        solution.Mode = "Heuristic";
        int S = nodeCount * 8;
        const double Inf = double.PositiveInfinity;

        var drainNodeToIdx = new Dictionary<int, int>();
        for (int i = 0; i < k; i++) drainNodeToIdx[_g.DrainNodes[i]] = i;

        var treeNodes = new HashSet<int> { stack };
        var treeEdges = new HashSet<int>();
        var treeAdj = new List<(int Edge, int Other)>[nodeCount];
        for (int i = 0; i < nodeCount; i++) treeAdj[i] = new();
        var treeParentHeading = Enumerable.Repeat(-1, nodeCount).ToArray();
        var connected = new bool[k];
        int connectedCount = 0;
        double cumulativeCost = 0;

        void RecalcOrientation()
        {
            Array.Fill(treeParentHeading, -1);
            var q = new Queue<int>();
            var seen = new HashSet<int> { stack };
            q.Enqueue(stack);
            while (q.Count > 0)
            {
                int v = q.Dequeue();
                foreach (var (e, other) in treeAdj[v])
                {
                    if (!seen.Add(other)) continue;
                    treeParentHeading[other] = HeadingUtil.HeadingOf(_g.Nodes[v] - _g.Nodes[other], _p.AngleToleranceDeg);
                    q.Enqueue(other);
                }
            }
        }

        RouteNetwork BuildTreeNetwork()
        {
            var net = new RouteNetwork();
            var map = new Dictionary<int, int>();
            foreach (int gi in treeNodes.OrderBy(x => x))
                map[gi] = net.AddNode(_g.Nodes[gi]);
            foreach (int ei in treeEdges.OrderBy(x => x))
            {
                var ge = _g.Edges[ei];
                int a = map[ge.NodeA], b = map[ge.NodeB];
                int ne = net.AddEdge(a, b);
                net.Edges[ne].Crossings = ge.Crossings;
            }
            if (map.TryGetValue(stack, out int sn)) net.StackNodeIndex = sn;
            for (int i = 0; i < k; i++)
            {
                if (map.TryGetValue(_g.DrainNodes[i], out int nn))
                {
                    net.DrainToNode[i] = nn;
                    net.DrainNodeIndices.Add(nn);
                }
            }
            return net;
        }

        void MarkConnected(int node, ref int count)
        {
            if (drainNodeToIdx.TryGetValue(node, out int di) && !connected[di])
            {
                connected[di] = true;
                count++;
            }
        }

        foreach (int tn in treeNodes) MarkConnected(tn, ref connectedCount);
        RecalcOrientation();

        while (connectedCount < k)
        {
            ct.ThrowIfCancellationRequested();

            // 1) Prim 式选择离当前树最近的未连接排水点（普通图边权）
            var nodeDist = new double[nodeCount];
            Array.Fill(nodeDist, Inf);
            var pqPick = new PriorityQueue<int, double>();
            foreach (int tn in treeNodes) { nodeDist[tn] = 0; pqPick.Enqueue(tn, 0); }
            while (pqPick.TryDequeue(out int v, out double d))
            {
                if (d > nodeDist[v] + 1e-12) continue;
                for (int h = 0; h < 8; h++)
                {
                    int ei = _g.NeighborEdge[v][h];
                    if (ei < 0) continue;
                    var e = _g.Edges[ei];
                    int u = e.NodeA == v ? e.NodeB : e.NodeA;
                    double nd = d + e.BaseCost;
                    if (nd < nodeDist[u] - 1e-12) { nodeDist[u] = nd; pqPick.Enqueue(u, nd); }
                }
            }
            int pick = -1;
            double pickDist = Inf;
            for (int i = 0; i < k; i++)
            {
                if (connected[i]) continue;
                double dd = nodeDist[_g.DrainNodes[i]];
                if (dd < pickDist) { pickDist = dd; pick = i; }
            }
            if (pick < 0) break;

            // 2) 方向状态 Dijkstra：从该排水点到当前树的最优连接路径
            int drainNode = _g.DrainNodes[pick];
            var types = new List<string> { pick < _g.DrainFixtureTypes.Length ? _g.DrainFixtureTypes[pick] : "污水" };
            PipeDiameter dia = DiameterRules.ForServed(types);

            var dist = new double[S];
            Array.Fill(dist, Inf);
            var prevState = Enumerable.Repeat(-1, S).ToArray();
            var prevEdge = Enumerable.Repeat(-1, S).ToArray();
            var pq = new PriorityQueue<int, double>();
            for (int h = 0; h < 8; h++)
            {
                if (_g.NeighborEdge[drainNode][h] < 0) continue;
                int st0 = drainNode * 8 + h;
                dist[st0] = 0;
                pq.Enqueue(st0, 0);
            }
            double bestJoin = Inf;
            int bestPrevState = -1, bestJoinEdge = -1, bestJoinNode = -1;

            while (pq.TryDequeue(out int st, out double d))
            {
                if (d > dist[st] + 1e-12) continue;
                if (d > bestJoin + 1e-12) break;
                int v = st >> 3;
                int h = st & 7;
                int ei = _g.NeighborEdge[v][h];
                if (ei < 0) continue;
                var e = _g.Edges[ei];
                int u = e.NodeA == v ? e.NodeB : e.NodeA;
                double nd = d + e.BaseCost + FlowCosts.BackCost(_g.Nodes[v], _g.Nodes[u], e.LengthMm, _g.Nodes[stack], dia, _p);

                if (u == stack || treeNodes.Contains(u))
                {
                    if (u == stack)
                    {
                        if (nd < bestJoin - 1e-12) { bestJoin = nd; bestPrevState = st; bestJoinEdge = ei; bestJoinNode = u; }
                    }
                    else
                    {
                        int outH = treeParentHeading[u];
                        bool ok = outH >= 0;
                        double add = 0;
                        if (ok)
                        {
                            int diff = HeadingUtil.DiffUnits(h, outH);
                            if (diff > 2) ok = false;
                            else if (diff != 0 && _drainNodeSet.Contains(u)) ok = false; // 禁止在排水点处转弯汇入
                            else add = _p.TurnCost(diff, dia);
                        }
                        if (ok && nd + add < bestJoin - 1e-12)
                        {
                            bestJoin = nd + add; bestPrevState = st; bestJoinEdge = ei; bestJoinNode = u;
                        }
                    }
                    continue;
                }

                for (int h2 = 0; h2 < 8; h2++)
                {
                    if (_g.NeighborEdge[u][h2] < 0) continue;
                    int diff = HeadingUtil.DiffUnits(h, h2);
                    if (diff > 2) continue;
                    if (diff != 0 && (_drainNodeSet.Contains(u) || _bannedFittings.Contains(u))) continue;
                    double cand = nd + _p.TurnCost(diff, dia);
                    int st2 = u * 8 + h2;
                    if (cand < dist[st2] - 1e-12)
                    {
                        dist[st2] = cand;
                        prevState[st2] = st;
                        prevEdge[st2] = ei;
                        pq.Enqueue(st2, cand);
                    }
                }
            }

            if (bestJoinNode < 0)
            {
                solution.Error = $"启发式求解失败：排水点 #{pick} 无法连到当前树";
                return solution;
            }

            // 3) 回溯状态链 → 节点/边序列，加入树
            var states = new List<int>();
            int cur = bestPrevState;
            int guard = 0;
            while (cur >= 0 && guard++ < S)
            {
                states.Add(cur);
                cur = prevState[cur];
            }
            states.Reverse();
            if (states.Count == 0)
            {
                solution.Error = "启发式回溯失败";
                return solution;
            }
            var pathNodes = states.Select(s => s >> 3).ToList();
            pathNodes.Add(bestJoinNode);
            var pathEdges = new List<int>();
            for (int i = 1; i < states.Count; i++) pathEdges.Add(prevEdge[states[i]]);
            pathEdges.Add(bestJoinEdge);

            foreach (int eid in pathEdges)
            {
                if (treeEdges.Add(eid))
                {
                    int a = _g.Edges[eid].NodeA, b = _g.Edges[eid].NodeB;
                    treeAdj[a].Add((eid, b));
                    treeAdj[b].Add((eid, a));
                }
            }
            foreach (int pn in pathNodes)
            {
                treeNodes.Add(pn);
                MarkConnected(pn, ref connectedCount);
            }
            cumulativeCost += bestJoin;
            RecalcOrientation();

            if (_recordMaskTrace)
            {
                var bits = new List<int>();
                int mask = 0;
                for (int i = 0; i < k; i++)
                    if (connected[i]) { bits.Add(i); mask |= (1 << i); }
                MaskTraces.Add(new MaskTrace
                {
                    Mask = mask,
                    DrainIndices = bits.ToArray(),
                    BestCost = cumulativeCost,
                    Network = BuildTreeNetwork(),
                    CostField = Array.Empty<double>(),
                });
            }
        }

        if (connectedCount < k)
        {
            solution.Error = "启发式求解未能连接全部排水点";
            return solution;
        }
        var fullNet = BuildTreeNetwork();
        solution.Success = true;
        solution.SolverCost = cumulativeCost;
        solution.Network = fullNet;
        solution.NetToGraphNode = treeNodes.OrderBy(x => x).ToList();
        return solution;
    }
}
