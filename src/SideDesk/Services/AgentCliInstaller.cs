using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Framework;

namespace SideDesk.Services;

/// <summary>
/// agent CLI 兜底安装器（#164 / ADR-0024）：把「未找到编码工具」这条死路接上一条修路的路。
/// <para>
/// 四条硬边界（①于 2026-10-07 随 #370 工具市场放宽，其余三条不变，改动前请先读 ADR-0024）：
/// ① 只装**清单声明的 npm 包**（工具市场 agent-tool-market.json 的 install.kind=npm 条目 +
/// <see cref="PackageName"/> 兜底场景），qoder/trae 等 GUI 安装器没有可脚本化的官方入口，不代为发明安装协议；
/// ② 只在用户显式点击后执行——绝不静默安装、绝不在启动/开机时自动装；按钮文案与通知正文都写明将要执行的命令；
/// ③ 不改 npm registry、不做包完整性校验（npm 自身的 integrity 就是来源保证）；
/// ④ install.kind=pip 的包 v1 按 manual 处理（仅官网引导），不代跑 pip。
/// </para>
/// 失败面：回报命令与退出码，且**不改变原有兜底**（文本仍在剪贴板里，不丢）。
/// </summary>
public static class AgentCliInstaller
{
    /// <summary>目标 npm 包名</summary>
    public const string PackageName = "@anthropic-ai/claude-code";

    /// <summary>安装超时（分钟）：跨国拉包可能很慢，10 分钟是"足够长又不至于一直挂着"的取法</summary>
    public const int TimeoutMinutes = 10;

    /// <summary>失败回报里附带的输出尾部长度（通知里放不下整份安装日志）</summary>
    private const int OutputTailLength = 200;

    /// <summary>npm 缺失时的哨兵退出码（区别于 npm 自己返回的任意退出码）</summary>
    public const int ExitCodeNoNpm = -1;

    /// <summary>进程起不来/被杀等宿主侧异常的哨兵退出码</summary>
    public const int ExitCodeHostError = -2;

    /// <summary>
    /// 安装结果：成功与否 + 退出码 + 原始输出 + 实际执行的命令（失败回报要把命令贴出来，便于用户自查）。
    /// </summary>
    public sealed record InstallResult(bool Ok, int ExitCode, string Output, string Command)
    {
        /// <summary>输出尾部（去空白并截断），用于通知正文与状态行</summary>
        public string OutputTail
        {
            get
            {
                var text = (Output ?? "").Trim();
                if (text.Length == 0) return "";
                // 取尾部：安装日志的最后几行才是失败原因所在
                return text.Length <= OutputTailLength ? text : text[^OutputTailLength..];
            }
        }

        /// <summary>npm 缺失（未执行任何命令）</summary>
        public bool IsNoNpm => ExitCode == ExitCodeNoNpm;
    }

    /// <summary>进程执行接缝：文件名 + 参数 → 退出码与合并输出。默认跑真实进程，测试注入替身。</summary>
    public delegate Task<ProcessOutcome> CliRunner(string fileName, string arguments);

    /// <summary>一次进程执行的产出</summary>
    public readonly record struct ProcessOutcome(int ExitCode, string Output);

    /// <summary>
    /// 拆分 PATH 环境变量为目录列表（纯函数，供 <see cref="FindNpm"/> 与测试复用）。
    /// 空段丢弃、两端去空白；顺序保留（PATH 的先后顺序决定谁优先命中）。
    /// </summary>
    public static List<string> SplitPath(string? pathEnv)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(pathEnv)) return list;
        foreach (var seg in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = seg.Trim().Trim('"');
            if (trimmed.Length == 0) continue;
            list.Add(trimmed);
        }
        return list;
    }

    /// <summary>
    /// 定位 npm 可执行文件；找不到返回 null（调用方据此提示"先装 Node.js"，不做顺手装 Node 这种更大的系统级变更）。
    /// <para>Windows 上 npm 是批处理 <c>npm.cmd</c>，<c>Process.Start("npm")</c> 起不来，必须显式解析到文件。</para>
    /// </summary>
    public static string? FindNpm(IEnumerable<string>? pathDirs = null)
    {
        var dirs = pathDirs ?? SplitPath(Environment.GetEnvironmentVariable("PATH"));
        return EnvScanService.ResolveOnPath(dirs, new[] { "npm.cmd", "npm" });
    }

    /// <summary>构造 npm 参数（实际执行用；包名参数化供工具市场复用）</summary>
    public static string BuildArguments() => BuildArguments(PackageName);

    /// <summary>构造指定包的 npm 全局安装参数</summary>
    public static string BuildArguments(string package) => $"install -g {package}";

    /// <summary>
    /// 构造给人看的完整命令行。按钮文案与真实执行共用这一串，避免"说的"和"做的"漂移。
    /// </summary>
    public static string BuildCommandLine(string npmPath) => BuildCommandLine(npmPath, BuildArguments());

    /// <summary>构造给人看的完整命令行（显式参数版，工具市场展示与执行共用）</summary>
    public static string BuildCommandLine(string npmPath, string arguments) => $"\"{npmPath}\" {arguments}";

    /// <summary>
    /// 执行一次 npm 全局安装（不含通知）。npm 缺失时返回 <see cref="ExitCodeNoNpm"/>，命令串为空——
    /// 因为命令无从构造，此时报"没找到 npm"比报一条拼不出来的命令更诚实。
    /// </summary>
    /// <param name="runner">进程执行接缝；默认跑真实 npm</param>
    /// <param name="pathDirs">PATH 目录；默认取进程环境变量（测试注入用）</param>
    public static Task<InstallResult> InstallClaudeAsync(
        CliRunner? runner = null,
        IEnumerable<string>? pathDirs = null)
        => InstallPackageAsync(PackageName, runner, pathDirs);

    /// <summary>
    /// 安装任意 npm 全局包（工具市场入口，#370）：与 claude 兜底同一套超时/日志/失败面约定，
    /// 区别仅在包名。调用方负责"用户显式点击 + 展示真实命令"的前置确认。
    /// </summary>
    public static async Task<InstallResult> InstallPackageAsync(
        string package,
        CliRunner? runner = null,
        IEnumerable<string>? pathDirs = null)
    {
        if (string.IsNullOrWhiteSpace(package))
            throw new ArgumentException("包名不能为空", nameof(package));

        runner ??= RunAsync;
        var npm = FindNpm(pathDirs);
        if (npm == null) return new InstallResult(false, ExitCodeNoNpm, "", "");

        var arguments = BuildArguments(package);
        var command = BuildCommandLine(npm, arguments);
        RuntimeLog.Info("AgentInstall", "start: " + command);
        try
        {
            var outcome = await runner(npm, arguments).ConfigureAwait(false);
            RuntimeLog.Info("AgentInstall", $"exit={outcome.ExitCode}");
            if (!string.IsNullOrWhiteSpace(outcome.Output))
                RuntimeLog.Debug("AgentInstall", outcome.Output);
            return new InstallResult(outcome.ExitCode == 0, outcome.ExitCode, outcome.Output ?? "", command);
        }
        catch (Exception ex)
        {
            RuntimeLog.Warn("AgentInstall", "安装异常: " + ex.Message);
            return new InstallResult(false, ExitCodeHostError, ex.Message, command);
        }
    }

    /// <summary>
    /// 安装并回报（通知入口：noAgent 通知上的按钮走这里）。
    /// 三步通知串行：开始 → 成功/失败。失败只回报命令与退出码，不触碰原有兜底。
    /// </summary>
    public static async Task<InstallResult> InstallAndNotifyAsync(CliRunner? runner = null)
    {
        var result = await InstallClaudeAsync(runner).ConfigureAwait(false);
        if (result.IsNoNpm)
        {
            Notify(Lang.T("agent.install.noNpm"), null);
            return result;
        }
        Notify(result.Ok
                ? Lang.T("agent.install.done")
                : Lang.TF("agent.install.failed", result.ExitCode, result.OutputTail),
            null);
        return result;
    }

    /// <summary>
    /// 默认进程执行：隐藏窗口、重定向 stdout/stderr 合并采集，超时即杀。
    /// 不设 WorkingDirectory（用当前进程目录即可，全局安装与目录无关）。
    /// </summary>
    public static async Task<ProcessOutcome> RunAsync(string fileName, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("进程未启动: " + fileName);
        // 输出与等待并行：先等进程再读输出会在输出填满管道缓冲时死锁
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(TimeoutMinutes));
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
            throw new TimeoutException($"安装超时（{TimeoutMinutes} 分钟）");
        }
        var output = await stdout.ConfigureAwait(false) + Environment.NewLine + await stderr.ConfigureAwait(false);
        return new ProcessOutcome(proc.ExitCode, output);
    }

    /// <summary>发一条本地通知（与 AgentGatewayClient 的通知口径一致：无分组 8 秒，有分组 15 秒）</summary>
    internal static void Notify(string title, string? groupId)
    {
        try
        {
            Composition.AppContainer.Resolve<NotificationService>().Enqueue(new Models.NotificationPayload
            {
                Title = title,
                GroupId = groupId,
                Timeout = groupId == null ? 8 : 15,
            });
        }
        catch { /* 通知层异常不影响安装结果 */ }
    }
}
