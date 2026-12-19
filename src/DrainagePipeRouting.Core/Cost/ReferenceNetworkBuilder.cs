using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;

namespace DrainagePipeRouting.Core.Cost;

/// <summary>把图纸中 PIPE-污水 的参考管线吸附成可评估的管网（端点吸附到符号圆心、节点 1mm 合并）。</summary>
public static class ReferenceNetworkBuilder
{
    public const double SnapResidualTolMm = 2.0;
    public const double NodeMergeTolMm = 1.0;

    public static RouteNetwork Build(Scenario scenario, out List<string> notes)
    {
        notes = new List<string>();
        var net = new RouteNetwork();
        var symbols = new List<(PointD Pos, double Radius, string Name, int DrainIndex)>();
        foreach (var d in scenario.Drains)
            symbols.Add((d.Position, d.SymbolRadius, d.Kind == DrainKind.FloorDrain ? "地漏" : "污水", d.Index));
        if (scenario.HasStack)
            symbols.Add((scenario.StackCenter, scenario.StackRadius, "立管", -1));

        var nodeGrid = new Dictionary<(long, long), List<int>>();
        const double cell = 1.0;

        int GetOrAddNode(PointD p)
        {
            long cx = (long)Math.Floor(p.X / cell), cy = (long)Math.Floor(p.Y / cell);
            for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
            {
                if (nodeGrid.TryGetValue((cx + dx, cy + dy), out var list))
                {
                    foreach (var idx in list)
                        if (PointD.Dist(net.Nodes[idx].Position, p) <= NodeMergeTolMm) return idx;
                }
            }
            int id = net.AddNode(p);
            if (!nodeGrid.TryGetValue((cx, cy), out var l2)) nodeGrid[(cx, cy)] = l2 = new List<int>();
            l2.Add(id);
            return id;
        }

        PointD SnapEndpoint(PointD ep)
        {
            PointD best = ep;
            double bestResidual = SnapResidualTolMm + 1e-9;
            foreach (var s in symbols)
            {
                double d = PointD.Dist(ep, s.Pos);
                double residual = Math.Abs(d - s.Radius);
                if (residual <= bestResidual)
                {
                    bestResidual = residual;
                    best = s.Pos;
                }
            }
            return best;
        }

        int snapCount = 0;
        var seenEdges = new HashSet<(int, int)>();
        foreach (var seg in scenario.RefPipes)
        {
            var a = SnapEndpoint(seg.A);
            var b = SnapEndpoint(seg.B);
            if (PointD.Dist(a, seg.A) > 1e-9 || PointD.Dist(b, seg.B) > 1e-9) snapCount++;
            int na = GetOrAddNode(a);
            int nb = GetOrAddNode(b);
            if (na == nb) continue;
            var key = na < nb ? (na, nb) : (nb, na);
            if (!seenEdges.Add(key)) continue;
            net.AddEdge(na, nb);
        }
        notes.Add($"参考管网：{scenario.RefPipes.Count} 段线 → {net.Nodes.Count} 节点 / {net.Edges.Count} 边，{snapCount} 段端点吸附到符号圆心");

        // 立管节点
        if (scenario.HasStack)
        {
            int best = -1;
            double bd = 2.0;
            for (int i = 0; i < net.Nodes.Count; i++)
            {
                double d = PointD.Dist(net.Nodes[i].Position, scenario.StackCenter);
                if (d < bd) { bd = d; best = i; }
            }
            net.StackNodeIndex = best;
            if (best < 0) notes.Add("WARN: 参考管线没有连到立管圆心");
        }

        // 排水点节点
        foreach (var d in scenario.Drains)
        {
            int best = -1;
            double bd = 2.0;
            for (int i = 0; i < net.Nodes.Count; i++)
            {
                double dist = PointD.Dist(net.Nodes[i].Position, d.Position);
                if (dist < bd) { bd = dist; best = i; }
            }
            if (best >= 0)
            {
                net.DrainToNode[d.Index] = best;
                net.DrainNodeIndices.Add(best);
            }
            else
            {
                notes.Add($"WARN: 参考管线没有连到排水点 #{d.Index} ({d.Position})");
            }
        }
        return net;
    }
}
