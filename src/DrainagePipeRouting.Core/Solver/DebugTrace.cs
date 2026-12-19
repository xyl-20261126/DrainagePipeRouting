using DrainagePipeRouting.Core.Cost;

namespace DrainagePipeRouting.Core.Solver;

/// <summary>DP 子集求解完成后的调试快照：子集排水点、DP 最小代价、部分最优子树、各候选节点最小代价场。</summary>
public sealed class MaskTrace
{
    public int Mask { get; init; }
    public int[] DrainIndices { get; init; } = Array.Empty<int>();
    public double BestCost { get; init; }
    public required RouteNetwork Network { get; init; }
    /// <summary>长度=候选图节点数；每个节点取 8 个方向状态的最小代价（无解=+Inf）。</summary>
    public double[] CostField { get; init; } = Array.Empty<double>();
}

/// <summary>安装长度修复过程中每次求解/评估的调试快照。</summary>
public sealed class RepairTrace
{
    public int Sequence { get; init; }
    public int Depth { get; init; }
    public required RoutingGraph Graph { get; init; }
    public HashSet<int> RemovedNodes { get; init; } = new();
    public required RouteNetwork Network { get; init; }
    public required EvaluationResult Evaluation { get; init; }
    public bool Feasible => Evaluation.InstallViolations.Count == 0;
    public bool IsFinal { get; set; }
}
