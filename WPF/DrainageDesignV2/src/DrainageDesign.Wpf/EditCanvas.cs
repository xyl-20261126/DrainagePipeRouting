using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DrainageDesign.Core.Cost;
using DrainageDesign.Core.Geometry;
using DrainageDesign.Core.Model;
using DrainageDesign.Core.Rules;
using DrainageDesign.Core.Solver;

namespace DrainageDesign.Wpf;

/// <summary>新增图纸子页面的交互画布：场景绘制 + 候选图显示 + 路径修正绘制 + 缩放/平移。</summary>
public sealed class EditCanvas : FrameworkElement
{
    private static readonly Typeface Face = new("Microsoft YaHei");
    private static readonly Brush Bg = Fr(new SolidColorBrush(Color.FromRgb(248, 250, 252)));
    private static readonly Brush RoomFill = Brushes.White;
    private static readonly Brush WallFill = Fr(new SolidColorBrush(Color.FromRgb(55, 65, 81)));
    private static readonly Brush ShearFill = Fr(new SolidColorBrush(Color.FromRgb(167, 139, 250)));
    private static readonly Brush ShaftFill = Fr(new SolidColorBrush(Color.FromRgb(229, 231, 235)));
    private static readonly Brush FixtureFill = Fr(new SolidColorBrush(Color.FromArgb(190, 220, 252, 231)));
    private static readonly Brush ForbiddenFill = Fr(new SolidColorBrush(Color.FromArgb(95, 220, 38, 38)));
    private static readonly Brush VentFill = Fr(new SolidColorBrush(Color.FromRgb(254, 226, 226)));
    private static readonly Brush StackFill = Fr(new SolidColorBrush(Color.FromRgb(221, 214, 254)));
    private static readonly Brush TextDark = Fr(new SolidColorBrush(Color.FromRgb(17, 24, 39)));
    private static readonly Brush TextMuted = Fr(new SolidColorBrush(Color.FromRgb(75, 85, 99)));
    private static readonly Pen RoomPen = Pn(0x11, 0x18, 0x27, 2.0);
    private static readonly Pen WallPen = Pn(0x11, 0x18, 0x27, 0.6);
    private static readonly Pen ShearPen = Pn(0x6D, 0x28, 0xD9, 0.8);
    private static readonly Pen FixturePen = Pn(0x16, 0xA3, 0x4A, 1.2);
    private static readonly Pen ShaftPen = Pn(0x6B, 0x72, 0x80, 1.2, true);
    private static readonly Pen ForbiddenPen = Pn(0xB9, 0x1C, 0x1C, 1.0, true);
    private static readonly Pen GraphPen = Pn(0x94, 0xA3, 0xB8, 0.9, false, 130);
    private static readonly Pen HoverPen = Pn(0xF5, 0x9E, 0x0B, 2.6);
    private static readonly Pen AlgPen = Pn(0xDC, 0x26, 0x26, 2.8);
    private static readonly Pen CorrectedPen = Pn(0x05, 0x96, 0x69, 4.0);
    private static readonly Pen PreviewPen = Pn(0xEA, 0x58, 0x0C, 1.8, true);
    private static readonly Pen DrainSewagePen = Pn(0x1D, 0x4E, 0xD8, 2.0);
    private static readonly Pen DrainFloorPen = Pn(0x08, 0x91, 0xB2, 2.0);
    private static readonly Pen StackPen = Pn(0x6D, 0x28, 0xD9, 2.2);
    private static readonly Pen VentPen = Pn(0xB9, 0x1C, 0x1C, 2.0);
    private const double GridStep = 10.0;
    private static readonly Pen GridPenA = Pn(0xB8, 0xCF, 0xE6, 0.8);
    private static readonly Pen GridPenB = Pn(0xE8, 0xD5, 0xBB, 0.8);
    private static readonly Brush LabelBg = Fr(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)));

    public Scenario? Scenario { get; set; }
    public RoutingGraph? Graph { get; set; }
    public RouteNetwork? AlgorithmNet { get; set; }
    public RouteNetwork? CorrectedNet { get; set; }
    public bool ShowGraph { get; set; } = true;
    public bool LeftPanEnabled { get; set; } = true;
    public List<PointD> PreviewPolyline { get; set; } = new();
    public Polygon? PreviewRect { get; set; }
    public int? HoverEdgeId { get; set; }

    public event Action<PointD>? WorldLeftDown;
    public event Action<PointD>? WorldLeftMove;
    public event Action<PointD>? WorldLeftUp;
    public event Action<PointD>? WorldRightDown;
    public event Action<PointD>? WorldHover;

    private double _scale = 1;
    private double _cx, _cy;
    private bool _fitPending = true;
    private bool _leftDown, _leftPan;
    private bool _midPan;
    private Point _lastMouse;

    public EditCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        MouseWheel += (_, e) =>
        {
            var pos = e.GetPosition(this);
            var wb = ToWorld(pos);
            _scale = Math.Clamp(_scale * (e.Delta > 0 ? 1.15 : 1 / 1.15), 0.01, 500);
            _cx = wb.X - (pos.X - ActualWidth / 2) / _scale;
            _cy = wb.Y - (pos.Y - ActualHeight / 2) / _scale;
            InvalidateVisual();
            e.Handled = true;
        };
        MouseLeftButtonDown += (_, e) =>
        {
            var pos = e.GetPosition(this);
            _lastMouse = pos;
            if (LeftPanEnabled)
            {
                _leftPan = true;
                CaptureMouse();
                Cursor = Cursors.SizeAll;
            }
            else
            {
                _leftDown = true;
                CaptureMouse();
                WorldLeftDown?.Invoke(ToWorld(pos));
            }
            e.Handled = true;
        };
        MouseMove += (_, e) =>
        {
            var pos = e.GetPosition(this);
            if (_leftPan || _midPan)
            {
                _cx -= (pos.X - _lastMouse.X) / _scale;
                _cy += (pos.Y - _lastMouse.Y) / _scale;
                _lastMouse = pos;
                InvalidateVisual();
                return;
            }
            var w = ToWorld(pos);
            WorldHover?.Invoke(w);
            if (_leftDown) WorldLeftMove?.Invoke(w);
        };
        MouseLeftButtonUp += (_, e) =>
        {
            var pos = e.GetPosition(this);
            if (_leftPan)
            {
                _leftPan = false;
                ReleaseMouseCapture();
                Cursor = Cursors.Arrow;
            }
            else if (_leftDown)
            {
                _leftDown = false;
                ReleaseMouseCapture();
                WorldLeftUp?.Invoke(ToWorld(pos));
            }
        };
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                _midPan = true;
                _lastMouse = e.GetPosition(this);
                CaptureMouse();
                Cursor = Cursors.SizeAll;
            }
        };
        MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle && _midPan)
            {
                _midPan = false;
                ReleaseMouseCapture();
                Cursor = Cursors.Arrow;
            }
        };
        MouseRightButtonDown += (_, e) =>
        {
            if (LeftPanEnabled)
            {
                Fit();
                e.Handled = true;
                return;
            }
            WorldRightDown?.Invoke(ToWorld(e.GetPosition(this)));
            e.Handled = true;
        };
        SizeChanged += (_, _) => { if (Scenario != null) _fitPending = true; };
    }

    public void Refresh() => InvalidateVisual();

    public void Fit()
    {
        if (Scenario == null) { InvalidateVisual(); return; }
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Expand(PointD p)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
        }
        foreach (var r in Scenario.Rooms) foreach (var v in r.Vertices) Expand(v);
        foreach (var w in Scenario.Walls) foreach (var v in w.Polygon.Vertices) Expand(v);
        foreach (var f in Scenario.Fixtures) foreach (var v in f.Outline.Vertices) Expand(v);
        foreach (var d in Scenario.Drains) Expand(d.Position);
        if (Scenario.HasStack) Expand(Scenario.StackCenter);
        foreach (var v in Scenario.VentStacks) Expand(v.Center);
        if (minX > maxX) { minX = minY = 0; maxX = 3000; maxY = 2000; }
        double worldW = Math.Max(1, maxX - minX), worldH = Math.Max(1, maxY - minY);
        double cw = Math.Max(50, ActualWidth), ch = Math.Max(50, ActualHeight);
        _cx = (minX + maxX) / 2;
        _cy = (minY + maxY) / 2;
        _scale = Math.Max(0.02, Math.Min((cw - 60) / worldW, (ch - 60) / worldH));
        _fitPending = false;
        InvalidateVisual();
    }

    public Point ToScreen(PointD p) => new((p.X - _cx) * _scale + ActualWidth / 2, ActualHeight / 2 - (p.Y - _cy) * _scale);
    public PointD ToWorld(Point p) => new(_cx + (p.X - ActualWidth / 2) / _scale, _cy - (p.Y - ActualHeight / 2) / _scale);

    /// <summary>屏幕像素点到候选图最近边的距离（用于路径修正模式的吸附/拾取）。</summary>
    public (int EdgeId, double DistPx)? FindNearestGraphEdge(Point screenPoint, double maxPx)
    {
        if (Graph == null) return null;
        int best = -1;
        double bestD = maxPx;
        foreach (var e in Graph.Edges)
        {
            var a = ToScreen(Graph.Nodes[e.NodeA]);
            var b = ToScreen(Graph.Nodes[e.NodeB]);
            double d = DistPointSegment(screenPoint, a, b);
            if (d < bestD) { bestD = d; best = e.Id; }
        }
        return best >= 0 ? (best, bestD) : null;
    }

    private static double DistPointSegment(Point p, Point a, Point b)
    {
        double vx = b.X - a.X, vy = b.Y - a.Y;
        double len2 = vx * vx + vy * vy;
        if (len2 < 1e-9) return (p - a).Length;
        double t = Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / len2, 0, 1);
        var q = new Point(a.X + vx * t, a.Y + vy * t);
        return (p - q).Length;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Bg, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (Scenario == null)
        {
            DrawText(dc, "选择顶部工具，在画布上绘制：房间多边形 → 普通墙/剪力墙/管井/洁具 → 排水点/立管/通气立管。", new Point(20, 20), 13, TextMuted);
            return;
        }
        if (_fitPending && ActualWidth > 20) Fit();
        DrawGridLines(dc);

        foreach (var r in Scenario.Rooms) DrawPoly(dc, r, RoomFill, RoomPen);
        foreach (var sh in Scenario.Shafts) DrawPoly(dc, sh, ShaftFill, ShaftPen);
        foreach (var fx in Scenario.Fixtures)
        {
            DrawPoly(dc, fx.Outline, FixtureFill, FixturePen);
            DrawCenterText(dc, fx.Type, fx.Outline.Bounds.Center, 10.5, Fr(new SolidColorBrush(Color.FromRgb(20, 83, 45))));
        }
        foreach (var w in Scenario.Walls)
        {
            if (w.Kind == WallKind.Ordinary) DrawPoly(dc, w.Polygon, WallFill, WallPen);
            else DrawPoly(dc, w.Polygon, ShearFill, ShearPen);
        }
        foreach (var z in Scenario.ForbiddenShearZones) DrawPoly(dc, z, ForbiddenFill, ForbiddenPen);

        if (ShowGraph && Graph != null)
        {
            foreach (var e in Graph.Edges)
            {
                var pen = HoverEdgeId == e.Id ? HoverPen : GraphPen;
                dc.DrawLine(pen, ToScreen(Graph.Nodes[e.NodeA]), ToScreen(Graph.Nodes[e.NodeB]));
            }
        }
        if (AlgorithmNet != null)
            foreach (var e in AlgorithmNet.Edges)
                dc.DrawLine(AlgPen, ToScreen(AlgorithmNet.Nodes[e.NodeA].Position), ToScreen(AlgorithmNet.Nodes[e.NodeB].Position));
        if (CorrectedNet != null)
            foreach (var e in CorrectedNet.Edges)
                dc.DrawLine(CorrectedPen, ToScreen(CorrectedNet.Nodes[e.NodeA].Position), ToScreen(CorrectedNet.Nodes[e.NodeB].Position));

        // 预览：矩形 / 多边形
        if (PreviewRect != null) DrawPoly(dc, PreviewRect, null, PreviewPen);
        if (PreviewPolyline.Count == 1)
        {
            var p = ToScreen(PreviewPolyline[0]);
            dc.DrawEllipse(Brushes.OrangeRed, null, p, 4, 4);
        }
        else if (PreviewPolyline.Count >= 2)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(ToScreen(PreviewPolyline[0]), false, false);
                for (int i = 1; i < PreviewPolyline.Count; i++) g.LineTo(ToScreen(PreviewPolyline[i]), true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, PreviewPen, geo);
            foreach (var pt in PreviewPolyline) dc.DrawEllipse(Brushes.OrangeRed, null, ToScreen(pt), 4, 4);
        }

        foreach (var d in Scenario.Drains)
        {
            var c = ToScreen(d.Position);
            double r = Math.Max(5, d.SymbolRadius * _scale);
            dc.DrawEllipse(Brushes.White, d.Kind == DrainKind.FloorDrain ? DrainFloorPen : DrainSewagePen, c, r, r);
            DrawText(dc, $"D{d.Index}:{d.FixtureType}", new Point(c.X + r + 3, c.Y - r - 14), 10, TextDark);
        }
        if (Scenario.HasStack)
        {
            var c = ToScreen(Scenario.StackCenter);
            double r = Math.Max(6, Scenario.StackRadius * _scale);
            dc.DrawEllipse(StackFill, StackPen, c, r, r);
            DrawText(dc, "立管", new Point(c.X + r + 3, c.Y - 6), 10, Fr(new SolidColorBrush(Color.FromRgb(76, 29, 149))));
        }
        foreach (var v in Scenario.VentStacks)
        {
            var c = ToScreen(v.Center);
            double r = Math.Max(5, v.Radius * _scale);
            dc.DrawEllipse(VentFill, VentPen, c, r, r);
            dc.DrawLine(VentPen, new Point(c.X - r * .7, c.Y - r * .7), new Point(c.X + r * .7, c.Y + r * .7));
            dc.DrawLine(VentPen, new Point(c.X - r * .7, c.Y + r * .7), new Point(c.X + r * .7, c.Y - r * .7));
            DrawText(dc, "通气立管", new Point(c.X + r + 3, c.Y - 14), 10, Fr(new SolidColorBrush(Color.FromRgb(127, 29, 29))));
        }

        DrawAxisLabels(dc);

        // 简易图例（放右上角，避开左侧 Y 坐标）
        double lx = ActualWidth - 168, ly = 12;
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), new Pen(Brushes.LightGray, 1), new Rect(lx, ly, 156, 90), 4, 4);
        DrawText(dc, "灰=候选图  红=算法路径", new Point(lx + 8, ly + 6), 10.5, TextDark);
        DrawText(dc, "绿=修正路径  黄=悬停边", new Point(lx + 8, ly + 24), 10.5, TextDark);
        DrawText(dc, $"格栅 {GetGridStep():0}mm 双色交替", new Point(lx + 8, ly + 42), 10.5, TextDark);
        DrawText(dc, "滚轮缩放 · 中键平移", new Point(lx + 8, ly + 62), 10.5, TextMuted);
    }

    private double GetGridStep()
    {
        double step = GridStep;
        while (step * _scale < 1.5) step *= 2.0; // 极端缩小时合并绘制，避免过密
        return step;
    }

    private void DrawGridLines(DrawingContext dc)
    {
        if (ActualWidth < 2 || ActualHeight < 2 || _scale <= 0) return;
        double step = GetGridStep();
        var p1 = ToWorld(new Point(0, 0));
        var p2 = ToWorld(new Point(ActualWidth, ActualHeight));
        double minX = Math.Min(p1.X, p2.X), maxX = Math.Max(p1.X, p2.X);
        double minY = Math.Min(p1.Y, p2.Y), maxY = Math.Max(p1.Y, p2.Y);

        long i0 = (long)Math.Floor(minX / step), i1 = (long)Math.Ceiling(maxX / step);
        for (long i = i0; i <= i1; i++)
        {
            double x = i * step;
            double sx = ToScreen(new PointD(x, 0)).X;
            if (sx < -0.5 || sx > ActualWidth + 0.5) continue;
            var pen = (i & 1) == 0 ? GridPenA : GridPenB;
            dc.DrawLine(pen, new Point(sx, 0), new Point(sx, ActualHeight));
        }
        long j0 = (long)Math.Floor(minY / step), j1 = (long)Math.Ceiling(maxY / step);
        for (long j = j0; j <= j1; j++)
        {
            double y = j * step;
            double sy = ToScreen(new PointD(0, y)).Y;
            if (sy < -0.5 || sy > ActualHeight + 0.5) continue;
            var pen = (j & 1) == 0 ? GridPenA : GridPenB;
            dc.DrawLine(pen, new Point(0, sy), new Point(ActualWidth, sy));
        }
    }

    private void DrawAxisLabels(DrawingContext dc)
    {
        if (ActualWidth < 80 || ActualHeight < 60 || _scale <= 0) return;
        double step = GetGridStep();
        double spacingPx = step * _scale;
        double[] mults = { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000 };
        double every = step * mults[^1];
        foreach (double m in mults)
        {
            if (spacingPx * m >= 70) { every = step * m; break; }
        }
        var p1 = ToWorld(new Point(0, 0));
        var p2 = ToWorld(new Point(ActualWidth, ActualHeight));
        double minX = Math.Min(p1.X, p2.X), maxX = Math.Max(p1.X, p2.X);
        double minY = Math.Min(p1.Y, p2.Y), maxY = Math.Max(p1.Y, p2.Y);

        // 底部边缘：X 坐标
        double startX = Math.Ceiling(minX / every) * every;
        for (double x = startX; x <= maxX + 1e-6; x += every)
        {
            double sx = ToScreen(new PointD(x, 0)).X;
            if (sx < 22 || sx > ActualWidth - 22) continue;
            string txt = FormatCoord(x);
            var ft = MakeText(txt, 10, TextDark);
            double bx = sx - ft.Width / 2 - 3, by = ActualHeight - 18;
            dc.DrawRectangle(LabelBg, null, new Rect(bx, by - 1, ft.Width + 6, ft.Height + 1));
            dc.DrawText(ft, new Point(bx + 3, by));
        }

        // 左侧边缘：Y 坐标
        double startY = Math.Ceiling(minY / every) * every;
        for (double y = startY; y <= maxY + 1e-6; y += every)
        {
            double sy = ToScreen(new PointD(0, y)).Y;
            if (sy < 18 || sy > ActualHeight - 26) continue;
            string txt = FormatCoord(y);
            var ft = MakeText(txt, 10, TextDark);
            dc.DrawRectangle(LabelBg, null, new Rect(1, sy - ft.Height / 2, ft.Width + 6, ft.Height + 1));
            dc.DrawText(ft, new Point(4, sy - ft.Height / 2));
        }

        // 轴标识
        var fx = MakeText("X →", 10.5, TextMuted);
        dc.DrawText(fx, new Point(ActualWidth - fx.Width - 8, ActualHeight - 18));
        var fy = MakeText("↑ Y", 10.5, TextMuted);
        dc.DrawRectangle(LabelBg, null, new Rect(1, 2, fy.Width + 6, fy.Height + 1));
        dc.DrawText(fy, new Point(4, 3));
    }

    private static string FormatCoord(double v)
    {
        double r = Math.Round(v);
        return Math.Abs(v - r) < 1e-6 ? r.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private FormattedText MakeText(string text, double size, Brush brush)
        => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void DrawPoly(DrawingContext dc, Polygon poly, Brush? fill, Pen pen)
    {
        if (poly.Vertices.Count < 3) return;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(ToScreen(poly.Vertices[0]), fill != null, true);
            for (int i = 1; i < poly.Vertices.Count; i++) g.LineTo(ToScreen(poly.Vertices[i]), true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(fill, pen, geo);
    }

    private void DrawText(DrawingContext dc, string text, Point pos, double size, Brush brush)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, pos);
    }

    private void DrawCenterText(DrawingContext dc, string text, PointD worldCenter, double size, Brush brush)
    {
        var c = ToScreen(worldCenter);
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - ft.Height / 2));
    }

    private static Brush Fr(SolidColorBrush b) { b.Freeze(); return b; }

    private static Pen Pn(byte r, byte g, byte b, double t, bool dash = false, byte a = 255)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        var pen = new Pen(br, t);
        if (dash) pen.DashStyle = new DashStyle(new double[] { 4, 3 }, 0);
        pen.Freeze();
        return pen;
    }
}
