using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DrainagePipeRouting.Core.Cost;
using DrainagePipeRouting.Core.Dxf;
using DrainagePipeRouting.Core.Parsing;
using DrainagePipeRouting.Core.Report;
using DrainagePipeRouting.Core.Solver;
using DrainagePipeRouting.Core.Rendering;

Console.OutputEncoding = Encoding.UTF8;

string? inputArg = null, outArg = null, paramsArg = null;
bool noSolve = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--input": inputArg = args[++i]; break;
        case "--out": outArg = args[++i]; break;
        case "--params": paramsArg = args[++i]; break;
        case "--no-solve": noSolve = true; break;
        case "-h":
        case "--help":
            Console.WriteLine("用法: DrainagePipeRouting.Cli [--input <图纸目录或文件>] [--out <输出目录>] [--params <参数.json>] [--no-solve]");
            return 0;
        default:
            Console.Error.WriteLine($"未知参数: {args[i]}");
            return 2;
    }
}

string input = inputArg ?? FindDefaultInput() ?? throw new InvalidOperationException("未找到图纸目录，请用 --input 指定");
string outDir = Path.GetFullPath(outArg ?? "artifacts");
Directory.CreateDirectory(outDir);
Directory.CreateDirectory(Path.Combine(outDir, "svg"));
Directory.CreateDirectory(Path.Combine(outDir, "dxf"));

var p = new CostParameters();
if (paramsArg != null)
{
    var json = File.ReadAllText(paramsArg);
    p = JsonSerializer.Deserialize<CostParameters>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? p;
}

List<string> files;
if (File.Exists(input)) files = new List<string> { input };
else
{
    files = Directory.GetFiles(input)
        .Where(f => f.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
        .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
        .ToList();
}
Console.WriteLine($"输入: {input}  图纸 {files.Count} 张  输出: {outDir}");
Console.WriteLine($"参数: c_p={p.Cp} c_f={p.Cf} w45={p.W45} w90={p.W90} KWall={p.KWall} KShaft={p.KShaft} KShear={p.KShear}");

var results = new List<DrawingRunResult>();
var totalSw = Stopwatch.StartNew();

foreach (var file in files)
{
    var name = Path.GetFileNameWithoutExtension(file);
    Console.WriteLine($"\n=== {name} ===");
    var r = new DrawingRunResult { Name = name };
    try
    {
        var dxfPath = DwgConverter.EnsureDxf(file, Path.Combine(outDir, "dxf"), msg => Console.WriteLine(msg));
        var scenario = ScenarioLoader.LoadFromDxf(dxfPath, name);
        r.Scenario = scenario;
        r.Notes.AddRange(scenario.Notes);
        Console.WriteLine($"场景: 房间{scenario.Rooms.Count} 墙{scenario.Walls.Count} 洁具{scenario.Fixtures.Count} 排水点{scenario.Drains.Count} 立管{(scenario.HasStack ? 1 : 0)} 参考管线{scenario.RefPipes.Count}段");
        foreach (var n in scenario.Notes) Console.WriteLine("  " + n);

        var refNet = ReferenceNetworkBuilder.Build(scenario, out var refNotes);
        r.RefNet = refNet;
        r.Notes.AddRange(refNotes);
        foreach (var n in refNotes) Console.WriteLine("  " + n);
        var refEval = CostEvaluator.Evaluate(scenario, refNet, p);
        r.RefEval = refEval;
        Console.WriteLine($"参考解: J={refEval.J:F2} [长{refEval.LengthCost:F2} 转{refEval.TurnCost:F2} 穿{refEval.CrossingCost:F2} 贴{refEval.HugCost:F2} 折{refEval.BackCost:F2}] 长={refEval.LengthMm:F1}mm 转45={refEval.Turn45Count} 转90={refEval.Turn90Count} 穿墙={refEval.WallCrossingCount} 穿剪={refEval.ShearCrossingCount} 可行={refEval.IsFeasible}");
        foreach (var v in refEval.Violations) Console.WriteLine("  参考违规: " + v);

        if (!noSolve)
        {
            var sw = Stopwatch.StartNew();
            var graph = RoutingGraphBuilder.Build(scenario, p, msg => Console.WriteLine("  " + msg));
            r.GraphNodes = graph.Nodes.Count;
            r.GraphEdges = graph.Edges.Count;
            r.BuildSeconds = sw.Elapsed.TotalSeconds;
            sw.Restart();
            var outcome = RouterPipeline.Solve(scenario, graph, p, 80, msg => Console.WriteLine(msg));
            var sol = outcome.Solution;
            r.SolveSeconds = sw.Elapsed.TotalSeconds;
            if (!sol.Success)
            {
                r.Error = sol.Error;
                Console.WriteLine($"求解失败: {sol.Error} ({r.SolveSeconds:F2}s)");
            }
            else
            {
                r.AlgNet = sol.Network;
                var algEval = outcome.Evaluation ?? CostEvaluator.Evaluate(scenario, sol.Network, p);
                r.AlgEval = algEval;
                var (fwd, bwd) = ReportWriter.Coverage(sol.Network, refNet);
                r.OverlapForward = fwd;
                r.OverlapBackward = bwd;
                Console.WriteLine($"算法解: J={algEval.J:F2} [长{algEval.LengthCost:F2} 转{algEval.TurnCost:F2} 穿{algEval.CrossingCost:F2} 贴{algEval.HugCost:F2} 折{algEval.BackCost:F2}] (Δ={algEval.J - refEval.J:+0.00;-0.00}) 长={algEval.LengthMm:F1}mm 转45={algEval.Turn45Count} 转90={algEval.Turn90Count} 穿墙={algEval.WallCrossingCount} 穿剪={algEval.ShearCrossingCount} 可行={algEval.IsFeasible} 求解={r.SolveSeconds:F2}s 构图={r.BuildSeconds:F2}s 修复轮次={outcome.Iterations} 贴合={fwd:P0}/{bwd:P0}");
                foreach (var v in algEval.Violations) Console.WriteLine("  算法违规: " + v);
                if (Environment.GetEnvironmentVariable("DD_VERBOSE") == "1")
                {
                    Console.WriteLine("  --- 算法管网节点 ---");
                    foreach (var nd in sol.Network.Nodes)
                        Console.WriteLine($"    N{nd.Id} {nd.Position} {(sol.Network.StackNodeIndex == nd.Id ? "[STACK]" : "")} {(sol.Network.DrainNodeIndices.Contains(nd.Id) ? "[DRAIN]" : "")}");
                    Console.WriteLine("  --- 算法管网边 ---");
                    foreach (var ed in sol.Network.Edges)
                        Console.WriteLine($"    E{ed.Id} N{ed.NodeA}-N{ed.NodeB} len={ed.LengthMm:F1} dia={ed.Diameter} crossings={ed.Crossings.Count}");
                    Console.WriteLine("  --- 压缩直管段(管件→管件) ---");
                    var segs = NetworkCompressor.Compress(scenario, sol.Network, p);
                    int si = 0;
                    foreach (var sg in segs)
                        Console.WriteLine($"    S{si++} N{sg.FromNode}{sg.From} -> N{sg.ToNode}{sg.To} len={sg.LengthMm:F1} dia={sg.Diameter}");
                }
            }
        }

        // SVG
        var svg = SvgRenderer.Render(scenario, refNet, refEval, r.AlgNet, r.AlgEval, $"{name}  参考(蓝) vs 算法(红)");
        var svgRel = Path.Combine("svg", name + ".svg").Replace('\\', '/');
        File.WriteAllText(Path.Combine(outDir, svgRel), svg, new UTF8Encoding(false));
        r.SvgRelativePath = svgRel;
    }
    catch (Exception ex)
    {
        r.Error = ex.ToString();
        Console.WriteLine("错误: " + ex.Message);
    }
    results.Add(r);
}

totalSw.Stop();
var htmlPath = Path.Combine(outDir, "report.html");
ReportWriter.WriteHtml(htmlPath, results, p, totalSw.Elapsed.TotalSeconds);
Console.WriteLine($"\n报告: {htmlPath}");
return 0;

static string? FindDefaultInput()
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    for (int i = 0; i < 7 && dir != null; i++, dir = dir.Parent)
    {
        var cand = Path.Combine(dir.FullName, "drawings");
        if (Directory.Exists(cand)) return cand;
    }
    return null;
}
