using DrainageDesign.Core.Cost;
using DrainageDesign.Core.Geometry;
using DrainageDesign.Core.Model;

namespace DrainageDesign.Core.Solver;

public sealed class RoutingSolveOutcome
{
    public RoutingSolution Solution { get; init; } = new();
    public EvaluationResult? Evaluation { get; init; }
    public int Iterations { get; set; }
    public List<string> Log { get; } = new();
    public RoutingGraph FinalGraph { get; init; } = new();
    /// <summary>预收缩（立管附近）后的基础候选图，调试/可视化用；节点索引与原图一致。</summary>
    public RoutingGraph BaseGraph { get; init; } = new();
    /// <summary>首次候选图 DP 的逐子集调试快照（recordTrace=true 时）。</summary>
    public List<MaskTrace> DpMaskTraces { get; init; } = new();
    /// <summary>安装长度修复期间每次求解/评估的调试快照（recordTrace=true 时）。</summary>
    public List<RepairTrace> RepairTraces { get; } = new();
}

/// <summary>
/// 候选图求解 + 安装长度硬约束修复（束搜索）：
/// 求解 → 独立评估；若存在"相邻管件间直管段 &lt; 安装长度×2"违规，
/// 对违规段的两端管件节点分别尝试"收缩"（删除转弯/汇合能力、同线贯通），束搜索至找到可行解，
/// 在同一层可行解中取 J 最小者。
/// </summary>
public static class RouterPipeline
{
    private sealed class State
    {
        public required RoutingGraph Graph { get; init; }
        public required HashSet<int> Removed { get; init; }
        public double LastJ { get; init; }
    }

    public static RoutingSolveOutcome Solve(
        Scenario scenario, RoutingGraph graph, CostParameters p,
        int maxRepairIterations = 80, Action<string>? log = null, int beamWidth = 6, bool recordTrace = false)
    {
        // 预收缩：立管附近 120mm 内的节点不能作为管件（仍可直线穿过）；
        // 分支起始排水点（叶子）首段豁免安装长度限制，不做排水点预收缩。
        var preRemove = new HashSet<int>();
        var protectedNodes = new HashSet<int>(graph.DrainNodes) { graph.StackNode };
        var stackPos = graph.Nodes[graph.StackNode];
        for (int v = 0; v < graph.Nodes.Count; v++)
        {
            if (protectedNodes.Contains(v)) continue;
            if (PointD.Dist(graph.Nodes[v], stackPos) < 180.0 - 1e-6)
                preRemove.Add(v);
        }
        var baseGraph = preRemove.Count > 0 ? graph.Contract(preRemove) : graph;
        if (preRemove.Count > 0)
            log?.Invoke($"  预收缩：{preRemove.Count} 个靠近立管的节点不再作管件（可直线穿过）");

        int effectiveBeam = scenario.Drains.Count > 7 ? Math.Min(beamWidth, 2) : beamWidth;
        var beam = new List<State> { new() { Graph = baseGraph, Removed = new HashSet<int>(), LastJ = 0 } };
        RoutingSolution? bestSol = null;
        EvaluationResult? bestEval = null;
        RoutingGraph? bestGraph = null;
        HashSet<int>? bestRemoved = null;
        int depthFound = -1;
        int solvedCount = 0;
        int repairSeq = 0;
        bool firstSolve = true;
        var dpTraces = new List<MaskTrace>();
        var repairTraces = new List<RepairTrace>();

        for (int depth = 0; depth < maxRepairIterations && beam.Count > 0; depth++)
        {
            var nextStates = new Dictionary<string, State>();
            foreach (var st in beam)
            {
                bool recordMask = recordTrace && firstSolve;
                var solver = new SteinerRoutingSolver(st.Graph, p, recordMaskTrace: recordMask);
                var sol = solver.Solve();
                if (recordMask)
                {
                    dpTraces.AddRange(solver.MaskTraces);
                    firstSolve = false;
                }
                else
                {
                    firstSolve = false;
                }
                solvedCount++;
                if (!sol.Success)
                {
                    log?.Invoke($"  求解失败：{sol.Error}");
                    continue;
                }
                var eval = CostEvaluator.Evaluate(scenario, sol.Network, p);
                if (recordTrace)
                {
                    // 评估快照在下方统一记录
                }
                if (recordTrace)
                {
                    repairTraces.Add(new RepairTrace
                    {
                        Sequence = ++repairSeq,
                        Depth = depth,
                        Graph = st.Graph,
                        RemovedNodes = new HashSet<int>(st.Removed),
                        Network = sol.Network,
                        Evaluation = eval,
                    });
                }
                if (eval.IsFeasible)
                {
                    if (bestEval == null || eval.J < bestEval.J - 1e-9)
                    {
                        bestSol = sol;
                        bestEval = eval;
                        bestGraph = st.Graph;
                        bestRemoved = st.Removed;
                    }
                    depthFound = depth;
                    continue;
                }

                var candidates = new List<int>();
                foreach (var v in eval.InstallViolations)
                {
                    int fromG = sol.NetToGraphNode[v.FromNode];
                    int toG = sol.NetToGraphNode[v.ToNode];
                    bool fromIsDrain = sol.Network.DrainNodeIndices.Contains(v.FromNode);
                    bool toIsDrain = sol.Network.DrainNodeIndices.Contains(v.ToNode);
                    bool toIsRoot = v.ToNode == sol.Network.StackNodeIndex;
                    bool fromIsRoot = v.FromNode == sol.Network.StackNodeIndex;
                    if (!toIsRoot && !toIsDrain && !candidates.Contains(toG)) candidates.Add(toG);
                    if (!fromIsRoot && !fromIsDrain && !candidates.Contains(fromG)) candidates.Add(fromG);
                    if (candidates.Count >= 6) break;
                }
                foreach (var wv in eval.WallTurnViolations)
                {
                    int g = sol.NetToGraphNode[wv.Node];
                    bool isDrain = sol.Network.DrainNodeIndices.Contains(wv.Node);
                    bool isRoot = wv.Node == sol.Network.StackNodeIndex;
                    if (!isRoot && !isDrain && !candidates.Contains(g)) candidates.Add(g);
                    if (candidates.Count >= 6) break;
                }
                if (candidates.Count == 0 && !eval.IsFeasible)
                {
                    log?.Invoke("  当前解不可行且无结构化违规节点可收缩：" + string.Join("；", eval.Violations.Take(4)));
                }
                foreach (int node in candidates)
                {
                    if (st.Removed.Contains(node)) continue;
                    var removed = new HashSet<int>(st.Removed) { node };
                    string key = string.Join(",", removed.OrderBy(x => x));
                    if (nextStates.ContainsKey(key)) continue;
                    var childGraph = st.Graph.Contract(new HashSet<int> { node });
                    nextStates[key] = new State { Graph = childGraph, Removed = removed, LastJ = eval.J };
                }
            }

            if (depthFound >= 0)
            {
                log?.Invoke($"  修复完成：束搜索深度 {depthFound}，共求解 {solvedCount} 次，收缩节点 {bestRemoved!.Count} 个");
                break;
            }
            if (nextStates.Count == 0) break;
            beam = nextStates.Values.OrderBy(s => s.LastJ).Take(effectiveBeam).ToList();
        }

        if (bestSol == null || bestEval == null)
        {
            log?.Invoke($"  修复失败：束搜索求解 {solvedCount} 次未找到满足安装长度的可行解");
            var fail = new RoutingSolveOutcome
            {
                Solution = new RoutingSolution { Success = false, Error = "修复过程中无解" },
                Iterations = solvedCount,
                FinalGraph = baseGraph,
                BaseGraph = baseGraph,
                DpMaskTraces = dpTraces,
            };
            fail.RepairTraces.AddRange(repairTraces);
            return fail;
        }
        if (bestRemoved != null && bestRemoved.Count > 0)
        {
            foreach (var g in bestRemoved.OrderBy(x => x))
                log?.Invoke($"  修复收缩节点{g} {graph.Nodes[g]}");
        }
        foreach (var rt in repairTraces)
            if (ReferenceEquals(rt.Network, bestSol.Network)) rt.IsFinal = true;

        var outcome = new RoutingSolveOutcome
        {
            Solution = bestSol,
            Evaluation = bestEval,
            Iterations = solvedCount,
            FinalGraph = bestGraph!,
            BaseGraph = baseGraph,
            DpMaskTraces = dpTraces,
        };
        outcome.RepairTraces.AddRange(repairTraces);
        return outcome;
    }
}
