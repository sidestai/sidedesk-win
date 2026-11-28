using System;
using System.IO;
using System.Linq;
using System.Text;

namespace SideDesk.TestKit;

/// <summary>
/// 失败取证落盘：把 app.log 尾部、crash.log、窗口 Z 序快照打进一个稳定目录
/// （%TEMP%\sidedesk-testkit\artifacts-&lt;用例名&gt;-HHmmss-fff\），CI 上不再「红了但什么都不剩」（#660 的底层缺口）。
/// 落点刻意在 TempEnv.RootDir 下平铺而非会话数据目录内：ProcessHost.Dispose 会回收会话目录
/// （#707 会话化），取证放里面活不过用例结束；TempEnv 根则享受 24h 陈旧回收兜底。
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

        // 日志来源：host 在 → 本会话专属目录（#707）；host 不在（进程内测试）→ 退回最近一个会话目录兜底
        var logsDir = host != null
            ? host.LogsDir
            : LatestSessionLogsDir();

        if (logsDir != null)
        {
            TryStep(dir, "app.tail.log", () =>
            {
                var src = Path.Combine(logsDir, "app.log");
                if (!File.Exists(src)) return;
                var lines = ReadAllLinesShared(src);
                File.WriteAllLines(Path.Combine(dir, "app.tail.log"), lines.TakeLast(appLogTailLines));
            });

            TryStep(dir, "crash.log", () =>
            {
                var src = Path.Combine(logsDir, "crash.log");
                if (!File.Exists(src)) return;
                File.WriteAllText(Path.Combine(dir, "crash.log"), ReadAllTextShared(src));
            });
        }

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

    /// <summary>进程内测试（host 为 null）的日志兜底来源：最近修改的会话目录下 Logs/（#707 会话化后无全局固定目录）</summary>
    private static string? LatestSessionLogsDir()
    {
        try
        {
            var root = E2eScheduler.SessionsDir;
            if (!Directory.Exists(root)) return null;
            var latest = Directory.GetDirectories(root)
                .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                .FirstOrDefault();
            return latest == null ? null : Path.Combine(latest, "Logs");
        }
        catch { return null; }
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
