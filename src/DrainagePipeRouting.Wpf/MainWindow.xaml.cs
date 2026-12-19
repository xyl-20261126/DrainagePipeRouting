using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Dxf;
using DrainagePipeRouting.Core.Model;
using DrainagePipeRouting.Core.Parsing;
using DrainagePipeRouting.Core.Serialization;
using DrainagePipeRouting.Core.Solver;
using DrainagePipeRouting.Core.Validation;
using DrainagePipeRouting.Wpf.Models;
using Microsoft.Win32;

namespace DrainagePipeRouting.Wpf;

public sealed class DrawingItem
{
    public string Display { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public partial class MainWindow : Window
{
    private readonly CostParameters _p = new();
    private readonly List<(string Name, Func<CostParameters, double> Get, Action<CostParameters, double> Set, TextBox Box)> _paramFields = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(650) };

    private string? _rootDir;
    private string? _drawingFolder;
    private string? _cacheDir;
    private string? _currentFile;
    private bool _suppressEvents;
    private bool _loading;

    private Scenario? _scenario;
    private RouteNetwork? _refNet;
    private EvaluationResult? _refEval;
    private RoutingGraph? _graph;
    private RoutingSolveOutcome? _outcome;
    private List<DebugStep> _steps = new();
    private int _currentIndex = -1;

    public MainWindow()
    {
        InitializeComponent();
        BuildParamGrid();
        _timer.Tick += Timer_Tick;
        Loaded += MainWindow_Loaded;
        Closed += (_, _) => _timer.Stop();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _rootDir = FindRootDir();
        if (_rootDir != null)
        {
            _cacheDir = Path.Combine(_rootDir, "artifacts", "dxf");
            Directory.CreateDirectory(_cacheDir);
            _drawingFolder = FindDrawingFolder(_rootDir);
        }
        ApplyOptions();
        ScanDrawings();
        if (DrawingCombo.Items.Count == 0)
        {
            StatusText.Text = "未找到图纸目录（drawings），请确认图纸位于仓库根目录 drawings 下。";
            return;
        }
        if (DrawingCombo.SelectedItem is DrawingItem first)
            await LoadDrawingAsync(first.FilePath);
    }

    private static string? FindRootDir()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DrainagePipeRouting.slnx"))) return dir.FullName;
                dir = dir.Parent;
            }
        }
        return null;
    }

    private static string? FindDrawingFolder(string root)
    {
        var candidates = new[]
        {
            Path.Combine(root, "drawings"),
            Path.Combine(root, "..", "drawings"),
        };
        return candidates.FirstOrDefault(Directory.Exists);
    }

    private void BuildParamGrid()
    {
        AddParam("Cp（元/m）", p => p.Cp, (p, v) => p.Cp = v);
        AddParam("Cf（管件）", p => p.Cf, (p, v) => p.Cf = v);
        AddParam("W45", p => p.W45, (p, v) => p.W45 = v);
        AddParam("W90", p => p.W90, (p, v) => p.W90 = v);
        AddParam("转向倍 DN50", p => p.TurnMultDn50, (p, v) => p.TurnMultDn50 = v);
        AddParam("转向倍 DN75", p => p.TurnMultDn75, (p, v) => p.TurnMultDn75 = v);
        AddParam("转向倍 DN100", p => p.TurnMultDn100, (p, v) => p.TurnMultDn100 = v);
        AddParam("贴边 CEdge", p => p.CEdge, (p, v) => p.CEdge = v);
        AddParam("贴边免罚mm", p => p.HugClearanceMm, (p, v) => p.HugClearanceMm = v);
        AddParam("折返 CBack", p => p.CBack, (p, v) => p.CBack = v);
        AddParam("穿墙 KWall", p => p.KWall, (p, v) => p.KWall = v);
        AddParam("管井墙 KShaft", p => p.KShaft, (p, v) => p.KShaft = v);
        AddParam("剪墙 KShear", p => p.KShear, (p, v) => p.KShear = v);
        AddParam("距墙净距mm", p => p.WallClearanceMm, (p, v) => p.WallClearanceMm = v);
        AddParam("出墙直行mm", p => p.WallExitStraightMm, (p, v) => p.WallExitStraightMm = v);
    }

    private void AddParam(string name, Func<CostParameters, double> get, Action<CostParameters, double> set)
    {
        var box = new TextBox
        {
            Width = 72,
            Text = get(_p).ToString("0.###", CultureInfo.InvariantCulture),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 2),
            FontSize = 12,
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 6, 1) };
        sp.Children.Add(new TextBlock
        {
            Text = name,
            Width = 92,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            Foreground = System.Windows.Media.Brushes.DimGray,
        });
        sp.Children.Add(box);
        ParamGrid.Children.Add(sp);
        _paramFields.Add((name, get, set, box));
    }

    private void ReadParams()
    {
        foreach (var (name, _, set, box) in _paramFields)
        {
            if (!double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                !double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out v))
                throw new FormatException($"参数“{name}”不是有效数字：{box.Text}");
            set(_p, v);
        }
    }

    private void ScanDrawings()
    {
        if (_drawingFolder == null) return;
        string? keep = _currentFile;
        _suppressEvents = true;
        DrawingCombo.Items.Clear();
        var files = Directory.GetFiles(_drawingFolder)
            .Where(f => f.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f =>
            {
                string n = Path.GetFileNameWithoutExtension(f);
                return int.TryParse(n, out int num) ? num : int.MaxValue;
            })
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        int select = 0;
        for (int i = 0; i < files.Count; i++)
        {
            var item = new DrawingItem { Display = Path.GetFileName(files[i]), FilePath = files[i] };
            DrawingCombo.Items.Add(item);
            if (keep != null && files[i] == keep) select = i;
        }
        if (DrawingCombo.Items.Count > 0) DrawingCombo.SelectedIndex = select;
        _suppressEvents = false;
    }

    private async void DrawingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _loading) return;
        if (DrawingCombo.SelectedItem is DrawingItem item)
            await LoadDrawingAsync(item.FilePath);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        ScanDrawings();
        if (DrawingCombo.Items.Count == 0) StatusText.Text = "目录中没有 dwg/dxf/json 图纸。";
    }

    private async void NewDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        StopPlayback();
        var dlg = new OpenFileDialog
        {
            Title = "新增图纸：上传本地 DWG 文件",
            Filter = "AutoCAD 图纸 (*.dwg;*.dxf)|*.dwg;*.dxf|DWG 图纸 (*.dwg)|*.dwg|DXF 图纸 (*.dxf)|*.dxf|JSON 样例 (*.json)|*.json",
            Multiselect = false,
            InitialDirectory = _drawingFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dlg.ShowDialog(this) != true) return;
        string source = dlg.FileName;

        _loading = true;
        SetBusy(true, $"解析并校验 {Path.GetFileName(source)} …");
        ValidationReport report;
        try
        {
            var p = _p;
            string cache = _cacheDir ?? Path.Combine(Path.GetTempPath(), "DrainagePipeRouting_dxf");
            report = await Task.Run(() =>
            {
                Scenario sc;
                if (source.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    sc = ScenarioJsonSerializer.Load(source);
                else
                    sc = ScenarioLoader.LoadFromDxf(DwgConverter.EnsureDxf(source, cache), Path.GetFileNameWithoutExtension(source));
                return ScenarioValidator.Validate(sc, p);
            });
        }
        catch (Exception ex)
        {
            _loading = false;
            SetBusy(false, "校验失败");
            MessageBox.Show(this, "图纸解析失败：\n" + ex.Message, "上传失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        SetBusy(false, "校验完成");
        _loading = false;

        var dialog = new ValidationDialog(source, report) { Owner = this };
        if (dialog.ShowDialog() != true || !dialog.Accepted)
        {
            StatusText.Text = "已取消加入图纸。";
            return;
        }

        try
        {
            string target = source;
            if (!string.IsNullOrEmpty(_drawingFolder))
            {
                Directory.CreateDirectory(_drawingFolder);
                string candidate = Path.Combine(_drawingFolder, Path.GetFileName(source));
                if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(candidate), StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(candidate))
                    {
                        var ans = MessageBox.Show(this, $"目标目录已存在同名文件：\n{candidate}\n\n是 = 覆盖；否 = 另存为带序号的新文件名。", "同名图纸",
                            MessageBoxButton.YesNo, MessageBoxImage.Question);
                        if (ans == MessageBoxResult.Yes) File.Copy(source, candidate, true);
                        else candidate = MakeUniquePath(_drawingFolder, Path.GetFileNameWithoutExtension(source), Path.GetExtension(source));
                    }
                    if (!File.Exists(candidate) || !string.Equals(Path.GetFullPath(source), Path.GetFullPath(candidate), StringComparison.OrdinalIgnoreCase))
                    {
                        if (!File.Exists(candidate)) File.Copy(source, candidate, false);
                    }
                }
                target = candidate;
            }
            _currentFile = target;
            ScanDrawings();
            await LoadDrawingAsync(target);
            StatusText.Text = $"已加入图纸并加载：{Path.GetFileName(target)}（校验：{(report.HasIssues ? $"错误 {report.ErrorCount} 项，警告 {report.WarningCount} 项" : "通过")}）";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "加入图纸失败：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string MakeUniquePath(string folder, string baseName, string ext)
    {
        for (int i = 2; ; i++)
        {
            string p = Path.Combine(folder, $"{baseName}_{i}{ext}");
            if (!File.Exists(p)) return p;
        }
    }

    private async Task LoadDrawingAsync(string path)
    {
        if (_loading) return;
        _loading = true;
        StopPlayback();
        _currentFile = path;
        try
        {
            ReadParams();
        }
        catch (Exception ex)
        {
            _loading = false;
            MessageBox.Show(this, ex.Message, "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SetBusy(true, $"解析并求解 {Path.GetFileName(path)} 中（DWG→DXF、候选图、DP、修复）…");
        try
        {
            var p = _p;
            string? cache = _cacheDir;
            var bundle = await Task.Run(() =>
            {
                Scenario scenario;
                if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    scenario = ScenarioJsonSerializer.Load(path);
                else
                {
                    var dxf = DwgConverter.EnsureDxf(path, cache ?? Path.Combine(Path.GetTempPath(), "DrainagePipeRouting_dxf"));
                    scenario = ScenarioLoader.LoadFromDxf(dxf, Path.GetFileNameWithoutExtension(path));
                }
                var refNet = ReferenceNetworkBuilder.Build(scenario, out _);
                var refEval = CostEvaluator.Evaluate(scenario, refNet, p);
                var graph = RoutingGraphBuilder.Build(scenario, p);
                var outcome = RouterPipeline.Solve(scenario, graph, p, 80, null, 6, recordTrace: true);
                return (scenario, refNet, refEval, graph, outcome);
            });
            _scenario = bundle.scenario;
            _refNet = bundle.refNet;
            _refEval = bundle.refEval;
            _graph = bundle.graph;
            _outcome = bundle.outcome;
            PublishResults();
        }
        catch (Exception ex)
        {
            StatusText.Text = "失败：" + ex.Message;
            MessageBox.Show(this, ex.Message, "解析/求解失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, StatusText.Text);
            _loading = false;
        }
    }

    private async void Resolve_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (_scenario == null || _refNet == null)
        {
            StatusText.Text = "请先选择一张图纸。";
            return;
        }
        try
        {
            ReadParams();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _loading = true;
        StopPlayback();
        SetBusy(true, "按当前参数重新求解（候选图/DP/修复）…");
        try
        {
            var scenario = _scenario;
            var refNet = _refNet;
            var p = _p;
            var bundle = await Task.Run(() =>
            {
                var refEval = CostEvaluator.Evaluate(scenario, refNet, p);
                var graph = RoutingGraphBuilder.Build(scenario, p);
                var outcome = RouterPipeline.Solve(scenario, graph, p, 80, null, 6, recordTrace: true);
                return (refEval, graph, outcome);
            });
            _refEval = bundle.refEval;
            _graph = bundle.graph;
            _outcome = bundle.outcome;
            PublishResults();
        }
        catch (Exception ex)
        {
            StatusText.Text = "求解失败：" + ex.Message;
            MessageBox.Show(this, ex.Message, "求解失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, StatusText.Text);
            _loading = false;
        }
    }

    private void SetBusy(bool busy, string status)
    {
        ResolveBtn.IsEnabled = !busy;
        DrawingCombo.IsEnabled = !busy;
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;
        if (!string.IsNullOrEmpty(status)) StatusText.Text = status;
    }

    private void ApplyOptions()
    {
        if (Canvas == null) return;
        Canvas.ShowGraph = ChkGraph.IsChecked == true;
        Canvas.ShowHeatmap = ChkHeat.IsChecked == true;
        Canvas.ShowReference = ChkRef.IsChecked == true;
        Canvas.ShowLabels = ChkLabels.IsChecked == true;
        Canvas.ShowForbidden = ChkForbidden.IsChecked == true;
        Canvas.Refresh();
    }

    private void Option_Changed(object sender, RoutedEventArgs e) => ApplyOptions();

    private void PublishResults()
    {
        if (_scenario == null || _outcome == null || _graph == null) return;
        _steps = BuildSteps(_scenario, _refNet, _refEval, _graph, _outcome);
        Canvas.SetScene(_scenario, _graph, _refNet, _p);
        ApplyOptions();
        _suppressEvents = true;
        StepList.ItemsSource = null;
        StepList.ItemsSource = _steps;
        _suppressEvents = false;
        SceneInfoText.Text = BuildSceneInfo(_scenario, _refEval, _outcome);
        if (_steps.Count > 0) SetStepIndex(0);
        string feas = _outcome.Evaluation != null && _outcome.Evaluation.IsFeasible ? "可行" : "不可行";
        StatusText.Text = $"完成：{_scenario.Name} · DP子集 {_outcome.DpMaskTraces.Count} 步 · 修复求解 {_outcome.RepairTraces.Count} 次 · 调试步骤 {_steps.Count} 步 · 最终解{feas}（J={_outcome.Evaluation?.J:F2}）";
    }

    private static string BuildSceneInfo(Scenario s, EvaluationResult? refEval, RoutingSolveOutcome outcome)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"图纸 {s.Name} ｜ 房间 {s.Rooms.Count} ｜ 墙 {s.Walls.Count}（管井隔墙 {s.Walls.Count(w => w.IsShaftWall)}）｜ 剪力墙 {s.Walls.Count(w => w.Kind == WallKind.Shear)} ｜ 洁具 {s.Fixtures.Count} ｜ 排水点 {s.Drains.Count} ｜ 立管 {(s.HasStack ? 1 : 0)} ｜ 通气立管 {s.VentStacks.Count}");
        if (refEval != null)
            sb.AppendLine($"参考解：J={refEval.J:F2}（长{refEval.LengthCost:F2} 转{refEval.TurnCost:F2} 穿{refEval.CrossingCost:F2} 贴{refEval.HugCost:F2} 折{refEval.BackCost:F2}）· {(refEval.IsFeasible ? "可行" : "不可行：" + string.Join("；", refEval.Violations.Take(2)))}");
        foreach (var n in s.Notes.Take(6))
            sb.AppendLine(n);
        return sb.ToString().TrimEnd();
    }

    private static List<DebugStep> BuildSteps(Scenario s, RouteNetwork? refNet, EvaluationResult? refEval, RoutingGraph graph, RoutingSolveOutcome outcome)
    {
        var steps = new List<DebugStep>();
        int idx = 0;

        // 0 场景与参考解
        var desc0 = new StringBuilder();
        desc0.AppendLine($"墙 {s.Walls.Count}（其中管井隔墙 {s.Walls.Count(w => w.IsShaftWall)}），剪力墙 {s.Walls.Count(w => w.Kind == WallKind.Shear)}，通气立管障碍 {s.VentStacks.Count}，洁具 {s.Fixtures.Count}，排水点 {s.Drains.Count}，参考管线 {s.RefPipes.Count} 段。");
        if (refEval != null)
        {
            desc0.AppendLine($"参考解（蓝线）：{(refEval.IsFeasible ? "可行" : "不可行")}，J={refEval.J:F2}；总长 {refEval.LengthMm:F1}mm，45°转 {refEval.Turn45Count}，90°转 {refEval.Turn90Count}，穿墙 {refEval.WallCrossingCount}，穿剪 {refEval.ShearCrossingCount}。");
            if (refEval.Violations.Count > 0)
                desc0.AppendLine("参考解违规：" + string.Join("；", refEval.Violations.Take(4)));
        }
        foreach (var n in s.Notes) desc0.AppendLine(n);
        steps.Add(new DebugStep
        {
            Index = idx++,
            Title = "0 · 场景与参考解（蓝线）",
            Description = desc0.ToString().TrimEnd(),
            Kind = DebugStepKind.Scenario,
            GraphNodeCount = graph.Nodes.Count,
            GraphEdgeCount = graph.Edges.Count,
        });

        // 1 候选图
        steps.Add(new DebugStep
        {
            Index = idx++,
            Title = "1 · 八方向候选图（顶部可勾选“候选图”显示灰线）",
            Description = $"过关键点（排水点/立管/墙与禁穿区顶点）作 0°/45°/90°/135° 直线，交点过滤后得到候选节点 {graph.Nodes.Count} 个、可通边 {graph.Edges.Count} 条。\n" +
                          "边已过滤：出房间、沿墙内走、非垂直穿墙、穿越剪力墙端部/拐弯禁穿区、进入通气立管圆、平行墙体且距墙<100mm。\n" +
                          "边权 = Cp×长度 + 穿越价 + 贴边惩罚；已维护每个节点 8 方向邻接。\n" +
                          $"预收缩 (立管120mm内) 后基础图节点仍为 {outcome.BaseGraph.Nodes.Count} 个（收缩节点保留坐标，仅禁止作管件）。",
            Kind = DebugStepKind.CandidateGraph,
            GraphNodeCount = graph.Nodes.Count,
            GraphEdgeCount = graph.Edges.Count,
        });

        // DP 子集快照 / 多排水点启发式生长快照
        bool heuristic = outcome.Solution.Mode == "Heuristic";
        int traceStep = 0;
        int traceTotal = outcome.DpMaskTraces.Count;
        foreach (var mt in outcome.DpMaskTraces)
        {
            traceStep++;
            string label = string.Join(", ", mt.DrainIndices.Select(i => $"D{i}({(i < s.Drains.Count ? s.Drains[i].FixtureType : "?")})"));
            var d = new StringBuilder();
            if (heuristic)
            {
                d.AppendLine($"启发式生长第 {traceStep}/{traceTotal} 步：已连接 {mt.DrainIndices.Length}/{s.Drains.Count} 个排水点；累计启发式代价 = {mt.BestCost:F2}。");
                d.AppendLine($"当前已连接排水点：{label}；当前部分树 {mt.Network.Edges.Count} 条边。");
                d.Append("多排水点（>7 个）采用 Prim 选点 + 方向状态 Dijkstra 接入现有树的启发式；橙线为当前已生成的部分树，橙色高亮圆为已连接排水点。");
            }
            else
            {
                d.AppendLine($"子集掩码 {mt.Mask}，覆盖排水点：{label}。");
                d.AppendLine($"DP 最小代价 = {mt.BestCost:F2}（忽略安装长度约束时的边权+转向+背向折返综合代价），回溯得到 {mt.Network.Edges.Count} 条树边。");
                d.Append("橙线=该子集连到立管的最优部分子树；热力图=该子集在每个候选节点上的最小累积代价（蓝低→红高）；橙色高亮圆=本子集排水点。");
            }
            steps.Add(new DebugStep
            {
                Index = idx++,
                Title = heuristic
                    ? $"启发式 {traceStep}/{traceTotal} · 已连 {mt.DrainIndices.Length}/{s.Drains.Count} 点 · 代价 {mt.BestCost:F2}"
                    : $"DP 子集 [{label}] · 代价 {mt.BestCost:F2}",
                Description = d.ToString(),
                Kind = DebugStepKind.DpMask,
                Network = mt.Network,
                CostField = mt.CostField,
                ActiveDrains = mt.DrainIndices,
                DpCost = mt.BestCost,
                IsHeuristic = heuristic,
                GraphNodeCount = graph.Nodes.Count,
                GraphEdgeCount = graph.Edges.Count,
            });
        }

        // 修复过程快照
        foreach (var rt in outcome.RepairTraces)
        {
            var desc = new StringBuilder();
            desc.Append($"束搜索深度 {rt.Depth}，第 {rt.Sequence} 次求解；");
            desc.Append(rt.RemovedNodes.Count == 0
                ? "已收缩节点：无；"
                : "已收缩节点：" + string.Join(", ", rt.RemovedNodes.OrderBy(x => x).Select(id => $"#{id}@{(id < rt.Graph.Nodes.Count ? rt.Graph.Nodes[id].ToString() : "?")}")) + "；");
            desc.AppendLine();
            var e = rt.Evaluation;
            desc.AppendLine($"J={e.J:F2}（长{e.LengthCost:F2} + 转{e.TurnCost:F2} + 穿{e.CrossingCost:F2} + 贴{e.HugCost:F2} + 折{e.BackCost:F2}）；总长 {e.LengthMm:F1}mm；45°转 {e.Turn45Count}；90°转 {e.Turn90Count}；穿墙 {e.WallCrossingCount}，穿剪 {e.ShearCrossingCount}。");
            desc.Append(rt.Feasible
                ? "安装长度约束全部满足 → 可行解（红线；X 为被收缩节点）。"
                : $"安装长度违规 {e.InstallViolations.Count} 项（红线）：" + string.Join("；", e.Violations.Take(4)));
            steps.Add(new DebugStep
            {
                Index = idx++,
                Title = $"修复 #{rt.Sequence} · 深度{rt.Depth} · {(rt.Feasible ? "可行" : $"违规{e.InstallViolations.Count}项")}{(rt.IsFinal ? " ★最终" : "")}",
                Description = desc.ToString(),
                Kind = DebugStepKind.Repair,
                Network = rt.Network,
                Evaluation = rt.Evaluation,
                RemovedNodes = rt.RemovedNodes.OrderBy(x => x).ToList(),
                Feasible = rt.Feasible,
                IsFinal = rt.IsFinal,
                GraphNodeCount = rt.Graph.Nodes.Count,
                GraphEdgeCount = rt.Graph.Edges.Count,
            });
        }

        // 最终解
        if (outcome.Solution.Success && outcome.Evaluation != null)
        {
            var fe = outcome.Evaluation;
            var finalTrace = outcome.RepairTraces.FirstOrDefault(t => t.IsFinal);
            var fd = new StringBuilder();
            fd.AppendLine($"最终管网：管径 DN50/DN75/DN100 按服务洁具集合推导；线宽区分管径。");
            fd.AppendLine($"J={fe.J:F2}（长度 {fe.LengthCost:F2} + 转向 {fe.TurnCost:F2} + 穿越 {fe.CrossingCost:F2} + 贴边 {fe.HugCost:F2} + 折返 {fe.BackCost:F2}）");
            fd.AppendLine($"总长 {fe.LengthMm:F1}mm；45°转 {fe.Turn45Count}；90°转 {fe.Turn90Count}；穿普通墙 {fe.WallCrossingCount}；穿剪力墙 {fe.ShearCrossingCount}；可行={fe.IsFeasible}");
            fd.Append(fe.Violations.Count == 0 ? "无违规。" : "违规：" + string.Join("；", fe.Violations));
            steps.Add(new DebugStep
            {
                Index = idx++,
                Title = "最终解",
                Description = fd.ToString(),
                Kind = DebugStepKind.Final,
                Network = outcome.Solution.Network,
                Evaluation = fe,
                RemovedNodes = finalTrace?.RemovedNodes.OrderBy(x => x).ToList() ?? new List<int>(),
                Feasible = fe.IsFeasible,
                IsFinal = true,
                GraphNodeCount = graph.Nodes.Count,
                GraphEdgeCount = graph.Edges.Count,
            });
        }
        else if (!string.IsNullOrEmpty(outcome.Solution.Error))
        {
            steps.Add(new DebugStep
            {
                Index = idx++,
                Title = "求解失败",
                Description = outcome.Solution.Error ?? "未知错误",
                Kind = DebugStepKind.Final,
                Feasible = false,
            });
        }
        return steps;
    }

    private static string BuildMetrics(DebugStep step)
    {
        var sb = new StringBuilder();
        if (step.DpCost != null)
            sb.AppendLine($"{(step.IsHeuristic ? "启发式累计代价" : "DP 最小代价")} = {step.DpCost:F2}；子集排水点 = D{string.Join(",D", step.ActiveDrains)}；部分树边数 = {step.Network?.Edges.Count ?? 0}");
        if (step.Evaluation != null)
        {
            var e = step.Evaluation;
            sb.AppendLine($"J = {e.J:F2} = 长度 {e.LengthCost:F2} + 转向 {e.TurnCost:F2} + 穿越 {e.CrossingCost:F2} + 贴边 {e.HugCost:F2} + 折返 {e.BackCost:F2}");
            sb.AppendLine($"总长 {e.LengthMm:F1}mm ｜ 45°转向 {e.Turn45Count} ｜ 90°转向 {e.Turn90Count} ｜ 穿墙 {e.WallCrossingCount} ｜ 穿剪 {e.ShearCrossingCount}");
            sb.Append(e.IsFeasible ? "可行性：可行" : $"可行性：不可行（{e.Violations.Count} 项违规）");
            if (e.Violations.Count > 0 && step.Kind == DebugStepKind.Final)
                sb.AppendLine().Append(string.Join("\n", e.Violations));
        }
        return sb.ToString().TrimEnd();
    }

    private void SetStepIndex(int index)
    {
        if (index < 0 || index >= _steps.Count) return;
        _currentIndex = index;
        var step = _steps[index];
        Canvas.SetStep(step);
        StepTitleText.Text = step.Title;
        StepDescText.Text = step.Description;
        StepMetricsText.Text = BuildMetrics(step);
        StepPosText.Text = $"{index + 1} / {_steps.Count}";
        _suppressEvents = true;
        StepList.SelectedIndex = index;
        StepList.ScrollIntoView(step);
        _suppressEvents = false;
        PrevBtn.IsEnabled = index > 0;
        NextBtn.IsEnabled = index < _steps.Count - 1;
    }

    private void Prev_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (_currentIndex > 0) SetStepIndex(_currentIndex - 1);
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (_currentIndex + 1 < _steps.Count) SetStepIndex(_currentIndex + 1);
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.IsEnabled)
        {
            StopPlayback();
            return;
        }
        if (_steps.Count < 2) return;
        if (_currentIndex >= _steps.Count - 1) SetStepIndex(0);
        _timer.Start();
        PlayBtn.Content = "⏸ 暂停";
    }

    private void StopPlayback()
    {
        if (_timer.IsEnabled) _timer.Stop();
        if (PlayBtn != null) PlayBtn.Content = "▶ 播放";
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (_currentIndex + 1 < _steps.Count) SetStepIndex(_currentIndex + 1);
        else StopPlayback();
    }

    private void StepList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (StepList.SelectedIndex >= 0)
        {
            StopPlayback();
            SetStepIndex(StepList.SelectedIndex);
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        if (e.Key == Key.Left)
        {
            Prev_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            Next_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Space)
        {
            Play_Click(sender, e);
            e.Handled = true;
        }
    }
}
