using System;
using System.IO;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// LogTail 纯文件层用例（不拉真进程）：锚点增量 / 等待命中 / 超时消息 / 分类匹配 / 半行丢弃。
/// </summary>
public class LogTailTests : IDisposable
{
    private readonly string _dir;
    private readonly string _logPath;

    public LogTailTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "sidedesk-logtail-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _logPath = Path.Combine(_dir, "app.log");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 静默: 测试目录清理失败不影响结论 */ }
    }

    [Fact]
    public async Task 等待迟写入的行_超时内命中()
    {
        var tail = new LogTail(_logPath);
        _ = Task.Run(async () =>
        {
            await Task.Delay(500);
            File.AppendAllText(_logPath, "[2026-10-15 10:00:00.000] [INFO] [startup] boot done in 100ms\n");
        });
        var line = await tail.WaitForEntry("startup", "boot done", timeoutMs: 5000);
        Assert.Contains("boot done", line);
    }

    [Fact]
    public async Task 等待超时_抛TimeoutException且消息含目标描述()
    {
        var tail = new LogTail(_logPath);
        var ex = await Assert.ThrowsAsync<TimeoutException>(() =>
            tail.WaitForEntry("startup", "never-appears", timeoutMs: 600));
        Assert.Contains("never-appears", ex.Message);
    }

    [Fact]
    public void Since锚点_只取锚点之后的增量()
    {
        File.AppendAllText(_logPath, "[t] [INFO] [a] first\n");
        var tail = new LogTail(_logPath);
        var mark = tail.Mark();
        Assert.Equal(new[] { "[t] [INFO] [a] first" }, tail.Snapshot());

        File.AppendAllText(_logPath, "[t] [INFO] [a] second\n");
        Assert.Equal(new[] { "[t] [INFO] [a] second" }, tail.Since(mark));
    }

    [Fact]
    public void Since_文件被清空重来_自动从头读()
    {
        File.AppendAllText(_logPath, "[t] [INFO] [a] old-old-old\n");
        var tail = new LogTail(_logPath);
        var mark = tail.Mark();
        // 模拟 test-mode 新一轮启动清空日志：文件变短，旧 mark 越界
        File.WriteAllText(_logPath, "[t] [INFO] [a] new\n");
        Assert.Equal(new[] { "[t] [INFO] [a] new" }, tail.Since(mark));
    }

    [Fact]
    public void 未写完的半行_不计入本轮读取()
    {
        var tail = new LogTail(_logPath);
        File.AppendAllText(_logPath, "[t] [INFO] [a] complete\n[t] [INFO] [a] partial-without-newline");
        Assert.Equal(new[] { "[t] [INFO] [a] complete" }, tail.Snapshot());
    }

    [Fact]
    public void 文件不存在_读为空且Mark为零()
    {
        var tail = new LogTail(_logPath);
        Assert.Equal(0, tail.Mark());
        Assert.Empty(tail.Snapshot());
    }
}
