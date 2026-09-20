using System.Linq;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// 进程生命周期集成测试——需要启动真实 SideDesk.exe。
    ///
    /// ⚠️ 当前侵入性说明：
    /// SideDesk 是 GUI 应用，启动时会打开 AppBar 窗口、装键盘钩子。
    /// 此类测试目前标记为 Category=Integration，默认 dotnet test 跳过。
    ///
    /// 运行方式：dotnet test --filter Category=Integration
    /// CI 方式：待 main 加入 --test-mode 后纳入常规 CI（跳过窗口/钩子，仅启动服务层）
    ///
    /// 前置条件：SideDesk.exe 已构建（Debug 或 Release 均可，自动探测）
    /// </summary>
    [Trait("Category", "Integration")]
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
            Assert.Contains(lines, l => l.Contains("mode="));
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
