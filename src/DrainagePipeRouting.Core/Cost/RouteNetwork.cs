using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Rules;

namespace DrainagePipeRouting.Core.Cost;

public sealed class NetworkNode
{
    public int Id { get; init; }
    public PointD Position { get; init; }
}

public sealed class NetworkEdge
{
    public int Id { get; init; }
    public int NodeA { get; init; }
    public int NodeB { get; init; }
    public double LengthMm { get; set; }
    public PipeDiameter? Diameter { get; set; }
    public List<CrossingEvent> Crossings { get; set; } = new();
}

public sealed class RouteNetwork
{
    public List<NetworkNode> Nodes { get; } = new();
    public List<NetworkEdge> Edges { get; } = new();
    public int StackNodeIndex { get; set; } = -1;
    /// <summary>洁具排水点索引 → 管网节点索引。</summary>
    public Dictionary<int, int> DrainToNode { get; } = new();
    /// <summary>节点是否为排水点（用于保留节点类型信息）。</summary>
    public HashSet<int> DrainNodeIndices { get; } = new();

    public int AddNode(PointD p)
    {
        int id = Nodes.Count;
        Nodes.Add(new NetworkNode { Id = id, Position = p });
        return id;
    }

    public int AddEdge(int a, int b)
    {
        int id = Edges.Count;
        Edges.Add(new NetworkEdge
        {
            Id = id,
            NodeA = a,
            NodeB = b,
            LengthMm = PointD.Dist(Nodes[a].Position, Nodes[b].Position),
        });
        return id;
    }
}
