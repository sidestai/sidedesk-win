using System;
using System.IO;
using System.Linq;
using System.Text;

namespace SideDesk.TestKit;

/// <summary>
/// 失败取证落盘：把 app.log 尾部、crash.log、窗口 Z 序快照打进一个稳定目录
/// （%TEMP%\sidedesk-testkit\artifacts-&lt;用例名&gt;-HHmmss-fff\），CI 上不再「红了但什么都不剩」（#660 的底层缺口）。
/// 落点刻意在 TempEnv.RootDir 下平铺而非 %TEMP%\SideDesk-test 内：test-mode 每次启动会清空
/// SideDesk-test，取证放里面活不过下一个用例拉起新进程；TempEnv 根则享受 24h 陈旧回收兜底。
/// 目录结构稳定，后续 verify.yml 可整体 upload-artifact（接线单独一批，避让在途 PR 改同文件）。
/// 用法：catch { FailureCapture.Capture(nameof(用例), host, ex.Message); throw; }（或经 E2eSession.Capture）。
/// </summary>
public static class FailureCapture
{
    /// <summary>
    /// 采集取证包，返回落盘目录。host 可为 null（进程内测试场景，只采日志与全局窗口快照）。
    /// 所有采集步骤独立兜底：单步失败不影响其余证据落盘，也不向用例抛异常。
    /// </summary>
    public static string Capture(string testName, ProcessHost? host = null, string? reason = null, int appLogTailLines = 300)
    {
        var dir = Path.Combine(TempEnv.RootDir,
            $"artifacts-{Sanitize(testName)}-{DateTime.Now:HHmmss-fff}");
        Directory.CreateDirectory(dir);

        if (reason != null)
            TryStep(dir, "reason.txt", () => File.WriteAllText(Path.Combine(dir, "reason.txt"), reason));

        TryStep(dir, "app.tail.log", () =>
        {
            var src = Path.Combine(ProcessHost.TestModeDir, "Logs", "app.log");
            if (!File.Exists(src)) return;
            var lines = ReadAllLinesShared(src);
            File.WriteAllLines(Path.Combine(dir, "app.tail.log"), lines.TakeLast(appLogTailLines));
        });

        TryStep(dir, "crash.log", () =>
        {
            var src = Path.Combine(ProcessHost.TestModeDir, "Logs", "crash.log");
            if (!File.Exists(src)) return;
            File.WriteAllText(Path.Combine(dir, "crash.log"), ReadAllTextShared(src));
        });

        TryStep(dir, "windows.txt", () =>
        {
            // 宿主还活着就按进程 Dump（含 Z 序）；已退出就退化为全局可见窗口快照
            string dump;
            if (host?.Process is { HasExited: false } p)
                dump = WindowProbe.Dump(p.Id);
            else
                dump = string.Join(Environment.NewLine,
                    WindowProbe.GlobalSnapshot().Select(w => w.ToString()));
            File.WriteAllText(Path.Combine(dir, "windows.txt"), dump);
        });

        return dir;
    }

    /// <summary>单步采集的兜底：取证失败只留一行说明，绝不让「取证」本身把用例的真实异常盖掉</summary>
    private static void TryStep(string dir, string name, Action step)
    {
        try { step(); }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(dir, name + ".failed.txt"), ex.Message); }
            catch { /* 静默: 取证落盘双重失败时已无可为，不能再抛出盖掉用例本体 */ }
        }
    }

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(Path.GetInvalidFileNameChars().Contains(c) ? '_' : c);
        return sb.ToString();
    }

    /// <summary>RuntimeLog 以 AppendAllText 整行写入、不持句柄；读侧仍以 ReadWrite 共享打开，防并发读写瞬时冲突</summary>
    private static string[] ReadAllLinesShared(string path) => ReadAllTextShared(path)
        .Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();

    private static string ReadAllTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }
}
