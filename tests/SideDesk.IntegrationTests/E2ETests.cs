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
    ///
    /// 场景体经 <see cref="E2e.Run"/> 统一入口跑：失败自动取证落盘，红了有据可查。
    /// </summary>
    [Trait("Category", "Integration")]
    [Trait("Resource", "Service")]
    public class E2ETests
    {
        [Fact]
        public Task E2E_干净退出_超时Shutdown_ExitCode0() => E2e.Run(
            nameof(E2E_干净退出_超时Shutdown_ExitCode0), async s =>
            {
                // 8 秒超时自退出 → 必须是干净 Shutdown（OnExit 走完），退出码 0
                var code = await s.WaitForExitAsync(timeoutMs: 30000);
                Assert.Equal(0, code);
                Assert.True(s.ExitedCleanly);
            }, testTimeoutSec: 8);

        [Fact]
        public Task E2E_HTTP根路径有响应() => E2e.Run(nameof(E2E_HTTP根路径有响应), async s =>
        {
            var resp = await s.Http.GetAsync("/");
            Assert.True((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 500,
                $"unexpected status {(int)resp.StatusCode}");
        });

        [Fact]
        // 曾在 Wine 下被 RequiresWindows 排除：当时服务端走 `HttpListener.AcceptWebSocketAsync`
        // （Windows 8+ http.sys 的升级 API，Wine 没实现）。自 #614 起传输层改为原始 TcpListener
        // + 自实现 RFC 6455，Windows 与 Wine 行为一致，故排除已摘除、覆盖恢复。
        // 端口取本会话动态分配的 WsPort（#707），不再硬编码 19191——故测试名也不再带端口号。
        public Task E2E_WebSocket桥可连接() => E2e.Run(nameof(E2E_WebSocket桥可连接), async s =>
        {
            using var ws = new ClientWebSocket();
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{s.WsPort}/"), cts.Token);
            Assert.Equal(WebSocketState.Open, ws.State);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "test done", cts.Token);
        });

        [Fact]
        public Task E2E_插件加载完成_日志有PluginLoader行() => E2e.Run(
            nameof(E2E_插件加载完成_日志有PluginLoader行), async s =>
            {
                // 断言「插件加载阶段跑过并落了日志」，而非死写某一条结论：
                // 插件目录存在时记 `loaded N plugins`；不存在时 `LoadAllPlugins` 记
                // `plugins directory not found` 后提前返回 —— CI 的测试环境正是后者，
                // 死写 "loaded" 会让测试在无插件目录时误红（#32 合入后 dev 真实发生过）。
                // 原先是「整读全文件再断言」，会与日志落盘节奏抢跑；改用 LogTail 等到为止。
                await s.Logs.WaitForLine(
                    l => l.Contains("[PluginLoader] loaded") || l.Contains("[PluginLoader] plugins directory not found"),
                    timeoutMs: 30000, what: "PluginLoader 加载结论");
            });

        [Fact]
        // #707 起数据目录改为每会话 GUID 目录，故断言的是「本会话目录」而非固定 %TEMP%\SideDesk-test。
        public Task E2E_数据隔离_日志目录在会话专属目录() => E2e.Run(
            nameof(E2E_数据隔离_日志目录在会话专属目录), async s =>
            {
                // 日志读出来本身已证明路径正确；再显式断言目录归属：本会话目录 + 调度服务会话根下（#707）
                Assert.StartsWith(s.AppDataDir, s.LogsDir, StringComparison.OrdinalIgnoreCase);
                Assert.StartsWith(SideDesk.TestKit.E2eScheduler.SessionsDir, s.AppDataDir, StringComparison.OrdinalIgnoreCase);
                await s.Logs.WaitForLine(l => l.Contains("mode=test"), timeoutMs: 30000, what: "mode=test 行");
            });
    }
}
