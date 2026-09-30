using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.TestKit
{
    /// <summary>
    /// SideDesk 进程宿主：以 --test-mode 启动 exe（数据隔离到 %TEMP%\SideDesk-test，零窗口/钩子/托盘）
    /// → 等就绪（HTTP 可达） → 提供 HTTP 客户端 → 退出时清理。
    /// 集成测试用法：using var host = await ProcessHost.StartAsync();  var resp = await host.Http.GetStringAsync("/");
    /// </summary>
    public sealed class ProcessHost : IDisposable
    {
        public Process? Process { get; private set; }
        public HttpClient Http { get; }
        public string ExePath { get; }
        public string AppDataDir { get; }
        public string LogsDir => Path.Combine(AppDataDir, "Logs");

        private const int HttpPort = 19195;
        private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

        private ProcessHost(string exePath, string appDataDir)
        {
            ExePath = exePath;
            AppDataDir = appDataDir;
            Http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{HttpPort}") };
        }

        /// <summary>test-mode 固定数据目录（与 App.OnStartup 的 --test-mode 重定向一致）</summary>
        public static string TestModeDir => Path.Combine(Path.GetTempPath(), "SideDesk-test");

        /// <summary>
        /// 启动 SideDesk 进程并等待就绪（内置 HTTP server 可达）。
        /// exePath 为 null 时自动探测常见构建输出路径。
        /// </summary>
        public static async Task<ProcessHost> StartAsync(string? exePath = null, int timeoutMs = 30000, int testTimeoutSec = 120, bool withBars = false)
        {
            exePath ??= AutoDetect();
            if (!File.Exists(exePath))
                throw new FileNotFoundException($"SideDesk.exe not found: {exePath}");

            // test-mode：数据目录由 App.OnStartup 重定向到固定临时目录（进程会先清空它保证确定性）
            var appData = TestModeDir;

            // 杀掉可能残留的旧实例（AppBar 单实例机制也会杀，但提前清理更干净）
            foreach (var p in Process.GetProcessesByName("SideDesk"))
            { try { p.Kill(); } catch { } }

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--test-mode --test-timeout {testTimeoutSec}{(withBars ? " --test-with-bars" : "")}",
                WorkingDirectory = Path.GetDirectoryName(exePath)!,
                UseShellExecute = false,
            };

            var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start SideDesk process");

            // 孤儿进程缺口（2026-09-29 实测）：Start 之后、就绪返回之前的**任何**失败路径
            // （典型：ProcessReaper.Attach 抛异常）都会让这个已经活着的 app 无人认领 ——
            // test host 随后崩溃的话，--test-timeout 的自杀逻辑也依赖 app 自己存活，兜不住。
            // 所以这一整段必须整体兜底：失败先回收再抛。
            try
            {
                // 挂 kill-on-close 作业（#54）：宿主异常退出时内核兜底回收本进程及其子进程（隐藏浏览器等）；
                // 必须在进程启动后立即挂载——之后 spawn 的子进程才会自动继承作业
                ProcessReaper.Attach(proc);

                var host = new ProcessHost(exePath, appData)
                {
                    // 此前漏赋值：Process 恒为 null → Dispose 的清理分支永不命中 → 每次集成测试
                    // 都泄漏一个真实 SideDesk.exe（AppBar 窗口+键盘钩子）在桌面上（#54）
                    Process = proc,
                };

                // 等待内置 HTTP server 就绪（轮询 / 端口可达）
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    if (proc.HasExited)
                        throw new InvalidOperationException($"SideDesk exited prematurely (code {proc.ExitCode})");
                    try
                    {
                        var resp = await SharedHttp.GetAsync($"http://127.0.0.1:{HttpPort}/");
                        if (resp.IsSuccessStatusCode || (int)resp.StatusCode >= 400)
                            return host; // 任何 HTTP 响应都说明 server 在跑
                    }
                    catch { /* 还没起来 */ }
                    await Task.Delay(500);
                }

                host.Dispose();
                throw new TimeoutException($"SideDesk HTTP server not ready within {timeoutMs}ms");
            }
            catch
            {
                // app 已启动但未交付：必须带走，否则就是孤儿（曾锁住构建输出数分钟）
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                proc.Dispose();
                throw;
            }
        }

        /// <summary>等待进程自然退出（--test-timeout 到点 Shutdown），返回退出码；超时抛 TimeoutException</summary>
        public async Task<int> WaitForExitAsync(int timeoutMs = 30000)
        {
            if (Process == null) throw new InvalidOperationException("Process not started");
            var sw = Stopwatch.StartNew();
            while (!Process.HasExited)
            {
                if (sw.ElapsedMilliseconds > timeoutMs)
                    throw new TimeoutException($"SideDesk did not exit within {timeoutMs}ms");
                await Task.Delay(200);
            }
            return Process.ExitCode;
        }

        /// <summary>进程退出后是否无残留（Dispose 已清理的场景恒真；用于显式断言）</summary>
        public bool ExitedCleanly => Process is { HasExited: true };

        /// <summary>读取 app.log 的全部行</summary>
        public string[] ReadAppLog()
        {
            var p = Path.Combine(LogsDir, "app.log");
            return File.Exists(p) ? File.ReadAllLines(p) : Array.Empty<string>();
        }

        /// <summary>读取 crash.log（无则返回空数组）</summary>
        public string[] ReadCrashLog()
        {
            var p = Path.Combine(LogsDir, "crash.log");
            return File.Exists(p) ? File.ReadAllLines(p) : Array.Empty<string>();
        }

        private static string AutoDetect()
        {
            var root = FindRepoRoot();
            var candidates = new[]
            {
                Path.Combine(root, "src", "SideDesk", "bin", "Debug", "net10.0-windows10.0.19041", "SideDesk.exe"),
                Path.Combine(root, "src", "SideDesk", "bin", "Release", "net10.0-windows10.0.19041", "SideDesk.exe"),
            };
            return candidates.FirstOrDefault(File.Exists)
                ?? throw new FileNotFoundException($"SideDesk.exe not found in any known path. Build first.");
        }

        /// <summary>仓库根定位。public：测试装配级清扫（IntegrationTests 的 ModuleInitializer）复用，
        /// 不在第二处手抄同一上溯逻辑。</summary>
        public static string FindRepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "SideDesk.slnx")))
                dir = Directory.GetParent(dir)?.FullName;
            return dir ?? throw new InvalidOperationException("Cannot find repo root (SideDesk.slnx)");
        }

        public void Dispose()
        {
            try
            {
                if (Process is { HasExited: false })
                {
                    // 整树杀：SideDesk 可能已拉起隐藏浏览器等子进程，只杀父进程会漏（#54）
                    Process.Kill(entireProcessTree: true);
                    Process.WaitForExit(5000);
                }
            }
            catch { /* 清理失败不阻塞 */ }
            finally
            {
                Process?.Dispose();
                Http.Dispose();
            }
        }
    }
}
