using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;

namespace DrainagePipeRouting.Core.Validation;

public enum IssueSeverity
{
    Error,
    Warning,
    Info,
}

public sealed class ValidationIssue
{
    public IssueSeverity Severity { get; init; }
    public string Category { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public override string ToString() => $"[{Severity}] {Category}：{Message}";
}

public sealed class ValidationReport
{
    public List<ValidationIssue> Issues { get; } = new();
    public int ErrorCount => Issues.Count(i => i.Severity == IssueSeverity.Error);
    public int WarningCount => Issues.Count(i => i.Severity == IssueSeverity.Warning);
    public int InfoCount => Issues.Count(i => i.Severity == IssueSeverity.Info);
    public bool HasIssues => ErrorCount + WarningCount > 0;

    public void Add(IssueSeverity severity, string category, string message)
        => Issues.Add(new ValidationIssue { Severity = severity, Category = category, Message = message });

    public string ToPlainText()
    {
        if (!HasIssues) return "未发现不符合约定的项。";
        return string.Join("\n", Issues.Select(i => i.ToString()));
    }
}

/// <summary>上传图纸的规则校验：标注规范、几何结构、参考管线硬约束。</summary>
public static class ScenarioValidator
{
    private static readonly HashSet<string> AllowedFixtureTypes = new() { "大便器", "台盆", "浴缸" };
    private static readonly HashSet<string> ObsoleteFixtureTypes = new() { "淋浴", "洗菜盆", "洗衣机" };

    public static ValidationReport Validate(Scenario s, CostParameters p)
    {
        var r = new ValidationReport();
        string file = s.Name;

        // 1) 解析阶段收集到的 WARN（废止图层、proxy、未闭合、非约定图元、误放多段线、排水点不在洁具内等）
        foreach (var note in s.Notes)
        {
            if (note.StartsWith("WARN:", StringComparison.Ordinal))
                r.Add(IssueSeverity.Warning, "标注/解析", note.Substring(5).Trim());
        }

        // 2) 结构必需项（错误：算法无法正常运行）
        if (s.Rooms.Count == 0)
            r.Add(IssueSeverity.Error, "场景结构", "缺少 A-ROOM 房间边界（至少 1 个闭合多段线）");
        if (!s.HasStack)
            r.Add(IssueSeverity.Error, "场景结构", "缺少 VPIPE-污水 排水立管圆（单立管，半径约 25mm）");
        if (s.Drains.Count == 0)
            r.Add(IssueSeverity.Error, "场景结构", "缺少排水点（EQUIP_污水 / EQUIP_地漏 上的块或圆）");
        if (s.Fixtures.Count == 0 && s.Drains.Count > 0)
            r.Add(IssueSeverity.Warning, "场景结构", "未发现任何 P-FIXTURE-* 洁具矩形（污水排水点将按“污水/非马桶”处理）");

        // 3) 几何约定：墙/剪力墙/洁具应为轴对齐矩形；洁具类型在约定范围
        for (int i = 0; i < s.Walls.Count; i++)
        {
            var w = s.Walls[i];
            var kind = w.Kind == WallKind.Shear ? "剪力墙 A-SHEAR" : "普通墙 A-WALL";
            if (!w.Polygon.IsAxisAlignedRectangle())
                r.Add(IssueSeverity.Warning, "几何约定", $"{kind} 第 {i + 1} 段不是轴对齐矩形（约定按轴对齐矩形表示墙厚）");
        }
        foreach (var fx in s.Fixtures)
        {
            if (!fx.Outline.IsAxisAlignedRectangle())
                r.Add(IssueSeverity.Warning, "几何约定", $"P-FIXTURE-{fx.Type} 轮廓不是轴对齐矩形（约定洁具抽象为矩形）");
            if (ObsoleteFixtureTypes.Contains(fx.Type))
                r.Add(IssueSeverity.Warning, "图层约定", $"洁具类型 P-FIXTURE-{fx.Type} 已废止，请删除");
            else if (!AllowedFixtureTypes.Contains(fx.Type))
                r.Add(IssueSeverity.Warning, "图层约定", $"洁具类型 P-FIXTURE-{fx.Type} 不在约定范围（大便器/台盆/浴缸）");
        }
        foreach (var sh in s.Shafts)
            if (!sh.IsAxisAlignedRectangle())
                r.Add(IssueSeverity.Warning, "几何约定", "A-SHAFT 管井区域不是轴对齐矩形");

        // 4) 房间内外与重复点
        foreach (var d in s.Drains)
        {
            if (s.Rooms.Count > 0 && !s.PointInRoom(d.Position, 0.5))
                r.Add(IssueSeverity.Error, "几何约定", $"排水点 #{d.Index} ({d.Position}) 不在 A-ROOM 房间范围内");
        }
        for (int i = 0; i < s.Drains.Count; i++)
            for (int j = i + 1; j < s.Drains.Count; j++)
                if (PointD.Dist(s.Drains[i].Position, s.Drains[j].Position) < 1.0)
                    r.Add(IssueSeverity.Warning, "标注约定", $"排水点 #{i} 与 #{j} 位置重合（间距 <1mm）");
        if (s.HasStack && s.Rooms.Count > 0 && !s.PointInRoom(s.StackCenter, 0.5))
            r.Add(IssueSeverity.Error, "几何约定", $"排水立管中心 ({s.StackCenter}) 不在 A-ROOM 房间范围内");
        foreach (var v in s.VentStacks)
            if (s.Rooms.Count > 0 && !s.PointInRoom(v.Center, 0.5))
                r.Add(IssueSeverity.Warning, "标注约定", $"通气立管 ({v.Center}) 不在 A-ROOM 房间范围内");

        // 5) 参考管线（PIPE-污水）：连接关系与硬约束
        if (s.RefPipes.Count == 0)
        {
            r.Add(IssueSeverity.Warning, "参考管线", "缺少 PIPE-污水 参考管线（无参考解，仅能检查组数/算法输出）");
        }
        else
        {
            var refNet = ReferenceNetworkBuilder.Build(s, out var refNotes);
            foreach (var n in refNotes)
                if (n.StartsWith("WARN:", StringComparison.Ordinal))
                    r.Add(IssueSeverity.Warning, "参考管线", n.Substring(5).Trim());
            var eval = CostEvaluator.Evaluate(s, refNet, p);
            foreach (var v in eval.Violations)
            {
                if (v.StartsWith("排水点 #", StringComparison.Ordinal) && v.Contains("未接入立管")) continue; // 已由 ReferenceNetworkBuilder 告警
                r.Add(IssueSeverity.Warning, "参考管线", "参考解不符合规则：" + v);
            }
        }

        // 6) 文件级提示（不阻断）
        if (s.Notes.Count == 0 && !r.HasIssues)
            r.Add(IssueSeverity.Info, "校验", $"图纸“{file}”解析完成，未发现不符合约定的项");
        return r;
    }
}
