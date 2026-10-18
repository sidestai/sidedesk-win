using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;

namespace SideDesk.TestKit
{
    /// <summary>
    /// SideDesk 进程宿主：以 --test-mode 启动 exe（数据隔离到**本会话专属目录**，零窗口/钩子/托盘）
    /// → 等就绪（本会话 HTTP 端口可达） → 提供 HTTP 客户端 → 退出时只清理**本会话**进程与目录。
    /// 集成测试用法：using var host = await ProcessHost.StartAsync();  var resp = await host.Http.GetStringAsync("/");
    ///
    /// <para><b>多会话隔离（#707）</b>：端口（HTTP/WS/MCP/Bus）动态分配、数据目录每会话 GUID、
    /// 进程归属经 session.json 标记——两个 AI 会话并发跑 E2E 互不杀进程、互不清数据、互不抢端口。
    /// 桌面独占档（withBars: true）另经 <see cref="E2eScheduler"/> 排队串行。</para>
    /// </summary>
    public sealed class ProcessHost : IDisposable
    {
        public Process? Process { get; private set; }
        public HttpClient Http { get; }
        public string ExePath { get; }
        /// <summary>本会话数据目录（--test-dir 传入；Logs/Settings/Db 全在其下）</summary>
        public string AppDataDir { get; }
        public string LogsDir => Path.Combine(AppDataDir, "Logs");
        /// <summary>本会话内置 HTTP 端口（动态分配）</summary>
        public int HttpPort { get; }
        /// <summary>本会话 WebSocket 端口（动态分配）</summary>
        public int WsPort { get; }

        private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(5) };
        private readonly E2eLease _lease;
        private readonly string _sessionMetaPath;

        private ProcessHost(string exePath, string appDataDir, int httpPort, int wsPort, E2eLease lease)
        {
            ExePath = exePath;
            AppDataDir = appDataDir;
            HttpPort = httpPort;
            WsPort = wsPort;
            _lease = lease;
            _sessionMetaPath = Path.Combine(appDataDir, "session.json");
            Http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };
        }

        /// <summary>
        /// 启动 SideDesk 进程并等待就绪（内置 HTTP server 可达）。
        /// exePath 为 null 时自动探测常见构建输出路径；
        /// <paramref name="withBars"/> 为 true 时走 Desktop 档（<see cref="E2eScheduler"/> 全局排队）。
        ///
        /// <para><b>换端口重试</b>（#707 并发实测补环）：GetFreeTcpPort 探测与被测进程 bind 之间有
        /// TOCTOU 窗口，两会话并发时可能领到同一端口——后 bind 者 HTTP 起不来（产品侧 bind 失败
        /// 只 log 不退），表现为就绪超时。启动失败（就绪超时/进程早退）换一组端口重试，最多 3 次。</para>
        /// </summary>
        public static async Task<ProcessHost> StartAsync(string? exePath = null, int timeoutMs = 30000,
            int testTimeoutSec = 120, bool withBars = false)
        {
            exePath ??= AutoDetect();
            if (!File.Exists(exePath))
                throw new FileNotFoundException($"SideDesk.exe not found: {exePath}");

            // Desktop 档（真实 AppBar/窗口/钩子）全局排队；Service 档空租约直接并行
            var lease = await E2eScheduler.AcquireAsync(
                withBars ? E2eResourceKind.Desktop : E2eResourceKind.Service).ConfigureAwait(false);

            try
            {
                Exception last = new InvalidOperationException("StartAsync 未尝试");
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        return await StartOnce(exePath, timeoutMs, testTimeoutSec, withBars, lease).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (attempt < 2
                        && (ex is TimeoutException || ex is InvalidOperationException))
                    {
                        // 就绪超时 / 进程早退：大概率端口竞态（见方法注释），换端口重来
                        last = ex;
                    }
                }
                throw last;
            }
            catch
            {
                lease.Dispose(); // 没交付出去的租约必须还（Desktop 档否则死锁整个调度队列）
                throw;
            }
        }

        /// <summary>单次启动尝试：分配目录与端口 → 起进程 → 就绪探测。失败由 StartAsync 决定是否换端口重试。</summary>
        private static async Task<ProcessHost> StartOnce(string exePath, int timeoutMs, int testTimeoutSec,
            bool withBars, E2eLease lease)
        {
            // 会话专属数据目录 + 动态端口（#707 多会话隔离）
            var appData = Path.Combine(E2eScheduler.SessionsDir, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            var httpPort = GetFreeTcpPort();
            var wsPort = GetFreeTcpPort();
            var mcpPort = GetFreeTcpPort();
            var busPort = GetFreeTcpPort();

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--test-mode --test-timeout {testTimeoutSec} --test-dir=\"{appData}\""
                            + (withBars ? " --test-with-bars" : ""),
                WorkingDirectory = Path.GetDirectoryName(exePath)!,
                UseShellExecute = false,
            };
            // 端口全走 SIDESK_* 环境变量（RuntimeConfig 既有机制，issue #39）：
            // HTTP 是 Settings 之外的运维覆盖口（SIDESK_HTTP_PORT，#707），WS/MCP/Bus 同族
            psi.Environment["SIDESK_HTTP_PORT"] = httpPort.ToString();
            psi.Environment["SIDESK_WS_PORT"] = wsPort.ToString();
            psi.Environment["SIDESK_MCP_PORT"] = mcpPort.ToString();
            psi.Environment["SIDESK_BUS_PORT"] = busPort.ToString();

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

                var host = new ProcessHost(exePath, appData, httpPort, wsPort, lease)
                {
                    Process = proc,
                };
                host.WriteSessionMeta(); // 归属标记：owner（测试进程）+ app（被测进程）双 PID

                // 等待内置 HTTP server 就绪（**只探本会话端口**——固定端口时代会探到别的会话实例）
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    if (proc.HasExited)
                        throw new InvalidOperationException($"SideDesk exited prematurely (code {proc.ExitCode})");
                    try
                    {
                        var resp = await SharedHttp.GetAsync($"http://127.0.0.1:{httpPort}/");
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

        /// <summary>归属标记（#707）：ownerPid=测试进程（活则会话在跑），appPid=被测 SideDesk。陈旧清扫按此判生死。</summary>
        private void WriteSessionMeta()
        {
            try
            {
                var meta = new SessionMeta
                {
                    OwnerPid = Environment.ProcessId,
                    AppPid = Process?.Id ?? 0,
                    StartedUtc = DateTime.UtcNow,
                };
                File.WriteAllText(_sessionMetaPath, JsonSerializer.Serialize(meta));
            }
            catch { /* 标记写失败不阻塞测试（清扫兜底按陈旧目录回收） */ }
        }

        /// <summary>探测一个空闲 TCP 端口（bind 0 由内核分配后立即释放）。有极小竞态窗口，启动失败重试可覆盖。</summary>
        private static int GetFreeTcpPort()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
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
                    // **只杀本会话自己的进程**——不再 GetProcessesByName 全杀（#707 多会话互踩根源）
                    Process.Kill(entireProcessTree: true);
                    Process.WaitForExit(5000);
                }
            }
            catch { /* 清理失败不阻塞 */ }
            finally
            {
                Process?.Dispose();
                Http.Dispose();
                _lease.Dispose(); // Desktop 档释放调度锁
                TryCleanupSessionDir();
            }
        }

        /// <summary>会话目录回收：取证已被 FailureCapture 拷走，这里删目录；失败留 24h 陈旧回收兜底</summary>
        private void TryCleanupSessionDir()
        {
            try { Directory.Delete(AppDataDir, true); }
            catch { /* 被占用/半写——PurgeStaleRoots 同款兜底：sweeper 按陈旧目录回收 */ }
        }

        private sealed class SessionMeta
        {
            public int OwnerPid { get; set; }
            public int AppPid { get; set; }
            public DateTime StartedUtc { get; set; }
        }
    }
}
