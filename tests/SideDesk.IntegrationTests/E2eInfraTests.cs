using System;
using System.IO;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// E2E 基建（E2eSession/LogTail/FailureCapture）的示范与验收用例，真拉起 SideDesk.exe。
/// 同时也是 #660 类「红了零取证」的对策验证：Capture 必须落得出证据。
/// </summary>
[Trait("Category", "Integration")]
[Trait("Resource", "Service")]
public class E2eInfraTests
{
    [Fact]
    public async Task E2E_日志等待通道_等到boot完成里程碑()
    {
        await using var s = await E2eSession.StartAsync(nameof(E2E_日志等待通道_等到boot完成里程碑));
        try
        {
            // 等日志里程碑代替裸 sleep：HTTP 就绪 ≠ 首条卡片已渲染，boot done 才是启动完成的权威信号
            var line = await s.Logs.WaitForEntry("startup", "boot done", timeoutMs: 30000);
            Assert.Contains("boot done", line);
        }
        catch (Exception ex)
        {
            s.Capture(ex.Message);
            throw;
        }
    }

    [Fact]
    public async Task E2E_失败取证_Capture落盘含日志尾部与窗口快照()
    {
        await using var s = await E2eSession.StartAsync(nameof(E2E_失败取证_Capture落盘含日志尾部与窗口快照));
        await s.Logs.WaitForEntry("startup", "boot done", timeoutMs: 30000);

        var dir = s.Capture("验收取证路径");
        try
        {
            var appTail = Path.Combine(dir, "app.tail.log");
            var windows = Path.Combine(dir, "windows.txt");
            Assert.True(File.Exists(appTail), $"缺 {appTail}");
            Assert.True(new FileInfo(appTail).Length > 0, "app.tail.log 为空");
            Assert.True(File.Exists(windows), $"缺 {windows}");
            Assert.Equal("验收取证路径", File.ReadAllText(Path.Combine(dir, "reason.txt")));
            Assert.Contains("boot done", File.ReadAllText(appTail));
        }
        finally
        {
            // 本用例的取证是验收行为而非失败留存，自清理不留垃圾；真实失败路径由用例外保留
            Directory.Delete(dir, recursive: true);
        }
    }
}
