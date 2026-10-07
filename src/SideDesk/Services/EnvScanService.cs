using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services;

/// <summary>
/// AI 环境体检服务（#61）：CLI 编码工具/运行时依赖探测 + AI 相关硬件扫描。
/// 工具探测走 PATH 目录扫描（零进程派生、纯函数可单测），命中后并行取版本；
/// 硬件走 WMI + GlobalMemoryStatusEx，NVIDIA 显存/驱动经 nvidia-smi 精确化
/// （Win32_VideoController.AdapterRAM 是 uint32，>4GB 显存被截断不可信）。
/// 工具品牌名（claude/node 等）按 i18n 约定属品牌数据值，不接入翻译。
/// </summary>
public static class EnvScanService
{
    /// <summary>探测到的工具信息：Found=false 时 Version/Path 为空；GuiInstalled=null 表示该工具无 GUI 探测定义。</summary>
    public sealed record ToolResult(string Id, string Name, string Category, bool Found, string? Version, string? Path,
        bool? GuiInstalled = null)
    {
        /// <summary>GUI 状态展示片段（无探测定义为 null）："GUI ✓" / "GUI ✗"——符号字形，不属翻译文案</summary>
        public string? GuiFragment => GuiInstalled == null ? null : GuiInstalled == true ? "GUI ✓" : "GUI ✗";
    }

    /// <summary>硬件摘要（AI 相关子集，非全量系统信息）。</summary>
    public sealed record HardwareInfo(
        string? CpuName, int CpuCores, int CpuThreads,
        long RamTotalBytes, long RamAvailableBytes,
        List<GpuInfo> Gpus, string OsVersion, long SystemDiskFreeBytes);

    public sealed record GpuInfo(string Name, string? DriverVersion, long VramBytes, bool VramExact)
    {
        /// <summary>VramExact=false 表示显存来自 WMI 估算（可能被 uint32 截断），仅供参考</summary>
    }

    /// <summary>
    /// 工具探测定义：分类 agent=CLI 编码工具 / runtime=本地推理运行时 / dep=开发依赖。
    /// GuiKeywords/GuiPaths 提供 GUI 版探测（注册表卸载项 DisplayName 关键词 + 常见安装路径），二者均空则只探 CLI。
    /// </summary>
    internal sealed record ToolDef(string Id, string Name, string Category, string[] Exes,
        string[]? GuiKeywords = null, string[]? GuiPaths = null)
    {
        public bool HasGuiProbe => (GuiKeywords is { Length: > 0 }) || (GuiPaths is { Length: > 0 });
    }

    /// <summary>工具探测表：分类 agent=CLI 编码工具 / runtime=本地推理运行时 / dep=开发依赖。</summary>
    internal static readonly ToolDef[] ToolTable =
    {
        // CLI 编码工具（前四家带 GUI 版探测：CLI 与桌面版安装相互独立）
        new("claude",  "Claude Code",  "agent",   new[] { "claude", "claude.cmd" }),
        new("codex",   "Codex CLI",    "agent",   new[] { "codex", "codex.cmd" }),
        new("gemini",  "Gemini CLI",   "agent",   new[] { "gemini", "gemini.cmd" }),
        new("aider",   "Aider",        "agent",   new[] { "aider" }),
        new("opencode","OpenCode",     "agent",   new[] { "opencode", "opencode.cmd" }),
        new("pi",      "Pi",           "agent",   new[] { "pi", "pi.cmd" }),
        new("qoder",   "Qoder",        "agent",   new[] { "qoder", "qoder.cmd" },
            new[] { "Qoder" }, new[] { @"%LocalAppData%\Programs\Qoder\Qoder.exe" }),
        new("workbuddy","WorkBuddy",   "agent",   new[] { "workbuddy", "wbuddy" },
            new[] { "WorkBuddy", "Work Buddy" }, new[] { @"%LocalAppData%\Programs\WorkBuddy\WorkBuddy.exe" }),
        new("doubao",  "豆包",         "agent",   new[] { "doubao", "doubao.cmd" },
            new[] { "豆包", "Doubao" }, new[] { @"%LocalAppData%\Doubao\Doubao.exe", @"%LocalAppData%\Programs\Doubao\Doubao.exe" }),
        new("trae",    "Trae",         "agent",   new[] { "trae", "trae.cmd" },
            new[] { "Trae" }, new[] { @"%LocalAppData%\Programs\Trae\Trae.exe" }),
        // 本地推理运行时（呼应 #44 Foundry Local + Whisper）
        new("ollama",  "Ollama",       "runtime", new[] { "ollama", "ollama.exe" }),
        new("foundry", "Foundry Local","runtime", new[] { "foundry", "foundry.cmd" }),
        // 开发依赖
        new("node",    "Node.js",      "dep",     new[] { "node", "node.exe" }),
        new("npm",     "npm",          "dep",     new[] { "npm", "npm.cmd" }),
        new("pnpm",    "pnpm",         "dep",     new[] { "pnpm", "pnpm.cmd" }),
        new("bun",     "Bun",          "dep",     new[] { "bun", "bun.exe" }),
        new("python",  "Python",       "dep",     new[] { "python", "python3", "python.exe" }),
        new("uv",      "uv",           "dep",     new[] { "uv", "uv.exe" }),
        new("git",     "Git",          "dep",     new[] { "git", "git.exe" }),
        new("dotnet",  ".NET SDK",     "dep",     new[] { "dotnet", "dotnet.exe" }),
        new("ffmpeg",  "FFmpeg",       "dep",     new[] { "ffmpeg", "ffmpeg.exe" }),
    };

    #region 工具探测（纯逻辑，可单测）

    /// <summary>
    /// 在 PATH 目录列表中解析可执行文件位置（纯函数）：逐目录按 exe 名匹配，返回第一个存在的完整路径。
    /// dirSeparator 仅供测试注入；未命中返回 null。Windows 下 PATHEXT 交由 File.Exists 的实际文件名承担。
    /// </summary>
    internal static string? ResolveOnPath(IEnumerable<string> pathDirs, string[] exeNames)
    {
        foreach (var dir in pathDirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            foreach (var exe in exeNames)
            {
                var full = Path.Combine(dir.Trim(), exe);
                try { if (File.Exists(full)) return full; } catch { /* 不可访问目录跳过 */ }
            }
        }
        return null;
    }

    /// <summary>解析 `--version` 输出中的版本号（v1.2.3 / 1.2.3 / node v22.1.0 等形态），取不到返回第一行原文。</summary>
    internal static string ParseVersion(string rawOutput)
    {
        var text = rawOutput?.Trim() ?? "";
        if (text.Length == 0) return "";
        var m = Regex.Match(text, @"v?(\d+(\.\d+)+(-[\w.]+)?)", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value;
        // 单段数字版本（如 codex 1）或无版本号工具：退回首行
        var firstLine = text.Split('\r', '\n')[0].Trim();
        return firstLine.Length > 40 ? firstLine[..40] : firstLine;
    }

    /// <summary>扫描全部工具（PATH 解析 + 已装工具并行取版本 + GUI 版安装探测；单工具 3s 超时、并发限 4）。</summary>
    public static async Task<List<ToolResult>> ScanToolsAsync()
    {
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // 注册表卸载项 DisplayName 一次取全，所有 GUI 探测共用（避免逐工具重复扫注册表）
        var displayNames = await Task.Run(ListInstalledDisplayNames).ConfigureAwait(false);
        var throttle = new SemaphoreSlim(4, 4);

        var tasks = ToolTable.Select(async t =>
        {
            var path = ResolveOnPath(pathDirs, t.Exes);
            string? version = null;
            if (path != null)
            {
                await throttle.WaitAsync().ConfigureAwait(false);
                try { version = await QueryVersionAsync(path).ConfigureAwait(false); }
                finally { throttle.Release(); }
            }
            bool? gui = t.HasGuiProbe ? DetectGuiApp(t, displayNames) : null;
            return new ToolResult(t.Id, t.Name, t.Category, path != null, version, path, gui);
        });
        var results = new List<ToolResult>();
        results.AddRange(await Task.WhenAll(tasks).ConfigureAwait(false));
        return results;
    }

    /// <summary>GUI 版安装探测：已知安装路径存在 或 注册表卸载项 DisplayName 命中关键词，任一即视为已装。</summary>
    internal static bool DetectGuiApp(ToolDef def, IReadOnlyList<string> installedDisplayNames)
    {
        if (def.GuiPaths is { Length: > 0 })
        {
            foreach (var raw in def.GuiPaths)
            {
                try { if (File.Exists(Environment.ExpandEnvironmentVariables(raw))) return true; }
                catch { /* 路径非法跳过 */ }
            }
        }
        return MatchesGuiKeyword(installedDisplayNames, def.GuiKeywords);
    }

    /// <summary>DisplayName 关键词匹配（纯函数）：任一显示名包含任一关键词（忽略大小写）即命中。</summary>
    internal static bool MatchesGuiKeyword(IReadOnlyList<string> displayNames, string[]? keywords)
    {
        if (keywords == null || keywords.Length == 0) return false;
        foreach (var name in displayNames)
        {
            if (string.IsNullOrEmpty(name)) continue;
            foreach (var k in keywords)
            {
                if (name.Contains(k, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    /// <summary>枚举注册表卸载项 DisplayName（HKCU/HKLM/HKLM-WOW6432Node 三处），供 GUI 版探测关键词匹配。</summary>
    private static List<string> ListInstalledDisplayNames()
    {
        var names = new List<string>();
        var roots = new (Microsoft.Win32.RegistryHive Hive, string Path)[]
        {
            (Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Microsoft.Win32.RegistryHive.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Microsoft.Win32.RegistryHive.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (hive, path) in roots)
        {
            try
            {
                using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, Microsoft.Win32.RegistryView.Default);
                using var key = baseKey.OpenSubKey(path);
                if (key == null) continue;
                foreach (var sub in key.GetSubKeyNames())
                {
                    using var sk = key.OpenSubKey(sub);
                    if (sk?.GetValue("DisplayName") is string dn) names.Add(dn);
                }
            }
            catch { /* 单根失败不影响其余 */ }
        }
        return names;
    }

    /// <summary>执行 `tool --version` 取版本（3s 超时；claude/codex 等长启动 CLI 超时即留空，不阻塞整体扫描）。</summary>
    private static async Task<string?> QueryVersionAsync(string exePath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--version",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var read = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var err = proc.StandardError.ReadToEndAsync(cts.Token);
            try { await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { try { proc.Kill(); } catch { } return null; }
            return ParseVersion(await read.ConfigureAwait(false) + " " + await err.ConfigureAwait(false));
        }
        catch { return null; }
    }

    #endregion

    #region 硬件扫描（WMI + Win32，线程池调用避免卡 UI）

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    /// <summary>采集硬件摘要（WMI 较慢，内部已在线程池执行；NVIDIA 显存经 nvidia-smi 精确化）。</summary>
    public static Task<HardwareInfo> ScanHardwareAsync() => Task.Run(() =>
    {
        // CPU
        string? cpuName = null; int cores = 0, threads = Environment.ProcessorCount;
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores FROM Win32_Processor");
            foreach (var o in searcher.Get())
            {
                cpuName = o["Name"] as string;
                if (o["NumberOfCores"] != null) cores += Convert.ToInt32(o["NumberOfCores"]);
                break; // 多槽取第一个即可（消费级场景）
            }
        }
        catch { /* WMI 不可用时留空，不阻塞体检 */ }

        // 内存
        long totalRam = 0, availRam = 0;
        try
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms)) { totalRam = (long)ms.ullTotalPhys; availRam = (long)ms.ullAvailPhys; }
        }
        catch { }

        // GPU：WMI 全量枚举，NVIDIA 的显存/驱动再用 nvidia-smi 覆盖
        var gpus = new List<GpuInfo>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, DriverVersion, AdapterRAM FROM Win32_VideoController");
            foreach (var o in searcher.Get())
            {
                var name = (o["Name"] as string) ?? "Unknown GPU";
                var driver = o["DriverVersion"] as string;
                // AdapterRAM 为 uint32：>4GB 显存会回绕，仅作下限估算
                long ram = o["AdapterRAM"] != null ? Convert.ToInt64(o["AdapterRAM"]) : 0;
                gpus.Add(new GpuInfo(name, driver, ram, VramExact: false));
            }
        }
        catch { }
        // NVIDIA 卡显存/驱动精确化：nvidia-smi 覆盖首张命中卡（record 按值相等，下标遍历防同型号多卡误配）
        var nvidiaSmi = QueryNvidiaSmi();
        if (nvidiaSmi != null)
        {
            for (var i = 0; i < gpus.Count; i++)
            {
                if (!gpus[i].Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) continue;
                gpus[i] = nvidiaSmi with { Name = gpus[i].Name };
                break;
            }
        }

        // 系统盘剩余空间（模型文件动辄数 GB，是本地推理就绪度的一部分）
        long diskFree = 0;
        try
        {
            var sysRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? "C:\\";
            diskFree = new DriveInfo(sysRoot).AvailableFreeSpace;
        }
        catch { }

        var os = Environment.OSVersion;
        var osVer = $"Windows NT {os.Version} (build {Environment.OSVersion.Version.Build})";
        return new HardwareInfo(cpuName, cores, threads, totalRam, availRam, gpus, osVer, diskFree);
    });

    /// <summary>nvidia-smi 查询首张 NVIDIA 卡的精确显存/驱动（失败返回 null）。</summary>
    private static GpuInfo? QueryNvidiaSmi()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=name,memory.total,driver_version --format=csv,noheader",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            var output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(3000)) { try { proc.Kill(); } catch { } return null; }
            // 形如 "NVIDIA GeForce RTX 4090, 24564 MiB, 566.36"
            var parts = output.Split('\n').FirstOrDefault(l => l.Contains("MiB"))?.Split(',');
            if (parts == null || parts.Length < 3) return null;
            var vramMiB = Regex.Match(parts[1], @"\d+").Value;
            return new GpuInfo(parts[0].Trim(), parts[2].Trim(),
                long.TryParse(vramMiB, out var mib) ? mib * 1024 * 1024 : 0, VramExact: true);
        }
        catch { return null; }
    }

    #endregion

    /// <summary>生成纯文本体检报告（复制到剪贴板/发给 AI 助手均用此格式）。文案全走 Lang.T（用户可见）。</summary>
    public static string BuildReport(HardwareInfo hw, List<ToolResult> tools)
        => BuildReportCore(hw, tools, Framework.Lang.T, (key, args) => Framework.Lang.TF(key, args));

    /// <summary>
    /// 报告生成核心（翻译器可注入）：单测注入哑翻译器即可脱离 Lang 全局状态断言结构——
    /// CI 教训（2026-09-21）：测试进程 Lang 字典是否初始化取决于其它测试的执行顺序，属顺序竞态。
    /// </summary>
    internal static string BuildReportCore(HardwareInfo hw, List<ToolResult> tools,
        Func<string, string> T, Func<string, object?[], string> TF)
    {
        var unknown = T("common.unknown");
        var sb = new StringBuilder();
        sb.AppendLine($"== {T("aienv.title")} ==");
        sb.AppendLine(TF("aienv.report.time", new object?[] { $"{DateTime.Now:yyyy-MM-dd HH:mm}", hw.OsVersion }));
        sb.AppendLine();
        sb.AppendLine(T("aienv.report.hwSection"));
        sb.AppendLine(TF("aienv.report.cpu", new object?[] { hw.CpuName ?? unknown, hw.CpuCores, hw.CpuThreads }));
        sb.AppendLine(TF("aienv.report.mem", new object?[] { Format.GB(hw.RamTotalBytes), Format.GB(hw.RamAvailableBytes) }));
        sb.AppendLine(TF("aienv.report.disk", new object?[] { Format.GB(hw.SystemDiskFreeBytes) }));
        if (hw.Gpus.Count == 0) sb.AppendLine(T("aienv.report.gpuNone"));
        foreach (var g in hw.Gpus)
        {
            var vram = g.VramBytes > 0 ? Format.GB(g.VramBytes) : unknown;
            if (!g.VramExact && g.VramBytes > 0) vram = TF("aienv.report.estimate", new object?[] { vram });
            sb.AppendLine(TF("aienv.report.gpu", new object?[]
                { g.Name, vram, string.IsNullOrEmpty(g.DriverVersion) ? unknown : g.DriverVersion }));
        }
        sb.AppendLine();
        foreach (var (cat, sectionKey) in new[]
                 { ("agent", "aienv.report.sectionAgent"), ("runtime", "aienv.report.sectionRuntime"), ("dep", "aienv.report.sectionDep") })
        {
            sb.AppendLine(T(sectionKey));
            foreach (var t in tools.Where(t => t.Category == cat))
            {
                // 带 GUI 探测的工具（qoder/workbuddy/豆包/trae 等）行尾追加 GUI 安装状态
                if (t.GuiFragment != null)
                    sb.AppendLine(t.Found
                        ? TF("aienv.report.foundGui", new object?[] { t.Name, t.Version ?? "", t.GuiFragment })
                        : TF("aienv.report.missingGui", new object?[] { t.Name, t.GuiFragment }));
                else
                    sb.AppendLine(t.Found
                        ? TF("aienv.report.found", new object?[] { t.Name, t.Version ?? "" })
                        : TF("aienv.report.missing", new object?[] { t.Name }));
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static class Format
    {
        public static string GB(long bytes) => bytes > 0 ? $"{bytes / 1024.0 / 1024 / 1024:F1} GB" : "0";
    }
}
