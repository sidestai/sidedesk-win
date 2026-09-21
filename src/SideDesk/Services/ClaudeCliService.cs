using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services;

/// <summary>
/// Claude Code CLI 任务下发与进度监控（#63 P2）：PATH 解析 claude/claude.cmd →
/// cmd /c claude -p &lt;task&gt; --output-format stream-json --verbose，逐行解析事件流，
/// 以语义事件（Kind+参数）上抛；调用方映射为人话通知（NotificationService）。
/// 解析器为纯函数可单测；支持取消（杀整进程树）。事件语义与人类简短汇报的映射见 DescribeAsync 调用方。
/// </summary>
public static class ClaudeCliService
{
    /// <summary>进度事件：Kind = started/thinking/tool/done/failed/cancelled；Arg 携带工具名/耗时/摘要，Turns 为 result 轮次。</summary>
    public sealed record ProgressEvent(string Kind, string? Arg, double? Seconds, int Turns = 0)
    {
        public string Tool => Arg ?? "";
        public string Summary => Arg ?? "";
    }

    /// <summary>运行结果：ExitOk=claude 正常返回 result 事件；ResultText 为最终答复；TotalSeconds 总耗时。</summary>
    public sealed record RunResult(bool ExitOk, string ResultText, double TotalSeconds, int Turns);

    /// <summary>
    /// 解析一行 stream-json 为语义事件（纯函数）。事件形态（claude -p --output-format stream-json）：
    /// {"type":"system","subtype":"init"} → started；
    /// {"type":"assistant","message":{"content":[{"type":"text","text":...}|{"type":"tool_use","name":...}]}} → text/tool；
    /// {"type":"result","subtype":"success","result":...,"duration_ms":...,"num_turns":...} → done。
    /// 非事件行（空行/心跳/未知类型）返回 null。
    /// </summary>
    internal static ProgressEvent? ParseStreamLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        JsonElement root;
        try { root = JsonSerializer.Deserialize<JsonElement>(line); }
        catch { return null; } // 混入的非 JSON 输出（如 npm 提示）忽略
        if (root.ValueKind != JsonValueKind.Object) return null;
        var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

        switch (type)
        {
            case "system":
                return root.TryGetProperty("subtype", out var st) && st.GetString() == "init"
                    ? new ProgressEvent("started", null, null)
                    : null;
            case "assistant":
                if (!root.TryGetProperty("message", out var msg)) return null;
                if (!msg.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                    return null;
                // 一个 assistant 消息可含多块：优先报 tool_use（人类最关心"正在干什么"），无则报首段文本摘要
                string? toolName = null; string? textPiece = null;
                foreach (var part in content.EnumerateArray())
                {
                    var pt = part.TryGetProperty("type", out var p) ? p.GetString() : null;
                    if (pt == "tool_use" && toolName == null)
                        toolName = part.TryGetProperty("name", out var n) ? n.GetString() : "tool";
                    else if (pt == "text" && textPiece == null && part.TryGetProperty("text", out var tx))
                        textPiece = Truncate(tx.GetString());
                }
                return toolName != null ? new ProgressEvent("tool", toolName, null)
                    : textPiece != null ? new ProgressEvent("thinking", textPiece, null)
                    : null;
            case "result":
                var ok = root.TryGetProperty("subtype", out var rs) && rs.GetString() != "error_during_execution";
                var result = root.TryGetProperty("result", out var rr) ? rr.GetString() : null;
                var seconds = root.TryGetProperty("duration_ms", out var d) && d.TryGetInt64(out var ms)
                    ? ms / 1000.0 : (double?)null;
                var turns = root.TryGetProperty("num_turns", out var nt) && nt.TryGetInt32(out var nv) ? nv : 0;
                return new ProgressEvent(ok ? "done" : "failed", Truncate(result),
                    seconds is null ? null : Math.Round(seconds!.Value, 1), turns);
            default:
                return null;
        }
    }

    private static string? Truncate(string? s, int max = 80)
    {
        if (string.IsNullOrEmpty(s)) return s;
        s = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }

    /// <summary>解析 claude 路径：PATH 目录扫描 claude/claude.cmd（npm 全局装的是 .cmd 垫片）。</summary>
    public static string? ResolveCliPath()
    {
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return EnvScanService.ResolveOnPath(pathDirs, new[] { "claude.cmd", "claude" });
    }

    /// <summary>
    /// 下发任务并监控进度：逐行读取 stdout 解析事件回调 onEvent；返回最终结果。
    /// 取消令牌触发时杀整进程树。claude 未安装抛 InvalidOperationException。
    /// </summary>
    public static async Task<RunResult> RunAsync(string task, Action<ProgressEvent>? onEvent = null,
        CancellationToken ct = default)
    {
        var cli = ResolveCliPath() ?? throw new InvalidOperationException("claude CLI not found on PATH");
        var psi = new ProcessStartInfo
        {
            // .cmd 垫片需经 cmd /c 启动（UseShellExecute=false 直启 .cmd 在 .NET 下不可靠）
            FileName = "cmd.exe",
            Arguments = "/c \"\"" + cli + "\" -p --output-format stream-json --verbose\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,   // 任务经 stdin 传入，规避命令行长度与转义问题
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("failed to start claude CLI");
        var sw = Stopwatch.StartNew();
        var exitOk = false; var resultText = ""; var turns = 0; var sawDone = false;
        try
        {
            await proc.StandardInput.WriteLineAsync(task.AsMemory(), ct);
            proc.StandardInput.Close();

            string? line;
            while (!ct.IsCancellationRequested &&
                   (line = await proc.StandardOutput.ReadLineAsync(ct)) != null)
            {
                var ev = ParseStreamLine(line);
                if (ev == null) continue;
                if (ev.Kind == "done" || ev.Kind == "failed")
                {
                    sawDone = true; exitOk = ev.Kind == "done";
                    resultText = ev.Summary;
                    turns = ev.Turns;
                }
                onEvent?.Invoke(ev);
            }
            if (!sawDone) // 流意外中断（崩溃/被杀）
            {
                exitOk = false;
                onEvent?.Invoke(new ProgressEvent("failed", null, Math.Round(sw.Elapsed.TotalSeconds, 1)));
            }
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
            onEvent?.Invoke(new ProgressEvent("cancelled", null, Math.Round(sw.Elapsed.TotalSeconds, 1)));
            throw;
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        }
        Framework.RuntimeLog.Info("[ClaudeCli] task finished ok=" + exitOk + " secs=" + Math.Round(sw.Elapsed.TotalSeconds, 1));
        return new RunResult(exitOk, resultText, Math.Round(sw.Elapsed.TotalSeconds, 1), turns);
    }
}
