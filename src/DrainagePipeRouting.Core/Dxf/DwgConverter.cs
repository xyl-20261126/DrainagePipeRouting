using System.Diagnostics;
using System.Text;

namespace DrainagePipeRouting.Core.Dxf;

/// <summary>用本机 AutoCAD 的 accoreconsole 把 DWG 转成 ASCII DXF（2018 精度 16）。</summary>
public static class DwgConverter
{
    public static string? FindAccoreConsole()
    {
        var roots = new[]
        {
            @"C:\Program Files\Autodesk",
            @"C:\Program Files (x86)\Autodesk",
        };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            var candidates = Directory.GetDirectories(root, "AutoCAD *")
                .Select(d => Path.Combine(d, "accoreconsole.exe"))
                .Where(File.Exists)
                .OrderByDescending(p => p)
                .ToList();
            if (candidates.Count > 0) return candidates[0];
        }
        return null;
    }

    /// <summary>如果 source 是 DXF 直接返回；如果是 DWG 则转换到 cacheDir 下并返回 DXF 路径。</summary>
    public static string EnsureDxf(string sourcePath, string cacheDir, Action<string>? log = null)
    {
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (ext == ".dxf") return sourcePath;
        if (ext != ".dwg") throw new NotSupportedException($"不支持的图纸格式: {sourcePath}");

        Directory.CreateDirectory(cacheDir);
        var dxfPath = Path.Combine(cacheDir, Path.GetFileNameWithoutExtension(sourcePath) + ".dxf");
        if (File.Exists(dxfPath) && File.GetLastWriteTimeUtc(dxfPath) >= File.GetLastWriteTimeUtc(sourcePath))
            return dxfPath;

        var accore = FindAccoreConsole() ?? throw new InvalidOperationException("未找到 AutoCAD accoreconsole.exe，无法转换 DWG。请将图纸另存为 DXF 后重试。");
        var work = Path.Combine(Path.GetTempPath(), "DrainagePipeRouting_conv_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var workDwg = Path.Combine(work, Path.GetFileName(sourcePath));
            File.Copy(sourcePath, workDwg, overwrite: true);
            var workDxf = Path.Combine(work, Path.GetFileNameWithoutExtension(sourcePath) + ".dxf");
            var script = Path.Combine(work, "convert.scr");
            File.WriteAllText(script, $"FILEDIA\n0\nDXFOUT\n{workDxf}\n16\n", new UTF8Encoding(false));

            var psi = new ProcessStartInfo
            {
                FileName = accore,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("/i");
            psi.ArgumentList.Add(workDwg);
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add(script);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 accoreconsole");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(180_000))
            {
                try { proc.Kill(true); } catch { /* ignore */ }
                throw new TimeoutException($"DWG 转 DXF 超时: {sourcePath}");
            }
            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            if (!File.Exists(workDxf))
                throw new InvalidOperationException($"DWG 转 DXF 失败: {sourcePath}\nstdout tail: {Tail(stdout)}\nstderr: {Tail(stderr)}");

            File.Copy(workDxf, dxfPath, overwrite: true);
            log?.Invoke($"已转换 {Path.GetFileName(sourcePath)} -> {dxfPath}");
            return dxfPath;
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { /* ignore */ }
        }
    }

    private static string Tail(string s) => s.Length <= 500 ? s : s[^500..];
}
