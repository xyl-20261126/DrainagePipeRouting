using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Solver;

namespace DrainagePipeRouting.Wpf.Models;

public enum DebugStepKind
{
    Scenario,
    CandidateGraph,
    DpMask,
    Repair,
    Final,
}

public sealed class DebugStep
{
    public int Index { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DebugStepKind Kind { get; set; }
    public RouteNetwork? Network { get; set; }
    public EvaluationResult? Evaluation { get; set; }
    public double[]? CostField { get; set; }
    public int[] ActiveDrains { get; set; } = Array.Empty<int>();
    public double? DpCost { get; set; }
    public int GraphNodeCount { get; set; }
    public int GraphEdgeCount { get; set; }
    public List<int> RemovedNodes { get; set; } = new();
    public bool Feasible { get; set; } = true;
    public bool IsFinal { get; set; }
    public bool IsHeuristic { get; set; }
    public override string ToString() => Title;
}
