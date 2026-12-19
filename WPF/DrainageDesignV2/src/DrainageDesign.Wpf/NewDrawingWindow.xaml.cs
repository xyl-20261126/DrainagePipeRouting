using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DrainageDesign.Core.Cost;
using DrainageDesign.Core.Geometry;
using DrainageDesign.Core.Model;
using DrainageDesign.Core.Parsing;
using DrainageDesign.Core.Serialization;
using DrainageDesign.Core.Solver;
using Microsoft.Win32;

namespace DrainageDesign.Wpf;

public partial class NewDrawingWindow : Window
{
    private const int ToolSelect = 0, ToolRoom = 1, ToolWall = 2, ToolShear = 3, ToolShaft = 4, ToolFixture = 5,
        ToolDrainSewage = 6, ToolDrainFloor = 7, ToolStack = 8, ToolVent = 9;

    private readonly CostParameters _p;
    private readonly string? _defaultFolder;
    private readonly Stack<Scenario> _undo = new();
    private Scenario _scenario = new() { Name = "新图纸" };
    private int _tool;
    private bool _editingPath;
    private readonly List<PointD> _poly = new();
    private PointD? _rectStart;
    private Polygon? _previewRect;

    private RoutingGraph? _graph;
    private RoutingSolveOutcome? _outcome;
    private RouteNetwork? _algorithmNet;
    private RouteNetwork? _correctedNet;
    private EvaluationResult? _correctedEval;
    private readonly HashSet<int> _correctedEdges = new();

    public string? SavedFilePath { get; private set; }

    public NewDrawingWindow(CostParameters p, string? defaultFolder)
    {
        InitializeComponent();
        _p = p;
        _defaultFolder = defaultFolder;
        Canvas.Scenario = _scenario;
        Canvas.WorldLeftDown += OnCanvasLeftDown;
        Canvas.WorldLeftMove += OnCanvasLeftMove;
        Canvas.WorldLeftUp += OnCanvasLeftUp;
        Canvas.WorldRightDown += OnCanvasRightDown;
        Canvas.WorldHover += OnCanvasHover;
        Loaded += (_, _) => { Canvas.Fit(); UpdateAllInfo(); };
        ToolCombo.SelectedIndex = 0;
        UpdateInstruction();
    }

    private void PushHistory()
    {
        if (_undo.Count < 80) _undo.Push(ScenarioJsonSerializer.CloneScenario(_scenario));
    }

    private void OnGeometryChanged()
    {
        _scenario.Notes.Clear();
        ScenarioLoader.FinalizeScenario(_scenario);
        ResetSolution();
        _scenario.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "新图纸" : NameBox.Text.Trim();
        UpdateAllInfo();
        Canvas.Refresh();
    }

    private void ResetSolution()
    {
        _graph = null;
        _outcome = null;
        _algorithmNet = null;
        _correctedNet = null;
        _correctedEval = null;
        _correctedEdges.Clear();
        _editingPath = false;
        if (EditPathBtn != null) EditPathBtn.Content = "修正路径";
        Canvas.Graph = null;
        Canvas.AlgorithmNet = null;
        Canvas.CorrectedNet = null;
        Canvas.HoverEdgeId = null;
        Canvas.LeftPanEnabled = _tool == ToolSelect;
    }

    private void UpdateAllInfo()
    {
        UpdateSceneInfo();
        UpdateAlgInfo();
        UpdateCorrInfo();
        UpdateInstruction();
    }

    private void UpdateSceneInfo()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"房间 {_scenario.Rooms.Count} ｜ 普通墙 {_scenario.Walls.Count(w => w.Kind == WallKind.Ordinary)}（管井隔墙 {_scenario.Walls.Count(w => w.IsShaftWall)}）｜ 剪力墙 {_scenario.Walls.Count(w => w.Kind == WallKind.Shear)} ｜ 管井 {_scenario.Shafts.Count}");
        sb.AppendLine($"洁具 {_scenario.Fixtures.Count} ｜ 排水点 {_scenario.Drains.Count}（污水 {_scenario.Drains.Count(d => d.Kind == DrainKind.Sewage)}，地漏 {_scenario.Drains.Count(d => d.Kind == DrainKind.FloorDrain)}）｜ 立管 {(_scenario.HasStack ? 1 : 0)} ｜ 通气立管 {_scenario.VentStacks.Count}");
        if (_scenario.Drains.Count > 0)
            sb.AppendLine("排水点：" + string.Join("，", _scenario.Drains.Select(d => $"D{d.Index}({d.FixtureType})")));
        foreach (var n in _scenario.Notes) sb.AppendLine(n);
        SceneInfoText.Text = sb.ToString().TrimEnd();
    }

    private void UpdateAlgInfo()
    {
        if (_outcome == null || _graph == null)
        {
            AlgInfoText.Text = "尚未执行算法。绘制完场景后点击“执行算法”。";
            return;
        }
        if (!_outcome.Solution.Success)
        {
            AlgInfoText.Text = $"算法失败：{_outcome.Solution.Error}";
            return;
        }
        var e = _outcome.Evaluation;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"候选图：节点 {_graph.Nodes.Count}，边 {_graph.Edges.Count}");
        if (e == null) { AlgInfoText.Text = sb.ToString(); return; }
        sb.AppendLine($"J = {e.J:F2} = 长{e.LengthCost:F2} + 转{e.TurnCost:F2} + 穿{e.CrossingCost:F2} + 贴{e.HugCost:F2} + 折{e.BackCost:F2}");
        sb.AppendLine($"总长 {e.LengthMm:F1}mm ｜ 45°转 {e.Turn45Count} ｜ 90°转 {e.Turn90Count} ｜ 穿普通墙 {e.WallCrossingCount} ｜ 穿剪力墙 {e.ShearCrossingCount}");
        sb.Append(e.IsFeasible ? "可行性：可行" : $"可行性：不可行（{e.Violations.Count} 项）");
        if (e.Violations.Count > 0) sb.AppendLine().Append(string.Join("\n", e.Violations.Take(8)));
        AlgInfoText.Text = sb.ToString();
    }

    private void UpdateCorrInfo()
    {
        if (_correctedEdges.Count == 0 || _correctedNet == null || _correctedEval == null)
        {
            CorrInfoText.Text = "未绘制修正路径。（保存时若未修正，参考路径默认取算法路径）";
            return;
        }
        var e = _correctedEval;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"已选候选图边 {_correctedEdges.Count} 条");
        sb.AppendLine($"J = {e.J:F2}（长{e.LengthCost:F2}+转{e.TurnCost:F2}+穿{e.CrossingCost:F2}+贴{e.HugCost:F2}+折{e.BackCost:F2}）");
        sb.AppendLine($"总长 {e.LengthMm:F1}mm ｜ 45°转 {e.Turn45Count} ｜ 90°转 {e.Turn90Count} ｜ 穿墙 {e.WallCrossingCount}");
        sb.Append(e.IsFeasible ? "可行性：可行（保存时作为参考路径）" : $"可行性：不可行（{e.Violations.Count} 项）");
        if (e.Violations.Count > 0) sb.AppendLine().Append(string.Join("\n", e.Violations.Take(8)));
        CorrInfoText.Text = sb.ToString();
    }

    private void UpdateInstruction()
    {
        if (_editingPath)
        {
            InstructionText.Text = "【路径修正模式】在候选图（灰线）上：左键按住沿边拖动 → 绿色高亮并加入修正路径；右键点击边 → 擦除最近一条选中的边；黄色为鼠标悬停边。再点“修正路径”按钮退出。";
            ToolHintText.Text = "路径修正：左键拖动绘制，右键擦除边";
            return;
        }
        ToolHintText.Text = "滚轮缩放 · 中键平移 · 右键完成/取消";
        InstructionText.Text = _tool switch
        {
            ToolSelect => "选择/平移：左键或中键拖动平移，滚轮缩放，右键复位视图。",
            ToolRoom => "房间多边形（8方向）：左键点第一点后，后续点自动吸附到前一点的 0/45/90/135° 八方向；右键或点回起点闭合（闭合边也须为 8 方向）；顶点不足 3 个时右键取消。",
            ToolWall => "普通墙：按住左键拖动出一个轴对齐矩形（矩形厚度=墙厚名义值；薄墙即可自动识别为管井隔墙若贴管井）。",
            ToolShear => "剪力墙：按住左键拖动矩形。端部/拐弯 200mm 会被自动设为禁穿区。",
            ToolShaft => "管井区域：按住左键拖动矩形（仅作标注，并用于识别贴边的薄墙为管井隔墙）。",
            ToolFixture => "洁具：先在顶部选/输入“洁具类型”，再拖动矩形；矩形只用于洁具类型与排水点归属，不是障碍物。",
            ToolDrainSewage => "污水排水点：左键点击放置（半径 12.5mm）；若落在洁具矩形内则归属该洁具类型，否则按“污水”非马桶处理。",
            ToolDrainFloor => "地漏：左键点击放置（半径 47mm），类型固定“地漏”。",
            ToolStack => "排水立管：左键点击放置（单立管，半径 25mm；再次点击会替换现有立管）。",
            ToolVent => "通气立管：左键点击放置（半径 25mm，硬禁穿障碍物）。",
            _ => string.Empty,
        };
    }

    private void ToolCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Canvas == null || EditPathBtn == null) return;
        if (_editingPath)
        {
            _editingPath = false;
            EditPathBtn.Content = "修正路径";
        }
        _tool = ToolCombo.SelectedIndex;
        ClearTemp();
        Canvas.LeftPanEnabled = _tool == ToolSelect;
        Canvas.HoverEdgeId = null;
        UpdateInstruction();
        Canvas.Refresh();
    }

    private void ClearTemp()
    {
        _poly.Clear();
        _rectStart = null;
        _previewRect = null;
        Canvas.PreviewPolyline = new List<PointD>();
        Canvas.PreviewRect = null;
    }

    private static Polygon MakeRect(PointD a, PointD b)
        => Polygon.Rectangle(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    private static readonly (double X, double Y)[] Dir8 =
    {
        (1, 0), (0.7071067811865476, 0.7071067811865476), (0, 1), (-0.7071067811865476, 0.7071067811865476),
        (-1, 0), (-0.7071067811865476, -0.7071067811865476), (0, -1), (0.7071067811865476, -0.7071067811865476),
    };

    /// <summary>把点吸附到 from 出发的 8 个方向（0/45/90/135...）射线上，取投影长度。</summary>
    private static PointD Snap8(PointD from, PointD target)
    {
        var d = target - from;
        if (d.Length < 1e-9) return from;
        double ang = Math.Atan2(d.Y, d.X);
        int k = (int)Math.Round(ang / (Math.PI / 4));
        k = ((k % 8) + 8) % 8;
        var u = Dir8[k];
        double len = Math.Max(0, d.X * u.X + d.Y * u.Y);
        return new PointD(from.X + u.X * len, from.Y + u.Y * len);
    }

    private static bool Is8Direction(PointD from, PointD to)
    {
        var d = to - from;
        double len = d.Length;
        if (len < 1e-9) return false;
        double ax = Math.Abs(d.X) / len, ay = Math.Abs(d.Y) / len;
        return ax <= 1e-4 || ay <= 1e-4 || Math.Abs(ax - ay) <= 1e-4;
    }

    // ---------------- 画布鼠标交互 ----------------

    private void OnCanvasLeftDown(PointD w)
    {
        if (_editingPath)
        {
            PaintEdge(w);
            return;
        }
        switch (_tool)
        {
            case ToolRoom:
                if (_poly.Count == 0)
                {
                    _poly.Add(w);
                }
                else
                {
                    var sp = Canvas.ToScreen(w);
                    var sp0 = Canvas.ToScreen(_poly[0]);
                    if (_poly.Count >= 3 && (sp - sp0).Length <= 12)
                    {
                        if (Is8Direction(_poly[^1], _poly[0])) { FinishPolygon(); return; }
                        ToolHintText.Text = "闭合边必须为 8 方向：请先在起点同方向补一个点，或右键取消";
                        return;
                    }
                    var snapped = Snap8(_poly[^1], w);
                    if (PointD.Dist(snapped, _poly[^1]) < 1e-6) return;
                    _poly.Add(snapped);
                }
                Canvas.PreviewPolyline = new List<PointD>(_poly);
                Canvas.Refresh();
                break;
            case ToolWall:
            case ToolShear:
            case ToolShaft:
            case ToolFixture:
                _rectStart = w;
                _previewRect = null;
                break;
            case ToolDrainSewage:
                PushHistory();
                _scenario.Drains.Add(new DrainPoint
                {
                    Index = _scenario.Drains.Count, Position = w, Kind = DrainKind.Sewage,
                    SymbolRadius = 12.5, FixtureType = "污水",
                });
                OnGeometryChanged();
                break;
            case ToolDrainFloor:
                PushHistory();
                _scenario.Drains.Add(new DrainPoint
                {
                    Index = _scenario.Drains.Count, Position = w, Kind = DrainKind.FloorDrain,
                    SymbolRadius = 47, FixtureType = "地漏",
                });
                OnGeometryChanged();
                break;
            case ToolStack:
                PushHistory();
                _scenario.StackCenter = w;
                _scenario.StackRadius = 25;
                _scenario.HasStack = true;
                OnGeometryChanged();
                break;
            case ToolVent:
                PushHistory();
                _scenario.VentStacks.Add(new ObstacleCircle { Center = w, Radius = 25 });
                OnGeometryChanged();
                break;
        }
    }

    private void OnCanvasLeftMove(PointD w)
    {
        if (_editingPath)
        {
            PaintEdge(w);
            return;
        }
        if (_rectStart != null && _tool >= ToolWall && _tool <= ToolFixture)
        {
            _previewRect = MakeRect(_rectStart.Value, w);
            Canvas.PreviewRect = _previewRect;
            Canvas.Refresh();
        }
    }

    private void OnCanvasLeftUp(PointD w)
    {
        if (_editingPath) return;
        if (_rectStart != null && _tool >= ToolWall && _tool <= ToolFixture)
        {
            var poly = MakeRect(_rectStart.Value, w);
            _rectStart = null;
            _previewRect = null;
            Canvas.PreviewRect = null;
            if (poly.Bounds.Width >= 5 && poly.Bounds.Height >= 5)
            {
                PushHistory();
                switch (_tool)
                {
                    case ToolWall:
                        _scenario.Walls.Add(new WallRegion { Polygon = poly, Kind = WallKind.Ordinary, Thickness = poly.NominalThickness(), Layer = "A-WALL" });
                        break;
                    case ToolShear:
                        _scenario.Walls.Add(new WallRegion { Polygon = poly, Kind = WallKind.Shear, Thickness = poly.NominalThickness(), Layer = "A-SHEAR" });
                        break;
                    case ToolShaft:
                        _scenario.Shafts.Add(poly);
                        break;
                    case ToolFixture:
                        var type = string.IsNullOrWhiteSpace(FixtureTypeCombo.Text) ? "其他" : FixtureTypeCombo.Text.Trim();
                        _scenario.Fixtures.Add(new Fixture { Type = type, Outline = poly });
                        break;
                }
                OnGeometryChanged();
            }
            else Canvas.Refresh();
        }
    }

    private void OnCanvasRightDown(PointD w)
    {
        if (_editingPath)
        {
            EraseEdge(w);
            return;
        }
        if (_tool == ToolRoom)
        {
            if (_poly.Count >= 3)
            {
                if (Is8Direction(_poly[^1], _poly[0])) FinishPolygon();
                else ToolHintText.Text = "闭合边必须为 8 方向：请继续点选使最后一点与起点成 0/45/90°，或清空重画";
            }
            else
            {
                ClearTemp();
                Canvas.Refresh();
            }
        }
        else if (_rectStart != null)
        {
            _rectStart = null;
            _previewRect = null;
            Canvas.PreviewRect = null;
            Canvas.Refresh();
        }
    }

    private void OnCanvasHover(PointD w)
    {
        if (_editingPath && _graph != null)
        {
            var hit = Canvas.FindNearestGraphEdge(Canvas.ToScreen(w), 10);
            int? id = hit?.EdgeId;
            if (id != Canvas.HoverEdgeId)
            {
                Canvas.HoverEdgeId = id;
                Canvas.Refresh();
            }
            return;
        }
        if (_tool == ToolRoom && _poly.Count > 0)
        {
            PointD pt;
            bool closing = false;
            if (_poly.Count >= 3)
            {
                var sp = Canvas.ToScreen(w);
                var sp0 = Canvas.ToScreen(_poly[0]);
                if ((sp - sp0).Length <= 12 && Is8Direction(_poly[^1], _poly[0])) { pt = _poly[0]; closing = true; }
                else pt = Snap8(_poly[^1], w);
            }
            else pt = Snap8(_poly[^1], w);
            Canvas.PreviewPolyline = new List<PointD>(_poly) { pt };
            ToolHintText.Text = closing ? "点击闭合多边形" : $"8方向吸附：({pt.X:F0}, {pt.Y:F0})";
            Canvas.Refresh();
        }
    }

    private void FinishPolygon()
    {
        if (_poly.Count < 3) { ClearTemp(); Canvas.Refresh(); return; }
        var poly = new Polygon(_poly.ToList());
        PushHistory();
        _scenario.Rooms.Add(poly);
        ClearTemp();
        OnGeometryChanged();
    }

    // ---------------- 路径修正 ----------------

    private void EditPath_Click(object sender, RoutedEventArgs e)
    {
        if (_graph == null)
        {
            MessageBox.Show(this, "请先点击“执行算法”生成候选图，再进入路径修正。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _editingPath = !_editingPath;
        if (_editingPath)
        {
            ClearTemp();
            Canvas.LeftPanEnabled = false;
            EditPathBtn.Content = "修正路径：开（拖动绘制 / 右键擦除）";
        }
        else
        {
            Canvas.LeftPanEnabled = _tool == ToolSelect;
            Canvas.HoverEdgeId = null;
            EditPathBtn.Content = "修正路径";
        }
        UpdateInstruction();
        Canvas.Refresh();
    }

    private void ClearCorrection_Click(object sender, RoutedEventArgs e)
    {
        _correctedEdges.Clear();
        AfterCorrectedChanged();
    }

    private void PaintEdge(PointD world)
    {
        if (_graph == null) return;
        var hit = Canvas.FindNearestGraphEdge(Canvas.ToScreen(world), 9);
        if (hit == null) return;
        if (_correctedEdges.Add(hit.Value.EdgeId))
            AfterCorrectedChanged();
    }

    private void EraseEdge(PointD world)
    {
        if (_graph == null) return;
        var hit = Canvas.FindNearestGraphEdge(Canvas.ToScreen(world), 11);
        if (hit == null) return;
        if (_correctedEdges.Remove(hit.Value.EdgeId))
            AfterCorrectedChanged();
    }

    private void AfterCorrectedChanged()
    {
        RebuildCorrectedNetwork();
        Canvas.CorrectedNet = _correctedNet;
        Canvas.Refresh();
        UpdateCorrInfo();
    }

    private void RebuildCorrectedNetwork()
    {
        if (_graph == null || _correctedEdges.Count == 0)
        {
            _correctedNet = null;
            _correctedEval = null;
            return;
        }
        var net = new RouteNetwork();
        var map = new Dictionary<int, int>();
        int MapNode(int gi)
        {
            if (map.TryGetValue(gi, out int ni)) return ni;
            ni = net.AddNode(_graph.Nodes[gi]);
            map[gi] = ni;
            return ni;
        }
        foreach (int eid in _correctedEdges.OrderBy(x => x))
        {
            if (eid < 0 || eid >= _graph.Edges.Count) continue;
            var ge = _graph.Edges[eid];
            int a = MapNode(ge.NodeA), b = MapNode(ge.NodeB);
            int ne = net.AddEdge(a, b);
            net.Edges[ne].Crossings = ge.Crossings;
        }
        if (map.TryGetValue(_graph.StackNode, out int st)) net.StackNodeIndex = st;
        for (int i = 0; i < _graph.DrainNodes.Length && i < _scenario.Drains.Count; i++)
        {
            if (map.TryGetValue(_graph.DrainNodes[i], out int nn))
            {
                net.DrainToNode[i] = nn;
                net.DrainNodeIndices.Add(nn);
            }
        }
        _correctedNet = net;
        _correctedEval = CostEvaluator.Evaluate(_scenario, net, _p);
    }

    // ---------------- 执行算法 / 保存 ----------------

    private bool ValidateScenario()
    {
        if (_scenario.Rooms.Count == 0) { MessageBox.Show(this, "请先绘制房间多边形（A-ROOM）。", "缺少房间", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
        if (!_scenario.HasStack) { MessageBox.Show(this, "请先放置排水立管。", "缺少立管", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
        if (_scenario.Drains.Count == 0) { MessageBox.Show(this, "请至少放置一个排水点。", "缺少排水点", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
        return true;
    }

    private void Run_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateScenario()) return;
        _scenario.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "新图纸" : NameBox.Text.Trim();
        _scenario.Notes.Clear();
        ScenarioLoader.FinalizeScenario(_scenario);
        ResetSolution();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            _graph = RoutingGraphBuilder.Build(_scenario, _p);
            _outcome = RouterPipeline.Solve(_scenario, _graph, _p, 80, null, 6, false);
            _algorithmNet = _outcome.Solution.Success ? _outcome.Solution.Network : null;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "算法执行失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            _graph = null;
            _outcome = null;
            _algorithmNet = null;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        Canvas.Graph = _graph;
        Canvas.AlgorithmNet = _algorithmNet;
        Canvas.ShowGraph = ChkShowGraph.IsChecked == true;
        Canvas.CorrectedNet = null;
        Canvas.Fit();
        Canvas.Refresh();
        UpdateSceneInfo();
        UpdateAlgInfo();
        UpdateCorrInfo();
        UpdateInstruction();
        StatusText.Text = _outcome == null
            ? "算法执行失败"
            : _outcome.Solution.Success
                ? $"算法执行完成：J={_outcome.Evaluation?.J:F2}，{( _outcome.Evaluation?.IsFeasible == true ? "可行" : "不可行")}；可点“修正路径”在候选图上人工绘制参考路径。"
                : "算法执行失败：" + _outcome.Solution.Error;
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_undo.Count == 0) { StatusText.Text = "没有可撤销的操作。"; return; }
        _scenario = _undo.Pop();
        Canvas.Scenario = _scenario;
        ClearTemp();
        OnGeometryChanged();
        StatusText.Text = "已撤销。";
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _undo.Clear();
        _scenario = new Scenario { Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "新图纸" : NameBox.Text.Trim() };
        Canvas.Scenario = _scenario;
        ClearTemp();
        OnGeometryChanged();
        StatusText.Text = "已清空。";
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => Canvas.Fit();

    private void ShowGraph_Changed(object sender, RoutedEventArgs e)
    {
        if (Canvas == null) return;
        Canvas.ShowGraph = ChkShowGraph.IsChecked == true;
        Canvas.Refresh();
    }

    private List<RefSegment> ToSegments(RouteNetwork? net)
    {
        if (net == null || net.Edges.Count == 0) return new List<RefSegment>();
        var segs = NetworkCompressor.Compress(_scenario, net, _p)
            .Where(sg => sg.LengthMm > 1e-6)
            .Select(sg => new RefSegment { A = sg.From, B = sg.To })
            .ToList();
        if (segs.Count == 0)
            segs = net.Edges.Select(e => new RefSegment { A = net.Nodes[e.NodeA].Position, B = net.Nodes[e.NodeB].Position }).ToList();
        return segs;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateScenario()) return;
        _scenario.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "新图纸" : NameBox.Text.Trim();
        _scenario.Notes.Clear();
        ScenarioLoader.FinalizeScenario(_scenario); // 不重置已有算法/修正结果

        bool useCorrection = _correctedEdges.Count > 0 && _correctedNet != null;
        var refSegs = ToSegments(useCorrection ? _correctedNet : _algorithmNet);
        var algSegs = ToSegments(_algorithmNet);

        var dlg = new SaveFileDialog
        {
            Title = "保存图纸 JSON",
            Filter = "JSON 图纸 (*.json)|*.json",
            DefaultExt = ".json",
            FileName = SanitizeFileName(_scenario.Name) + ".json",
            InitialDirectory = _defaultFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            ScenarioJsonSerializer.Save(dlg.FileName, _scenario, refSegs, algSegs, _p);
            SavedFilePath = dlg.FileName;
            StatusText.Text = $"已保存：{dlg.FileName}（参考路径 {(useCorrection ? "修正路径" : (algSegs.Count > 0 ? "算法路径（未修正）" : "空"))} {refSegs.Count} 段）";
            MessageBox.Show(this,
                $"已保存测试样例：\n{dlg.FileName}\n\n场景：房间 {_scenario.Rooms.Count}、墙 {_scenario.Walls.Count}、洁具 {_scenario.Fixtures.Count}、排水点 {_scenario.Drains.Count}、立管 1、通气立管 {_scenario.VentStacks.Count}\n参考路径：{(useCorrection ? "人工修正路径" : (algSegs.Count > 0 ? "算法路径（未修正）" : "无"))}（{refSegs.Count} 段）\n算法路径记录：{algSegs.Count} 段\n\n关闭本窗口后，主界面列表会自动刷新并加载该 JSON。",
                "保存成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败：" + ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "图纸" : name;
    }
}
