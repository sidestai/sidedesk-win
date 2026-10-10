using System;
using System.Net.WebSockets;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// E2E 进程级测试（ADR-0004 --test-mode）：真实启动 SideDesk.exe，验证
    /// 干净退出 / HTTP 接口 / WebSocket 桥 / 插件加载。
    /// 与 ProcessLifecycleTests 的区别：这里每个场景自管进程生命周期（自定义超时/等退出）。
    /// </summary>
    [Trait("Category", "Integration")]
    public class E2ETests
    {
        [Fact]
        public async Task E2E_干净退出_超时Shutdown_ExitCode0()
        {
            // 8 秒超时自退出 → 必须是干净 Shutdown（OnExit 走完），退出码 0
            using var host = await ProcessHost.StartAsync(testTimeoutSec: 8);
            var code = await host.WaitForExitAsync(timeoutMs: 30000);
            Assert.Equal(0, code);
            Assert.True(host.ExitedCleanly);
        }

        [Fact]
        public async Task E2E_HTTP根路径有响应()
        {
            using var host = await ProcessHost.StartAsync();
            var resp = await host.Http.GetAsync("/");
            Assert.True((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 500,
                $"unexpected status {(int)resp.StatusCode}");
        }

        [Fact]
        // Linux/Wine 上跑不了：这条桥的服务端是 `HttpListener.AcceptWebSocketAsync`
        // （src/SideDesk/Services/WebSocketServerService.cs:160），升级握手走 Windows 8+
        // http.sys 的 WebSocket API，Wine 的 http.sys 没实现它。
        // 取证：同一档里 `E2E_HTTP根路径有响应` 是绿的（监听在、普通 HTTP 请求能过），
        // 只有升级这一条在握手期间被复位 —— ClientWebSocket 在 InitialFillAsync 报
        // 「I/O 操作被终止」（SocketException），不是连接被拒。
        [Trait("Category", "RequiresWindows")]
        public async Task E2E_WebSocket桥19191可连接()
        {
            using var host = await ProcessHost.StartAsync();
            using var ws = new ClientWebSocket();
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
            await ws.ConnectAsync(new Uri("ws://127.0.0.1:19191/"), cts.Token);
            Assert.Equal(WebSocketState.Open, ws.State);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "test done", cts.Token);
        }

        [Fact]
        public async Task E2E_插件加载完成_日志有PluginLoader行()
        {
            using var host = await ProcessHost.StartAsync();
            var lines = host.ReadAppLog();
            // 断言「插件加载阶段跑过并落了日志」，而非死写某一条结论：
            // 插件目录存在时记 `loaded N plugins`；不存在时 `LoadAllPlugins` 记
            // `plugins directory not found` 后提前返回 —— CI 的测试环境正是后者，
            // 死写 "loaded" 会让测试在无插件目录时误红（#32 合入后 dev 真实发生过）。
            Assert.Contains(lines, l =>
                l.Contains("[PluginLoader] loaded") || l.Contains("[PluginLoader] plugins directory not found"));
        }

        [Fact]
        public async Task E2E_数据隔离_日志目录在临时测试目录()
        {
            using var host = await ProcessHost.StartAsync();
            // 日志读出来本身已证明路径正确；再显式断言目录归属
            Assert.StartsWith(ProcessHost.TestModeDir, host.LogsDir, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(host.ReadAppLog(), l => l.Contains("mode=test"));
        }
    }
}
