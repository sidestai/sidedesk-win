using System;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// 全屏让位 E2E（issue #35）：FakeGameWindow 模拟无边框全屏游戏（topmost 覆盖主显示器），
    /// SideDesk 以 --test-mode --test-with-bars 启动（真实 AppBar 注册 + Z 序，其余副作用仍守卫）。
    ///
    /// 用例①在修复前必红 = bug 自动复现；修复（注册后全屏自查）后转绿。
    ///
    /// ⚠️ 环境分层（CI 实证结论）：窗口 Z 序交互测试依赖交互会话——
    /// GitHub runner 非交互会话上 FakeGameWindow 可见性不可靠（创建成功但随后从 Z 序消失，
    /// SW_SHOW 兜底无效）、ABN_FULLSCREENAPP 通知依赖前台激活（runner 无前台语义）。
    /// 三用例均 SKIP-CI，在**本机交互会话**验证（跑法见类头）；CI 集成保留进程生命周期/HTTP/WS 稳定子集。
    /// 注意：本机跑时需无全屏游戏占用（如正在挂游戏，②③会被环境守卫跳过）。
    /// </summary>
    [Trait("Category", "Integration")]
    [Trait("Resource", "Desktop")]
    public class FullscreenYieldTests
    {
        private const int WaitMs = 15000;

        /// <summary>①游戏先全屏、SideDesk 后启动——ABN_FULLSCREENAPP 已发过不会补发，注册自查必须让位（修复前红）。
        /// 断言语义 = 游戏窗口在全局 Z 序中高于 SideDesk 的每个 AppBar 窄条（遮挡是跨进程 Z 序现象，
        /// "无 topmost"只是单进程代理断言，抓不住"非 topmost 但仍压在游戏上"的形态）。
        /// poll-assert：RegisterAppBar 发生在 MainWindow_Loaded（窗口可见之后），立即断言是竞态。</summary>
        [Fact]
        public async Task E2E_游戏先全屏_后启动SideDesk_AppBar让位不覆盖()
        {
            if (Environment.GetEnvironmentVariable("CI") == "true")
            {
                Console.WriteLine("[SKIP-CI] 模拟全屏窗口在非交互会话可见性不可靠（CI 实证），自查路径在本机交互会话验证");
                return;
            }
            using var game = new FakeGameWindow();
            using var host = await ProcessHost.StartAsync(withBars: true);
            Assert.True(await WaitForBarAsync(host), "侧栏窗口未出现：" + WindowProbe.Dump(GetPid(host)));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < WaitMs)
            {
                if (host.Process is { HasExited: true }) break;
                var bars = WindowProbe.FindEdgeBars(GetPid(host));
                if (bars.Count > 0 && bars.All(b => WindowProbe.IsAboveHwnd(game.Hwnd, b.Hwnd) == true))
                    return; // 让位完成：游戏高于所有 bar
                await Task.Delay(200);
            }
            var gameInfo = WindowProbe.GlobalSnapshot().FirstOrDefault(w => w.Hwnd == game.Hwnd)?.ToString() ?? "game 窗口不在全局 Z 序中（不可见/已销毁）";
            Assert.Fail("AppBar 覆盖在全屏游戏上（注册时序漏洞 #35，游戏应高于全部 bar）：" +
                Environment.NewLine + WindowProbe.Dump(GetPid(host)) +
                Environment.NewLine + gameInfo +
                Environment.NewLine + "--- app.log [AppBar] 行 ---" +
                Environment.NewLine + string.Join(Environment.NewLine, host.ReadAppLog().Where(l => l.Contains("AppBar"))));
        }

        /// <summary>②SideDesk 先启动、游戏后全屏——ABN_FULLSCREENAPP 通知路径让位（现有逻辑回归保护）</summary>
        [Fact]
        // Linux/Wine 上跑不了：让位靠 Shell 广播的 ABN_FULLSCREENAPP 通知，而 Wine 的
        // explorer 没有 AppBar 宿主、从不发这个通知（也没有前台激活语义）。
        // 取证：断言失败时 dump 出的窗口表里 bar 仍是 `[Z1] topmost=True`，
        // 同一份 dump 里还挂着 Wine 自己的「程序异常」对话框（class=#32770）。
        [Trait("Category", "RequiresWindows")]
        public async Task E2E_SideDesk先启动_游戏后全屏_AppBar让位()
        {
            using var host = await ProcessHost.StartAsync(withBars: true);
            Assert.True(await WaitForBarAsync(host), "侧栏窗口未出现");
            // CI 守卫：ABN_FULLSCREENAPP 由 Shell 在全屏应用「前台激活」时广播——
            // GitHub runner 非交互会话无前台语义，通知永不触发，此路径只在本机交互会话验证
            if (Environment.GetEnvironmentVariable("CI") == "true")
            {
                Console.WriteLine("[SKIP-CI] 通知路径需前台激活（交互会话），CI 跳过");
                return;
            }
            // 环境守卫：主动检测环境中是否已有全屏应用（如正在挂游戏）——不能用"bar 非 topmost"倒推，
            // 那会把"置顶逻辑真回归"误判为环境占用而永远假绿。守卫触发时输出可见标记（本地 Console / 失败时随断言可见）。
            if (WindowProbe.HasFullscreenOverlayApp())
            {
                Console.WriteLine("[SKIP] 环境已有全屏应用，通知路径无法验证（CI 干净环境全跑）");
                return;
            }
            Assert.True(WindowProbe.HasTopmostVisibleWindow(GetPid(host)), "启动后应常驻置顶：" + Environment.NewLine + WindowProbe.Dump(GetPid(host)));

            using (var game = new FakeGameWindow())
            {
                await Task.Delay(2000); // 等通知到达与让位完成
                Assert.False(WindowProbe.HasTopmostVisibleWindow(GetPid(host)),
                    "全屏进入后未让位（通知路径）：" + Environment.NewLine + WindowProbe.Dump(GetPid(host)));
            }
        }

        /// <summary>③游戏退出全屏——AppBar 恢复常驻置顶</summary>
        [Fact]
        // Linux/Wine 上跑不了：与上一档同源 —— ABN_FULLSCREENAPP 通知路径 Wine 不发，
        // 于是前置断言「已让位」（`HasTopmostVisibleWindow` 必须为 False）就先红了，
        // 恢复置顶那段根本没机会跑。
        [Trait("Category", "RequiresWindows")]
        public async Task E2E_游戏退出全屏_AppBar恢复置顶()
        {
            using var host = await ProcessHost.StartAsync(withBars: true);
            Assert.True(await WaitForBarAsync(host), "侧栏窗口未出现");
            if (Environment.GetEnvironmentVariable("CI") == "true") { Console.WriteLine("[SKIP-CI] 同用例②（前台激活依赖）"); return; }
            if (WindowProbe.HasFullscreenOverlayApp()) { Console.WriteLine("[SKIP] 环境已有全屏应用（同用例②）"); return; }
            Assert.True(WindowProbe.HasTopmostVisibleWindow(GetPid(host)), "启动后应常驻置顶：" + Environment.NewLine + WindowProbe.Dump(GetPid(host)));

            var game = new FakeGameWindow();
            await Task.Delay(2000);
            Assert.False(WindowProbe.HasTopmostVisibleWindow(GetPid(host)), "前置：已让位");

            game.Dispose(); // 退出全屏
            var restored = false;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < WaitMs)
            {
                if (WindowProbe.HasTopmostVisibleWindow(GetPid(host))) { restored = true; break; }
                await Task.Delay(300);
            }
            Assert.True(restored, "全屏退出后未恢复置顶：" + Environment.NewLine + WindowProbe.Dump(GetPid(host)));
        }

        // ---------- 辅助 ----------

        private static int GetPid(ProcessHost host) => host.Process!.Id;

        /// <summary>等待侧栏窗口出现（with-bars 模式下 ApplyLayout 创建的可见顶级窗口）</summary>
        private static async Task<bool> WaitForBarAsync(ProcessHost host)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < WaitMs)
            {
                if (host.Process is { HasExited: true }) return false;
                if (WindowProbe.Snapshot(GetPid(host)).Any(w => w.Rect.Bottom - w.Rect.Top > 0))
                    return true;
                await Task.Delay(300);
            }
            return false;
        }
    }
}
