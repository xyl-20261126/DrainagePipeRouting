using DrainagePipeRouting.Core.Model;
using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Rules;

namespace DrainagePipeRouting.Core.Cost;

public sealed class CompressedSegment
{
    public int FromNode { get; init; }
    public int ToNode { get; init; }
    public PointD From { get; init; }
    public PointD To { get; init; }
    public double LengthMm { get; init; }
    public PipeDiameter? Diameter { get; init; }
}

/// <summary>把管网压缩为“管件到管件”的直管段列表（去掉无转弯的度-2直通节点），便于诊断与展示。</summary>
public static class NetworkCompressor
{
    public static List<CompressedSegment> Compress(Scenario scenario, RouteNetwork net, CostParameters p)
    {
        var result = new List<CompressedSegment>();
        int n = net.Nodes.Count;
        int root = net.StackNodeIndex;
        if (root < 0) return result;

        var adj = new List<(int Edge, int Other)>[n];
        for (int i = 0; i < n; i++) adj[i] = new();
        foreach (var e in net.Edges)
        {
            adj[e.NodeA].Add((e.Id, e.NodeB));
            adj[e.NodeB].Add((e.Id, e.NodeA));
        }
        var parentNode = Enumerable.Repeat(-1, n).ToArray();
        var parentEdge = Enumerable.Repeat(-1, n).ToArray();
        var visited = new bool[n];
        var order = new List<int>();
        var stack = new Stack<int>();
        stack.Push(root);
        visited[root] = true;
        while (stack.Count > 0)
        {
            int v = stack.Pop();
            order.Add(v);
            foreach (var (ei, u) in adj[v])
            {
                if (u == parentNode[v] || visited[u]) continue;
                visited[u] = true;
                parentNode[u] = v;
                parentEdge[u] = ei;
                stack.Push(u);
            }
        }
        var children = new List<int>[n];
        for (int i = 0; i < n; i++) children[i] = new();
        for (int v = 0; v < n; v++)
            if (v != root && parentNode[v] >= 0) children[parentNode[v]].Add(v);

        var isDrain = net.DrainNodeIndices;
        int Heading(int from, int to) => HeadingUtil.HeadingOf(net.Nodes[to].Position - net.Nodes[from].Position, p.AngleToleranceDeg);

        bool IsReal(int v)
        {
            if (v == root) return true;
            if (isDrain.Contains(v)) return true;
            if (children[v].Count != 1) return true;
            if (parentNode[v] < 0) return true;
            int hp = Heading(v, parentNode[v]);
            int hc = Heading(children[v][0], v);
            return hp < 0 || hc < 0 || hp != hc;
        }

        for (int v = 0; v < n; v++)
        {
            if (!visited[v]) continue;
            if (v == root) continue;
            if (isDrain.Contains(v))
            {
                // 排水点（叶子或线上源）也在下方统一列出
            }
            if (!IsReal(v)) continue;
            double acc = 0;
            int cur = v;
            int guard = 0;
            while (cur != root && guard++ <= n)
            {
                int ei = parentEdge[cur];
                if (ei < 0) break;
                acc += net.Edges[ei].LengthMm;
                int up = parentNode[cur];
                if (up == root || IsReal(up))
                {
                    result.Add(new CompressedSegment
                    {
                        FromNode = v,
                        ToNode = up,
                        From = net.Nodes[v].Position,
                        To = net.Nodes[up].Position,
                        LengthMm = acc,
                        Diameter = net.Edges[parentEdge[v]].Diameter,
                    });
                    break;
                }
                cur = up;
            }
        }
        return result;
    }
}
