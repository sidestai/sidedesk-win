using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// ExplorerShellWatcher 状态机纯函数穷举：explorer 消失/重启（存在性翻转 + PID 变）/
/// 挂起阈值（连续 2 次无响应）/挂起恢复/稳态零事件，与 AppBarFullscreenPolicy 测试同范式。
/// </summary>
public class ExplorerShellWatcherTests
{
    private static ExplorerShellWatcher.ShellSnapshot S(bool present, bool responsive = true, int pid = 100)
        => new(present, responsive, pid);

    [Fact]
    public void Evaluate_稳态_零事件()
    {
        var kinds = ExplorerShellWatcher.Evaluate(S(true), S(true), 0, out var hang);
        Assert.Empty(kinds);
        Assert.Equal(0, hang);
    }

    [Fact]
    public void Evaluate_任务栏消失_Disappeared()
    {
        var kinds = ExplorerShellWatcher.Evaluate(S(true), S(false, false, 0), 0, out var hang);
        Assert.Equal(new[] { ExplorerShellWatcher.ShellChangeKind.Disappeared }, kinds);
        Assert.Equal(0, hang); // 不存在即无响应性语义，挂起计数清零
    }

    [Fact]
    public void Evaluate_死亡后任务栏回归_Restarted()
    {
        var kinds = ExplorerShellWatcher.Evaluate(S(false, false, 0), S(true, true, 200), 0, out _);
        Assert.Equal(new[] { ExplorerShellWatcher.ShellChangeKind.Restarted }, kinds);
    }

    [Fact]
    public void Evaluate_同在但PID变_Restarted()
    {
        // 轮询间隔没抓到死亡窗口的补判路径：存在性未翻转但归属进程已换
        var kinds = ExplorerShellWatcher.Evaluate(S(true, true, 100), S(true, true, 200), 0, out _);
        Assert.Equal(new[] { ExplorerShellWatcher.ShellChangeKind.Restarted }, kinds);
    }

    [Fact]
    public void Evaluate_首帧PID基线_不误报Restarted()
    {
        // 初始快照 pid=0（尚未观测），首帧取到真实 PID 不算重启
        var kinds = ExplorerShellWatcher.Evaluate(S(true, true, 0), S(true, true, 100), 0, out _);
        Assert.Empty(kinds);
    }

    [Fact]
    public void Evaluate_单次无响应_未达挂起阈值()
    {
        var kinds = ExplorerShellWatcher.Evaluate(S(true), S(true, false), 0, out var hang);
        Assert.Empty(kinds);
        Assert.Equal(1, hang);
    }

    [Fact]
    public void Evaluate_连续两次无响应_HangDetected()
    {
        var kinds = ExplorerShellWatcher.Evaluate(S(true, false), S(true, false), 1, out var hang);
        Assert.Equal(new[] { ExplorerShellWatcher.ShellChangeKind.HangDetected }, kinds);
        Assert.Equal(2, hang);
    }

    [Fact]
    public void Evaluate_持续挂起_不重复报事件()
    {
        var kinds = ExplorerShellWatcher.Evaluate(S(true, false), S(true, false), 2, out var hang);
        Assert.Empty(kinds);
        Assert.Equal(3, hang);
    }

    [Fact]
    public void Evaluate_挂起后恢复响应_HangRecovered()
    {
        var kinds = ExplorerShellWatcher.Evaluate(S(true, false), S(true), 2, out var hang);
        Assert.Equal(new[] { ExplorerShellWatcher.ShellChangeKind.HangRecovered }, kinds);
        Assert.Equal(0, hang);
    }

    [Fact]
    public void Evaluate_挂起中任务栏消失_只报Disappeared()
    {
        // 挂起计数因不存在而清零，但恢复响应条件不成立 → 不叠加 HangRecovered
        var kinds = ExplorerShellWatcher.Evaluate(S(true, false), S(false, false, 0), 2, out var hang);
        Assert.Equal(new[] { ExplorerShellWatcher.ShellChangeKind.Disappeared }, kinds);
        Assert.Equal(0, hang);
    }
}
