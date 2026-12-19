using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Geometry;

namespace DrainagePipeRouting.Core.Solver;

public sealed class GraphEdge
{
    public int Id { get; init; }
    public int NodeA { get; init; }
    public int NodeB { get; init; }
    public int HeadingAB { get; init; }
    public double LengthMm { get; init; }
    public double BaseCost { get; init; }
    public List<CrossingEvent> Crossings { get; init; } = new();
}

public sealed class RoutingGraph
{
    public List<PointD> Nodes { get; } = new();
    public List<GraphEdge> Edges { get; } = new();
    /// <summary>NeighborEdge[node][heading] = 从该节点沿 heading 方向出发的第一条边。</summary>
    public int[][] NeighborEdge { get; set; } = Array.Empty<int[]>();
    public int StackNode { get; set; } = -1;
    public int[] DrainNodes { get; set; } = Array.Empty<int>();
    public string[] DrainFixtureTypes { get; set; } = Array.Empty<string>();

    public int OtherNode(int edgeIdx, int node)
    {
        var e = Edges[edgeIdx];
        return e.NodeA == node ? e.NodeB : e.NodeA;
    }

    /// <summary>
    /// 收缩指定节点：这些节点不再能作为转弯/汇合/直通节点（相当于从图中删除），
    /// 但在同一直线上相邻两侧的节点会直接连成长边（允许管线直线穿过）。节点编号不变，删除的节点度数为 0。
    /// </summary>
    public RoutingGraph Contract(HashSet<int> removed)
    {
        var ng = new RoutingGraph
        {
            StackNode = StackNode,
            DrainNodes = DrainNodes,
            DrainFixtureTypes = DrainFixtureTypes,
        };
        ng.Nodes.AddRange(Nodes);
        var neighbor = new int[Nodes.Count][];
        for (int i = 0; i < neighbor.Length; i++) neighbor[i] = new[] { -1, -1, -1, -1, -1, -1, -1, -1 };

        for (int u = 0; u < Nodes.Count; u++)
        {
            if (removed.Contains(u)) continue;
            for (int h = 0; h < 8; h++)
            {
                int e0 = NeighborEdge[u][h];
                if (e0 < 0) continue;
                double len = 0, cost = 0;
                var crossings = new List<CrossingEvent>();
                int cur = u;
                int ei = e0;
                while (true)
                {
                    var e = Edges[ei];
                    len += e.LengthMm;
                    cost += e.BaseCost;
                    crossings.AddRange(e.Crossings);
                    int nxt = e.NodeA == cur ? e.NodeB : e.NodeA;
                    if (!removed.Contains(nxt))
                    {
                        if (u < nxt)
                        {
                            var ne = new GraphEdge
                            {
                                Id = ng.Edges.Count,
                                NodeA = u,
                                NodeB = nxt,
                                HeadingAB = h,
                                LengthMm = len,
                                BaseCost = cost,
                                Crossings = crossings,
                            };
                            ng.Edges.Add(ne);
                            neighbor[u][h] = ne.Id;
                            neighbor[nxt][(h + 4) % 8] = ne.Id;
                        }
                        break;
                    }
                    int eNext = NeighborEdge[nxt][h];
                    if (eNext < 0) break;
                    cur = nxt;
                    ei = eNext;
                }
            }
        }
        ng.NeighborEdge = neighbor;
        return ng;
    }
}

public sealed class RoutingSolution
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public RouteNetwork Network { get; set; } = new();
    public double SolverCost { get; set; }
    public int GraphNodeCount { get; set; }
    public int GraphEdgeCount { get; set; }
    /// <summary>输出管网节点索引 → 候选图节点索引。</summary>
    public List<int> NetToGraphNode { get; set; } = new();
    public int SolveIterations { get; set; }
    /// <summary>求解模式：ExactDP（子集DP）或 Heuristic（多排水点启发式生长）。</summary>
    public string Mode { get; set; } = "ExactDP";
    public List<string> RepairLog { get; } = new();
}
