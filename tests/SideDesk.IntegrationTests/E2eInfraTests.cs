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

    [Fact]
    public Task E2E_场景入口_一行起进程到清理() => E2e.Run(nameof(E2E_场景入口_一行起进程到清理), async s =>
    {
        // E2e.Run 把「起进程→等就绪→跑体→清理」压成一次调用，用例不再手搓这段样板
        await s.Logs.WaitForEntry("startup", "boot done", timeoutMs: 30000);
        Assert.False(s.ExitedCleanly);
    });

    [Fact]
    public async Task E2E_场景入口_失败时自动取证落盘()
    {
        // 场景体故意抛异常 → E2e.Run 必须先落取证再原样抛出；
        // 外层用例把异常接住，所以本条用例自身是通过的，验的是「自动取证」这一行为。
        var before = Directory.Exists(TempEnv.RootDir)
            ? Directory.GetDirectories(TempEnv.RootDir, "artifacts-*").Length
            : 0;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            E2e.Run("故意失败的场景", async s =>
            {
                await s.Logs.WaitForEntry("startup", "boot done", timeoutMs: 30000);
                throw new InvalidOperationException("故意失败，验证自动取证");
            }));

        // 原样抛出：用例结论不受取证影响
        Assert.Equal("故意失败，验证自动取证", ex.Message);

        var dirs = Directory.Exists(TempEnv.RootDir)
            ? Directory.GetDirectories(TempEnv.RootDir, "artifacts-*")
            : Array.Empty<string>();
        Assert.True(dirs.Length > before, "E2e.Run 的失败路径没落取证目录");

        // 取证目录名含场景名，且关键证据文件非空
        var newest = dirs.OrderBy(d => Directory.GetLastWriteTimeUtc(d)).Last();
        Assert.Contains("故意失败的场景", Path.GetFileName(newest));
        var appTail = Path.Combine(newest, "app.tail.log");
        Assert.True(File.Exists(appTail), $"缺 {appTail}");
        Assert.True(new FileInfo(appTail).Length > 0, "app.tail.log 为空");
        Assert.Equal("故意失败，验证自动取证", File.ReadAllText(Path.Combine(newest, "reason.txt")));

        // 验收用例自己产生的取证自己清，留给 CI 的只该是真失败的留存
        Directory.Delete(newest, recursive: true);
    }
}
