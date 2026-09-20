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
    /// 断言语义：让位 = SideDesk 无可见 topmost 窗口（HWND_BOTTOM）；恢复 = 有 topmost。
    /// </summary>
    [Trait("Category", "Integration")]
    public class FullscreenYieldTests
    {
        private const int WaitMs = 15000;

        /// <summary>①游戏先全屏、SideDesk 后启动——ABN_FULLSCREENAPP 已发过不会补发，注册自查必须让位（修复前红）</summary>
        [Fact]
        public async Task E2E_游戏先全屏_后启动SideDesk_AppBar让位不覆盖()
        {
            using var game = new FakeGameWindow();
            using var host = await ProcessHost.StartAsync(withBars: true);
            Assert.True(await WaitForBarAsync(host), "侧栏窗口未出现：" + WindowProbe.Dump(GetPid(host)));

            // 游戏仍全屏在前：AppBar 必须已让位置底——不得存在任何可见 topmost 窗口
            Assert.False(WindowProbe.HasTopmostVisibleWindow(GetPid(host)),
                "AppBar 覆盖在全屏游戏上（注册时序漏洞 #35）：" + Environment.NewLine + WindowProbe.Dump(GetPid(host)));
        }

        /// <summary>②SideDesk 先启动、游戏后全屏——ABN_FULLSCREENAPP 通知路径让位（现有逻辑回归保护）</summary>
        [Fact]
        public async Task E2E_SideDesk先启动_游戏后全屏_AppBar让位()
        {
            using var host = await ProcessHost.StartAsync(withBars: true);
            Assert.True(await WaitForBarAsync(host), "侧栏窗口未出现");
            // 环境守卫：本机已有真实全屏应用（如正在挂游戏）时，启动自查会正确让位，
            // "启动后应置顶"前提不成立——通知路径无法在占用环境验证，跳过（CI 干净环境全断言照跑）
            if (!WindowProbe.HasTopmostVisibleWindow(GetPid(host))) return;

            using (var game = new FakeGameWindow())
            {
                await Task.Delay(2000); // 等通知到达与让位完成
                Assert.False(WindowProbe.HasTopmostVisibleWindow(GetPid(host)),
                    "全屏进入后未让位（通知路径）：" + Environment.NewLine + WindowProbe.Dump(GetPid(host)));
            }
        }

        /// <summary>③游戏退出全屏——AppBar 恢复常驻置顶</summary>
        [Fact]
        public async Task E2E_游戏退出全屏_AppBar恢复置顶()
        {
            using var host = await ProcessHost.StartAsync(withBars: true);
            Assert.True(await WaitForBarAsync(host), "侧栏窗口未出现");
            if (!WindowProbe.HasTopmostVisibleWindow(GetPid(host))) return; // 环境守卫（同用例②）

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
