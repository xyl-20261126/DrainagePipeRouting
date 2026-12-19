using System.Globalization;
using System.Text;
using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;
using DrainagePipeRouting.Core.Rules;

namespace DrainagePipeRouting.Core.Rendering;

public static class SvgRenderer
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Render(
        Scenario s,
        RouteNetwork? refNet, EvaluationResult? refEval,
        RouteNetwork? algNet, EvaluationResult? algEval,
        string title)
    {
        // 计算世界范围
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Expand(PointD p)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        foreach (var r in s.Rooms) foreach (var v in r.Vertices) Expand(v);
        foreach (var w in s.Walls) foreach (var v in w.Polygon.Vertices) Expand(v);
        foreach (var f in s.Fixtures) foreach (var v in f.Outline.Vertices) Expand(v);
        foreach (var d in s.Drains) Expand(d.Position);
        if (s.HasStack) Expand(s.StackCenter);
        if (minX > maxX) { minX = minY = 0; maxX = maxY = 1000; }

        double margin = 350;
        minX -= margin; minY -= margin; maxX += margin; maxY += margin;
        double wW = maxX - minX, wH = maxY - minY;
        const double canvasW = 1180;
        const double canvasH = 860;
        double scale = Math.Min((canvasW - 40) / wW, (canvasH - 105) / wH);
        double ox = (canvasW - wW * scale) / 2;
        double oy = 30;
        double X(double x) => ox + (x - minX) * scale;
        double Y(double y) => oy + (maxY - y) * scale;
        string F(double v) => v.ToString("F2", Inv);

        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{canvasW.ToString("F0", Inv)}\" height=\"{canvasH.ToString("F0", Inv)}\" viewBox=\"0 0 {canvasW.ToString("F0", Inv)} {canvasH.ToString("F0", Inv)}\" style=\"background:#ffffff;font-family:'Microsoft YaHei',SimSun,sans-serif\">");
        sb.AppendLine($"<text x=\"20\" y=\"22\" font-size=\"16\" font-weight=\"bold\" fill=\"#111827\">{Esc(title)}</text>");

        // 房间
        foreach (var r in s.Rooms)
            AppendPoly(sb, r, X, Y, F, "#f8fafc", "#111827", 2.2, 1, null);
        // 管井
        foreach (var a in s.Shafts)
            AppendPoly(sb, a, X, Y, F, "#e5e7eb", "#6b7280", 1.2, 3, "管井");
        // 洁具
        foreach (var fx in s.Fixtures)
            AppendPoly(sb, fx.Outline, X, Y, F, "rgba(220,252,231,0.75)", "#16a34a", 1.2, 1, fx.Type);
        // 墙
        foreach (var w in s.Walls)
        {
            if (w.Kind == WallKind.Ordinary)
                AppendPoly(sb, w.Polygon, X, Y, F, "#374151", "#111827", 0.8, 1, null);
        }
        foreach (var w in s.Walls.Where(w => w.Kind == WallKind.Shear))
            AppendPoly(sb, w.Polygon, X, Y, F, "#a78bfa", "#6d28d9", 1.0, 1, null);
        // 剪力墙禁穿区
        foreach (var z in s.ForbiddenShearZones)
            AppendPoly(sb, z, X, Y, F, "rgba(220,38,38,0.35)", "#b91c1c", 1.2, 2, null);

        // 参考管线（蓝）
        if (refNet != null)
        {
            foreach (var e in refNet.Edges)
            {
                var a = refNet.Nodes[e.NodeA].Position;
                var b = refNet.Nodes[e.NodeB].Position;
                sb.AppendLine($"<line x1=\"{F(X(a.X))}\" y1=\"{F(Y(a.Y))}\" x2=\"{F(X(b.X))}\" y2=\"{F(Y(b.Y))}\" stroke=\"#2563eb\" stroke-width=\"2.4\" stroke-linecap=\"round\" opacity=\"0.85\"/>");
            }
        }

        // 算法管线（红，按管径线宽）
        if (algNet != null)
        {
            foreach (var e in algNet.Edges)
            {
                var a = algNet.Nodes[e.NodeA].Position;
                var b = algNet.Nodes[e.NodeB].Position;
                double width = e.Diameter switch
                {
                    PipeDiameter.DN100 => 4.2,
                    PipeDiameter.DN75 => 3.2,
                    PipeDiameter.DN50 => 2.2,
                    _ => 2.4,
                };
                sb.AppendLine($"<line x1=\"{F(X(a.X))}\" y1=\"{F(Y(a.Y))}\" x2=\"{F(X(b.X))}\" y2=\"{F(Y(b.Y))}\" stroke=\"#dc2626\" stroke-width=\"{width.ToString("F1", Inv)}\" stroke-linecap=\"round\" opacity=\"0.9\"/>");
            }
        }

        // 符号：排水点 / 立管
        foreach (var d in s.Drains)
        {
            double cx = X(d.Position.X), cy = Y(d.Position.Y);
            double rr = Math.Max(4, d.SymbolRadius * scale);
            string col = d.Kind == DrainKind.FloorDrain ? "#0891b2" : "#1d4ed8";
            sb.AppendLine($"<circle cx=\"{F(cx)}\" cy=\"{F(cy)}\" r=\"{F(rr)}\" fill=\"rgba(255,255,255,0.6)\" stroke=\"{col}\" stroke-width=\"2\"/>");
            sb.AppendLine($"<text x=\"{F(cx + rr + 2)}\" y=\"{F(cy - rr - 2)}\" font-size=\"10\" fill=\"#1f2937\">D{d.Index}:{Esc(d.FixtureType)}</text>");
        }
        if (s.HasStack)
        {
            double cx = X(s.StackCenter.X), cy = Y(s.StackCenter.Y);
            double rr = Math.Max(5, s.StackRadius * scale);
            sb.AppendLine($"<circle cx=\"{F(cx)}\" cy=\"{F(cy)}\" r=\"{F(rr)}\" fill=\"#ddd6fe\" stroke=\"#6d28d9\" stroke-width=\"2.4\"/>");
            sb.AppendLine($"<text x=\"{F(cx + rr + 3)}\" y=\"{F(cy + 10)}\" font-size=\"10\" fill=\"#4c1d95\">立管</text>");
        }
        foreach (var vent in s.VentStacks)
        {
            double cx = X(vent.Center.X), cy = Y(vent.Center.Y);
            double rr = Math.Max(5, vent.Radius * scale);
            sb.AppendLine($"<circle cx=\"{F(cx)}\" cy=\"{F(cy)}\" r=\"{F(rr)}\" fill=\"#fee2e2\" stroke=\"#b91c1c\" stroke-width=\"2\"/>");
            sb.AppendLine($"<line x1=\"{F(cx - rr)}\" y1=\"{F(cy - rr)}\" x2=\"{F(cx + rr)}\" y2=\"{F(cy + rr)}\" stroke=\"#b91c1c\" stroke-width=\"1.4\"/>");
            sb.AppendLine($"<line x1=\"{F(cx - rr)}\" y1=\"{F(cy + rr)}\" x2=\"{F(cx + rr)}\" y2=\"{F(cy - rr)}\" stroke=\"#b91c1c\" stroke-width=\"1.4\"/>");
            sb.AppendLine($"<text x=\"{F(cx + rr + 3)}\" y=\"{F(cy - rr - 2)}\" font-size=\"10\" fill=\"#7f1d1d\">通气立管(禁穿)</text>");
        }

        // 图例
        double lx = canvasW - 210, ly = 36;
        sb.AppendLine($"<g transform=\"translate({lx.ToString("F0", Inv)},{ly.ToString("F0", Inv)})\">");
        sb.AppendLine("<rect x=\"0\" y=\"0\" width=\"196\" height=\"168\" fill=\"rgba(255,255,255,0.92)\" stroke=\"#d1d5db\" rx=\"4\"/>");
        void Leg(int idx, string color, string label, bool line = true, bool dash = false)
        {
            double y = 14 + idx * 18;
            if (line)
                sb.AppendLine($"<line x1=\"10\" y1=\"{y - 3}\" x2=\"34\" y2=\"{y - 3}\" stroke=\"{color}\" stroke-width=\"3\" {(dash ? "stroke-dasharray=\"4 3\"" : "")}/>");
            else
                sb.AppendLine($"<rect x=\"10\" y=\"{y - 10}\" width=\"18\" height=\"12\" fill=\"{color}\" stroke=\"#333\" stroke-width=\"0.6\"/>");
            sb.AppendLine($"<text x=\"42\" y=\"{y + 1}\" font-size=\"11\" fill=\"#111827\">{Esc(label)}</text>");
        }
        Leg(0, "#374151", "普通墙（可穿·按次）", false);
        Leg(1, "#a78bfa", "剪力墙（可穿·按次）", false);
        Leg(2, "#dc2626", "剪力墙禁穿区 200mm", false);
        Leg(3, "#16a34a", "洁具", false);
        Leg(4, "#2563eb", "参考管线（图纸）");
        Leg(5, "#dc2626", "算法管线（按管径线宽）");
        Leg(6, "#b91c1c", "通气立管（禁穿）", false);
        sb.AppendLine("</g>");

        // 底部指标（分两行）
        if (refEval != null)
            sb.AppendLine($"<text x=\"20\" y=\"{F(canvasH - 26)}\" font-size=\"12\" fill=\"#1d4ed8\">参考：J={refEval.J:F2} 长={refEval.LengthMm / 1000:F2}m 转45°={refEval.Turn45Count} 转90°={refEval.Turn90Count} 穿墙={refEval.WallCrossingCount} 穿剪={refEval.ShearCrossingCount} 贴边={refEval.HugCost:F2} {(refEval.IsFeasible ? "可行" : "违规:" + refEval.Violations.Count)}</text>");
        if (algEval != null)
            sb.AppendLine($"<text x=\"20\" y=\"{F(canvasH - 9)}\" font-size=\"12\" fill=\"#b91c1c\">算法：{(algEval.TreeValid ? "" : "结构无效 ")}J={algEval.J:F2} 长={algEval.LengthMm / 1000:F2}m 转45°={algEval.Turn45Count} 转90°={algEval.Turn90Count} 穿墙={algEval.WallCrossingCount} 穿剪={algEval.ShearCrossingCount} 贴边={algEval.HugCost:F2} {(algEval.IsFeasible ? "可行" : "违规:" + algEval.Violations.Count)}</text>");
        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    private static void AppendPoly(StringBuilder sb, Polygon p, Func<double, double> X, Func<double, double> Y, Func<double, string> F,
        string fill, string stroke, double strokeWidth, int dash, string? label)
    {
        sb.Append("<polygon points=\"");
        for (int i = 0; i < p.Vertices.Count; i++)
        {
            var v = p.Vertices[i];
            if (i > 0) sb.Append(' ');
            sb.Append(F(X(v.X))).Append(',').Append(F(Y(v.Y)));
        }
        sb.Append($"\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{strokeWidth.ToString("F1", Inv)}\"");
        if (dash > 0) sb.Append($" stroke-dasharray=\"{dash * 2} {dash * 2}\"");
        sb.AppendLine("/>");
        if (!string.IsNullOrEmpty(label))
        {
            var c = p.Bounds.Center;
            sb.AppendLine($"<text x=\"{F(X(c.X))}\" y=\"{F(Y(c.Y) + 4)}\" font-size=\"11\" text-anchor=\"middle\" fill=\"#14532d\">{Esc(label)}</text>");
        }
    }

    public static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
