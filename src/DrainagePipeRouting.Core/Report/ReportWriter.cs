using DrainagePipeRouting.Core.Rendering;
using System.Text;
using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;

namespace DrainagePipeRouting.Core.Report;

public sealed class DrawingRunResult
{
    public string Name { get; set; } = string.Empty;
    public Scenario? Scenario { get; set; }
    public RouteNetwork? RefNet { get; set; }
    public EvaluationResult? RefEval { get; set; }
    public RouteNetwork? AlgNet { get; set; }
    public EvaluationResult? AlgEval { get; set; }
    public List<string> Notes { get; } = new();
    public int GraphNodes { get; set; }
    public int GraphEdges { get; set; }
    public double BuildSeconds { get; set; }
    public double SolveSeconds { get; set; }
    public string? Error { get; set; }
    public string SvgRelativePath { get; set; } = string.Empty;
    public double OverlapForward { get; set; }
    public double OverlapBackward { get; set; }
}

public static class ReportWriter
{
    public static (double Forward, double Backward) Coverage(RouteNetwork alg, RouteNetwork refNet, double tolMm = 100, double stepMm = 50)
    {
        double Sample(RouteNetwork a, RouteNetwork b) => CoverageOneWay(a, b, tolMm, stepMm);
        return (Sample(alg, refNet), Sample(refNet, alg));
    }

    private static double CoverageOneWay(RouteNetwork a, RouteNetwork b, double tolMm, double stepMm)
    {
        var bSegs = b.Edges.Select(e => (b.Nodes[e.NodeA].Position, b.Nodes[e.NodeB].Position)).ToList();
        if (bSegs.Count == 0) return 0;
        int total = 0, hit = 0;
        foreach (var e in a.Edges)
        {
            var pa = a.Nodes[e.NodeA].Position;
            var pb = a.Nodes[e.NodeB].Position;
            double len = PointD.Dist(pa, pb);
            int steps = Math.Max(1, (int)Math.Ceiling(len / stepMm));
            for (int i = 0; i <= steps; i++)
            {
                var pt = pa.Lerp(pb, (double)i / steps);
                total++;
                foreach (var (s1, s2) in bSegs)
                {
                    if (Geom.DistPointSegment(pt, s1, s2) <= tolMm) { hit++; break; }
                }
            }
        }
        return total == 0 ? 0 : (double)hit / total;
    }

    public static void WriteHtml(string htmlPath, List<DrawingRunResult> results, CostParameters p, double totalSeconds)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"/>");
        sb.AppendLine("<title>排水管路自动布线 · 批量对账报告</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body{font-family:'Microsoft YaHei',Segoe UI,sans-serif;margin:24px;background:#f9fafb;color:#111827}");
        sb.AppendLine("h1{font-size:22px;margin:0 0 6px}h2{font-size:17px;margin:26px 0 8px;border-left:4px solid #dc2626;padding-left:8px}");
        sb.AppendLine(".meta{color:#4b5563;font-size:13px;margin-bottom:14px}");
        sb.AppendLine("table{border-collapse:collapse;background:#fff;font-size:13px;margin:8px 0 14px;box-shadow:0 1px 2px rgba(0,0,0,.06)}");
        sb.AppendLine("th,td{border:1px solid #e5e7eb;padding:5px 10px;text-align:right;white-space:nowrap}th{background:#f3f4f6;text-align:center}");
        sb.AppendLine("td.l,th.l{text-align:left}.ok{color:#15803d;font-weight:bold}.bad{color:#b91c1c;font-weight:bold}.warn{color:#b45309}");
        sb.AppendLine("img{max-width:100%;border:1px solid #d1d5db;background:#fff}");
        sb.AppendLine("pre{background:#fff;border:1px solid #e5e7eb;padding:8px 12px;font-size:12px;white-space:pre-wrap;margin:6px 0}");
        sb.AppendLine(".note{font-size:12px;color:#4b5563}");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<h1>卫生间排水管路自动布线 · 批量对账报告</h1>");
        sb.AppendLine($"<div class=\"meta\">生成时间 {DateTime.Now:yyyy-MM-dd HH:mm:ss} ｜ 总耗时 {totalSeconds:F1}s ｜ 参数：c_p={p.Cp} 元/m，c_f={p.Cf}，w45={p.W45}，w90={p.W90}，转弯曲倍(DN50/75/100)={p.TurnMultDn50}/{p.TurnMultDn75}/{p.TurnMultDn100}，贴边={p.CEdge}（免罚 {p.HugClearanceMm}mm），KWall={p.KWall}，KShaft={p.KShaft}，KShear={p.KShear}</div>");

        // 汇总表
        sb.AppendLine("<table><tr><th class=\"l\">图纸</th><th>洁具/排水点</th><th>参考解 J</th><th>算法解 J</th><th>ΔJ(算法-参考)</th><th>参考长(mm)</th><th>算法长(mm)</th><th>参考转向(45/90)</th><th>算法转向(45/90)</th><th>参考穿墙/剪</th><th>算法穿墙/剪</th><th>算法可行性</th><th>与参考贴合度(算法→参考 / 参考→算法)</th></tr>");
        foreach (var r in results)
        {
            string refJ = r.RefEval != null ? r.RefEval.J.ToString("F2") : "-";
            string algJ = r.AlgEval != null ? r.AlgEval.J.ToString("F2") : "-";
            string dj = r.RefEval != null && r.AlgEval != null ? (r.AlgEval.J - r.RefEval.J).ToString("+0.00;-0.00;0.00") : "-";
            string refT = r.RefEval != null ? $"{r.RefEval.Turn45Count}/{r.RefEval.Turn90Count}" : "-";
            string algT = r.AlgEval != null ? $"{r.AlgEval.Turn45Count}/{r.AlgEval.Turn90Count}" : "-";
            string refC = r.RefEval != null ? $"{r.RefEval.WallCrossingCount}/{r.RefEval.ShearCrossingCount}" : "-";
            string algC = r.AlgEval != null ? $"{r.AlgEval.WallCrossingCount}/{r.AlgEval.ShearCrossingCount}" : "-";
            string feas = r.Error != null ? "<span class=bad>错误</span>" : (r.AlgEval == null ? "-" : (r.AlgEval.IsFeasible ? "<span class=ok>可行</span>" : $"<span class=bad>违规 {r.AlgEval.Violations.Count}</span>"));
            string ov = r.AlgNet != null && r.RefNet != null ? $"{r.OverlapForward:P0} / {r.OverlapBackward:P0}" : "-";
            sb.AppendLine($"<tr><td class=\"l\">{SvgRenderer.Esc(r.Name)}</td><td>{r.Scenario?.Fixtures.Count}/{r.Scenario?.Drains.Count}</td><td>{refJ}</td><td>{algJ}</td><td>{dj}</td><td>{(r.RefEval != null ? r.RefEval.LengthMm.ToString("F0") : "-")}</td><td>{(r.AlgEval != null ? r.AlgEval.LengthMm.ToString("F0") : "-")}</td><td>{refT}</td><td>{algT}</td><td>{refC}</td><td>{algC}</td><td>{feas}</td><td>{ov}</td></tr>");
        }
        sb.AppendLine("</table>");

        foreach (var r in results)
        {
            sb.AppendLine($"<h2>{SvgRenderer.Esc(r.Name)}</h2>");
            if (r.Error != null)
            {
                sb.AppendLine($"<pre class=\"bad\">错误: {SvgRenderer.Esc(r.Error)}</pre>");
                continue;
            }
            sb.AppendLine($"<div class=\"meta\">候选图节点 {r.GraphNodes} / 边 {r.GraphEdges} ｜ 构图 {r.BuildSeconds:F2}s ｜ 求解 {r.SolveSeconds:F2}s</div>");
            if (!string.IsNullOrEmpty(r.SvgRelativePath))
            {
                sb.AppendLine($"<img src=\"{SvgRenderer.Esc(r.SvgRelativePath)}\" alt=\"{SvgRenderer.Esc(r.Name)}\"/>");
            }
            sb.AppendLine("<table><tr><th class=\"l\">对象</th><th>J 合计</th><th>长度计</th><th>转向计</th><th>穿越计</th><th>贴边计</th><th>折返计</th><th>总长(mm)</th><th>45°转向</th><th>90°转向</th><th>穿普通墙</th><th>穿剪力墙</th><th>可行</th></tr>");
            void Row(string name, EvaluationResult? e)
            {
                if (e == null) return;
                sb.AppendLine($"<tr><td class=\"l\">{name}</td><td>{e.J:F2}</td><td>{e.LengthCost:F2}</td><td>{e.TurnCost:F2}</td><td>{e.CrossingCost:F2}</td><td>{e.HugCost:F2}</td><td>{e.BackCost:F2}</td><td>{e.LengthMm:F1}</td><td>{e.Turn45Count}</td><td>{e.Turn90Count}</td><td>{e.WallCrossingCount}</td><td>{e.ShearCrossingCount}</td><td>{(e.IsFeasible ? "是" : "否")}</td></tr>");
            }
            Row("图纸参考解", r.RefEval);
            Row("算法解", r.AlgEval);
            sb.AppendLine("</table>");
            foreach (var n in r.Notes)
                sb.AppendLine($"<div class=\"note {(n.StartsWith("WARN") ? "warn" : "")}\">{SvgRenderer.Esc(n)}</div>");
            if (r.RefEval != null && r.RefEval.Violations.Count > 0)
            {
                sb.AppendLine("<pre>参考解校验提示：\n" + SvgRenderer.Esc(string.Join("\n", r.RefEval.Violations)) + "</pre>");
            }
            if (r.AlgEval != null && r.AlgEval.Violations.Count > 0)
            {
                sb.AppendLine("<pre>算法解违规：\n" + SvgRenderer.Esc(string.Join("\n", r.AlgEval.Violations)) + "</pre>");
            }
        }
        sb.AppendLine("</body></html>");
        File.WriteAllText(htmlPath, sb.ToString(), new UTF8Encoding(false));
    }
}
