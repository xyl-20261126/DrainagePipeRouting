using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Geometry;
using DrainagePipeRouting.Core.Model;
using DrainagePipeRouting.Core.Rules;
using DrainagePipeRouting.Core.Solver;
using DrainagePipeRouting.Wpf.Models;

namespace DrainagePipeRouting.Wpf;

public sealed class SceneCanvas : FrameworkElement
{
    private static readonly Typeface Face = new("Microsoft YaHei");
    private static readonly Brush Bg = Freeze(new SolidColorBrush(Color.FromRgb(248, 250, 252)));
    private static readonly Brush RoomFill = Freeze(new SolidColorBrush(Color.FromRgb(255, 255, 255)));
    private static readonly Brush WallFill = Freeze(new SolidColorBrush(Color.FromRgb(55, 65, 81)));
    private static readonly Brush ShearFill = Freeze(new SolidColorBrush(Color.FromRgb(167, 139, 250)));
    private static readonly Brush ShaftFill = Freeze(new SolidColorBrush(Color.FromRgb(229, 231, 235)));
    private static readonly Brush FixtureFill = Freeze(new SolidColorBrush(Color.FromArgb(190, 220, 252, 231)));
    private static readonly Brush ForbiddenFill = Freeze(new SolidColorBrush(Color.FromArgb(95, 220, 38, 38)));
    private static readonly Brush VentFill = Freeze(new SolidColorBrush(Color.FromRgb(254, 226, 226)));
    private static readonly Brush StackFill = Freeze(new SolidColorBrush(Color.FromRgb(221, 214, 254)));
    private static readonly Pen RoomPen = FreezePen(0x11, 0x18, 0x27, 2.0);
    private static readonly Pen WallPen = FreezePen(0x11, 0x18, 0x27, 0.6);
    private static readonly Pen ShearPen = FreezePen(0x6D, 0x28, 0xD9, 0.8);
    private static readonly Pen FixturePen = FreezePen(0x16, 0xA3, 0x4A, 1.2);
    private static readonly Pen ShaftPen = FreezePen(0x6B, 0x72, 0x80, 1.2, dashed: true);
    private static readonly Pen ForbiddenPen = FreezePen(0xB9, 0x1C, 0x1C, 1.0, dashed: true);
    private static readonly Pen RefPen = FreezePen(0x25, 0x63, 0xEB, 2.2);
    private static readonly Pen GraphPen = FreezePen(0x94, 0xA3, 0xB8, 0.9, alpha: 120);
    private static readonly Pen DpPen = FreezePen(0xEA, 0x58, 0x0C, 2.8);
    private static readonly Pen AlgPen = FreezePen(0xDC, 0x26, 0x26, 3.2);
    private static readonly Pen DrainSewagePen = FreezePen(0x1D, 0x4E, 0xD8, 2.0);
    private static readonly Pen DrainFloorPen = FreezePen(0x08, 0x91, 0xB2, 2.0);
    private static readonly Pen StackPen = FreezePen(0x6D, 0x28, 0xD9, 2.2);
    private static readonly Pen VentPen = FreezePen(0xB9, 0x1C, 0x1C, 2.0);
    private static readonly Pen RemovedPen = FreezePen(0x4B, 0x55, 0x63, 2.0);
    private static readonly Pen ActivePen = FreezePen(0xF5, 0x9E, 0x0B, 3.0);
    private static readonly Brush TextDark = Freeze(new SolidColorBrush(Color.FromRgb(17, 24, 39)));
    private static readonly Brush TextMuted = Freeze(new SolidColorBrush(Color.FromRgb(75, 85, 99)));
    private static readonly Brush ActiveFill = Freeze(new SolidColorBrush(Color.FromArgb(70, 245, 158, 11)));

    private Scenario? _scenario;
    private RoutingGraph? _graph;
    private RouteNetwork? _refNet;
    private DebugStep? _step;
    private CostParameters _p = new();

    private double _scale = 1.0;
    private double _centerX;
    private double _centerY;
    private bool _fitPending;
    private Point _dragStart;
    private bool _dragging;

    public bool ShowGraph { get; set; }
    public bool ShowHeatmap { get; set; } = true;
    public bool ShowReference { get; set; } = true;
    public bool ShowLabels { get; set; } = true;
    public bool ShowForbidden { get; set; } = true;

    public SceneCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        MouseWheel += OnMouseWheel;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        MouseRightButtonDown += (_, e) => { Fit(); e.Handled = true; };
        SizeChanged += (_, _) => { if (_scenario != null) _fitPending = true; };
    }

    public void SetScene(Scenario scenario, RoutingGraph? graph, RouteNetwork? refNet, CostParameters p)
    {
        _scenario = scenario;
        _graph = graph;
        _refNet = refNet;
        _p = p;
        _fitPending = true;
        InvalidateVisual();
    }

    public void SetStep(DebugStep? step)
    {
        _step = step;
        InvalidateVisual();
    }

    public void Refresh() => InvalidateVisual();

    public void Fit()
    {
        if (_scenario == null) return;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Expand(PointD pt)
        {
            if (pt.X < minX) minX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y > maxY) maxY = pt.Y;
        }
        foreach (var r in _scenario.Rooms) foreach (var v in r.Vertices) Expand(v);
        foreach (var w in _scenario.Walls) foreach (var v in w.Polygon.Vertices) Expand(v);
        foreach (var f in _scenario.Fixtures) foreach (var v in f.Outline.Vertices) Expand(v);
        foreach (var d in _scenario.Drains) Expand(d.Position);
        if (_scenario.HasStack) Expand(_scenario.StackCenter);
        if (minX > maxX) { minX = minY = 0; maxX = maxY = 1000; }
        double worldW = Math.Max(1, maxX - minX), worldH = Math.Max(1, maxY - minY);
        double cw = Math.Max(50, ActualWidth), ch = Math.Max(50, ActualHeight);
        _centerX = (minX + maxX) / 2;
        _centerY = (minY + maxY) / 2;
        _scale = Math.Min((cw - 60) / worldW, (ch - 60) / worldH);
        _scale = Math.Clamp(_scale, 0.02, 200);
        _fitPending = false;
        InvalidateVisual();
    }

    private Point ToScreen(PointD p) => new((p.X - _centerX) * _scale + ActualWidth / 2, ActualHeight / 2 - (p.Y - _centerY) * _scale);

    private PointD ToWorld(Point p) => new(_centerX + (p.X - ActualWidth / 2) / _scale, _centerY - (p.Y - ActualHeight / 2) / _scale);

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_scenario == null) return;
        var pos = e.GetPosition(this);
        var worldBefore = ToWorld(pos);
        double factor = e.Delta > 0 ? 1.15 : 1 / 1.15;
        _scale = Math.Clamp(_scale * factor, 0.01, 500);
        _centerX = worldBefore.X - (pos.X - ActualWidth / 2) / _scale;
        _centerY = worldBefore.Y - (pos.Y - ActualHeight / 2) / _scale;
        InvalidateVisual();
        e.Handled = true;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragging = true;
        CaptureMouse();
        Cursor = Cursors.SizeAll;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var pos = e.GetPosition(this);
        double dx = pos.X - _dragStart.X, dy = pos.Y - _dragStart.Y;
        _centerX -= dx / _scale;
        _centerY += dy / _scale;
        _dragStart = pos;
        InvalidateVisual();
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Bg, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_scenario == null)
        {
            DrawText(dc, "请在左上角选择一张图纸（drawings），自动解析并求解后即可逐步调试。", new Point(20, 20), 14, TextMuted);
            return;
        }
        if (_fitPending && ActualWidth > 20) Fit();

        // 房间
        foreach (var r in _scenario.Rooms)
            DrawPoly(dc, r, RoomFill, RoomPen);
        // 管井
        foreach (var sh in _scenario.Shafts)
        {
            DrawPoly(dc, sh, ShaftFill, ShaftPen);
            if (ShowLabels) DrawPolyLabel(dc, sh, "管井", TextMuted, 10);
        }
        // 洁具
        foreach (var fx in _scenario.Fixtures)
        {
            DrawPoly(dc, fx.Outline, FixtureFill, FixturePen);
            if (ShowLabels) DrawPolyLabel(dc, fx.Outline, fx.Type, Freeze(new SolidColorBrush(Color.FromRgb(20, 83, 45))), 11);
        }
        // 墙
        foreach (var w in _scenario.Walls)
        {
            if (w.Kind == WallKind.Ordinary)
                DrawPoly(dc, w.Polygon, WallFill, WallPen);
            else
                DrawPoly(dc, w.Polygon, ShearFill, ShearPen);
        }
        if (ShowForbidden)
        {
            foreach (var z in _scenario.ForbiddenShearZones)
                DrawPoly(dc, z, ForbiddenFill, ForbiddenPen);
        }

        // 候选图
        if (ShowGraph && _graph != null)
        {
            foreach (var e in _graph.Edges)
            {
                var a = ToScreen(_graph.Nodes[e.NodeA]);
                var b = ToScreen(_graph.Nodes[e.NodeB]);
                dc.DrawLine(GraphPen, a, b);
            }
        }

        // DP 代价场热力图
        if (ShowHeatmap && _step?.CostField is { Length: > 0 } && _graph != null)
            DrawHeatmap(dc);

        // 参考管线
        if (ShowReference && _refNet != null)
        {
            foreach (var e in _refNet.Edges)
                dc.DrawLine(RefPen, ToScreen(_refNet.Nodes[e.NodeA].Position), ToScreen(_refNet.Nodes[e.NodeB].Position));
        }

        // 当前步骤管网
        if (_step?.Network != null)
        {
            bool dpPartial = _step.Kind == DebugStepKind.DpMask;
            foreach (var e in _step.Network.Edges)
            {
                var pen = dpPartial ? DpPen : AlgPen;
                double width = pen.Thickness;
                if (!dpPartial)
                {
                    width = e.Diameter switch
                    {
                        PipeDiameter.DN100 => 4.4,
                        PipeDiameter.DN75 => 3.4,
                        PipeDiameter.DN50 => 2.4,
                        _ => 3.2,
                    };
                }
                var p = new Pen(pen.Brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                p.Freeze();
                dc.DrawLine(p, ToScreen(_step.Network.Nodes[e.NodeA].Position), ToScreen(_step.Network.Nodes[e.NodeB].Position));
            }
        }

        // 修复收缩掉的节点
        if (_step != null && _step.RemovedNodes.Count > 0 && _graph != null)
        {
            foreach (int idx in _step.RemovedNodes)
            {
                if (idx < 0 || idx >= _graph.Nodes.Count) continue;
                var p = ToScreen(_graph.Nodes[idx]);
                dc.DrawEllipse(null, RemovedPen, p, 5, 5);
                dc.DrawLine(RemovedPen, new Point(p.X - 4, p.Y - 4), new Point(p.X + 4, p.Y + 4));
                dc.DrawLine(RemovedPen, new Point(p.X - 4, p.Y + 4), new Point(p.X + 4, p.Y - 4));
            }
        }

        // 排水点
        var active = _step?.ActiveDrains ?? Array.Empty<int>();
        foreach (var d in _scenario.Drains)
        {
            var c = ToScreen(d.Position);
            double r = Math.Max(5, d.SymbolRadius * _scale);
            bool isActive = active.Contains(d.Index);
            var pen = d.Kind == DrainKind.FloorDrain ? DrainFloorPen : DrainSewagePen;
            if (isActive)
            {
                dc.DrawEllipse(ActiveFill, null, c, r + 4, r + 4);
                dc.DrawEllipse(null, ActivePen, c, r + 4, r + 4);
            }
            dc.DrawEllipse(Brushes.White, pen, c, r, r);
            if (ShowLabels)
                DrawText(dc, $"D{d.Index}:{d.FixtureType}", new Point(c.X + r + 3, c.Y - r - 14), 10.5, TextDark);
        }
        // 排水立管
        if (_scenario.HasStack)
        {
            var c = ToScreen(_scenario.StackCenter);
            double r = Math.Max(6, _scenario.StackRadius * _scale);
            dc.DrawEllipse(StackFill, StackPen, c, r, r);
            if (ShowLabels) DrawText(dc, "立管", new Point(c.X + r + 3, c.Y - 6), 10.5, Freeze(new SolidColorBrush(Color.FromRgb(76, 29, 149))));
        }
        // 通气管
        foreach (var vent in _scenario.VentStacks)
        {
            var c = ToScreen(vent.Center);
            double r = Math.Max(5, vent.Radius * _scale);
            dc.DrawEllipse(VentFill, VentPen, c, r, r);
            dc.DrawLine(VentPen, new Point(c.X - r * 0.7, c.Y - r * 0.7), new Point(c.X + r * 0.7, c.Y + r * 0.7));
            dc.DrawLine(VentPen, new Point(c.X - r * 0.7, c.Y + r * 0.7), new Point(c.X + r * 0.7, c.Y - r * 0.7));
            if (ShowLabels) DrawText(dc, "通气立管(禁穿)", new Point(c.X + r + 3, c.Y - 14), 10, Freeze(new SolidColorBrush(Color.FromRgb(127, 29, 29))));
        }

        DrawLegend(dc);
        if (_step?.CostField is { Length: > 0 } && ShowHeatmap)
            DrawHeatLegend(dc);
    }

    private void DrawHeatmap(DrawingContext dc)
    {
        var field = _step!.CostField!;
        double min = double.MaxValue, max = double.MinValue;
        foreach (double v in field)
        {
            if (double.IsPositiveInfinity(v) || double.IsNaN(v)) continue;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        if (max <= min) return;
        for (int i = 0; i < field.Length && i < _graph!.Nodes.Count; i++)
        {
            double v = field[i];
            if (double.IsPositiveInfinity(v) || double.IsNaN(v)) continue;
            double t = (v - min) / (max - min);
            var color = HeatColor(t);
            var brush = new SolidColorBrush(Color.FromArgb(165, color.R, color.G, color.B));
            brush.Freeze();
            var p = ToScreen(_graph.Nodes[i]);
            if (p.X < -20 || p.Y < -20 || p.X > ActualWidth + 20 || p.Y > ActualHeight + 20) continue;
            dc.DrawEllipse(brush, null, p, 5, 5);
        }
    }

    private static Color HeatColor(double t)
    {
        // 蓝 -> 青 -> 绿 -> 黄 -> 红
        t = Math.Clamp(t, 0, 1);
        (double, double, double)[] stops =
        {
            (37, 99, 235), (6, 182, 212), (34, 197, 94), (250, 204, 21), (220, 38, 38)
        };
        double x = t * (stops.Length - 1);
        int i = Math.Min((int)x, stops.Length - 2);
        double f = x - i;
        byte R = (byte)(stops[i].Item1 + (stops[i + 1].Item1 - stops[i].Item1) * f);
        byte G = (byte)(stops[i].Item2 + (stops[i + 1].Item2 - stops[i].Item2) * f);
        byte B = (byte)(stops[i].Item3 + (stops[i + 1].Item3 - stops[i].Item3) * f);
        return Color.FromRgb(R, G, B);
    }

    private void DrawHeatLegend(DrawingContext dc)
    {
        int x = (int)(ActualWidth - 310), y = 14;
        dc.DrawRoundedRectangle(Freeze(new SolidColorBrush(Color.FromArgb(235, 255, 255, 255))), new Pen(Brushes.LightGray, 1), new Rect(x - 8, y - 6, 292, 30), 4, 4);
        for (int i = 0; i < 180; i++)
        {
            var c = HeatColor(i / 179.0);
            dc.DrawRectangle(Freeze(new SolidColorBrush(c)), null, new Rect(x + i, y + 2, 1, 10));
        }
        DrawText(dc, "DP 代价场：低", new Point(x, y + 13), 10, TextMuted);
        DrawText(dc, "高", new Point(x + 160, y + 13), 10, TextMuted);
    }

    private void DrawLegend(DrawingContext dc)
    {
        string[] items = ShowGraph
            ? new[] { "红=算法树", "橙=DP子集树", "蓝=参考管线", "灰=候选图", "X=收缩节点" }
            : new[] { "红=算法树", "橙=DP子集树", "蓝=参考管线", "×=收缩节点" };
        double w = 138, h = 14 + items.Length * 16;
        double x = 12, y = 12;
        dc.DrawRoundedRectangle(Freeze(new SolidColorBrush(Color.FromArgb(225, 255, 255, 255))), new Pen(Brushes.LightGray, 1), new Rect(x, y, w, h), 4, 4);
        for (int i = 0; i < items.Length; i++)
            DrawText(dc, items[i], new Point(x + 8, y + 4 + i * 16), 10.5, TextDark);
    }

    private void DrawPoly(DrawingContext dc, Polygon poly, Brush? fill, Pen pen)
    {
        if (poly.Vertices.Count < 3) return;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            var p0 = ToScreen(poly.Vertices[0]);
            g.BeginFigure(p0, fill != null, true);
            for (int i = 1; i < poly.Vertices.Count; i++)
                g.LineTo(ToScreen(poly.Vertices[i]), true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(fill, pen, geo);
    }

    private void DrawPolyLabel(DrawingContext dc, Polygon poly, string text, Brush brush, double size)
    {
        var c = ToScreen(poly.Bounds.Center);
        DrawCenteredText(dc, text, c, size, brush);
    }

    private void DrawText(DrawingContext dc, string text, Point pos, double size, Brush brush)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, pos);
    }

    private void DrawCenteredText(DrawingContext dc, string text, Point center, double size, Brush brush)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
    }

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    private static Pen FreezePen(byte r, byte g, byte b, double thickness, bool dashed = false, byte alpha = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        if (dashed) pen.DashStyle = new DashStyle(new double[] { 4, 3 }, 0);
        pen.Freeze();
        return pen;
    }
}
