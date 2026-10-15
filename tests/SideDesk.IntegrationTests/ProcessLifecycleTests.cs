using System.Linq;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// 进程生命周期集成测试——以 --test-mode 启动真实 SideDesk.exe（ADR-0004）：
    /// 零窗口/托盘/键盘钩子，数据隔离到本会话专属目录（#707），--test-timeout 兜底自退出。
    /// 服务层（HTTP / WebSocket，端口动态分配 / 日志 / 插件加载）正常运行。
    ///
    /// 运行方式：dotnet test --filter Category=Integration（默认 dotnet test 跳过）
    ///
    /// 前置条件：SideDesk.exe 已构建（Debug 或 Release 均可，自动探测）
    /// </summary>
    [Trait("Category", "Integration")]
    [Trait("Resource", "Service")]
    public class ProcessLifecycleTests : IAsyncLifetime
    {
        private ProcessHost? _host;

        public async Task InitializeAsync()
            => _host = await ProcessHost.StartAsync(timeoutMs: 60000);

        public Task DisposeAsync()
        {
            _host?.Dispose();
            return Task.CompletedTask;
        }

        [Fact]
        public void 进程启动_不崩溃()
        {
            Assert.NotNull(_host);
            Assert.False(_host!.Process!.HasExited);
        }

        [Fact]
        public void app_log_有启动行且含版本与模式()
        {
            var lines = _host!.ReadAppLog();
            Assert.Contains(lines, l => l.Contains("SideDesk starting"));
            Assert.Contains(lines, l => l.Contains("mode=test")); // test-mode 生效标志
        }

        [Fact]
        public void test_mode_跳过更新检查()
        {
            var lines = _host!.ReadAppLog();
            // Velopack 更新流程被守卫：日志中不得出现静默更新检查的痕迹
            Assert.DoesNotContain(lines, l => l.Contains("Silent update"));
        }

        [Fact]
        public void app_log_有启动耗时()
        {
            var lines = _host!.ReadAppLog();
            Assert.Contains(lines, l => l.Contains("boot done in"));
        }

        [Fact]
        public void app_log_无_ERROR()
        {
            var lines = _host!.ReadAppLog();
            var errors = lines.Where(l => l.Contains("[ERROR]")).ToList();
            Assert.True(errors.Count == 0, $"Found {errors.Count} ERROR lines: {string.Join("\n", errors.Take(3))}");
        }
    }
}
