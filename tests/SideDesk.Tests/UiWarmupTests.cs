using System.Threading.Tasks;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 场景预热的幂等闸门（#87 分级懒加载）。预热是"顺手提前做"，多跑一次就是把几秒的
/// 初始化成本白付一遍（还会多拉一个浏览器渲染进程），所以"只跑一次"必须是硬保证。
/// 这里只测纯逻辑闸门（不涉及 Dispatcher/UI——那部分靠实机日志验证）。
/// </summary>
public class UiWarmupTests
{
    [Fact]
    public void 未登记的键_不触发()
    {
        Assert.False(UiWarmup.TryBegin("test.unregistered." + System.Guid.NewGuid()));
    }

    [Fact]
    public void 登记后_首次触发通过_重复触发被挡()
    {
        var key = "test.once." + System.Guid.NewGuid();
        UiWarmup.RegisterScene(key, () => Task.CompletedTask);

        Assert.True(UiWarmup.TryBegin(key));    // 首次
        Assert.False(UiWarmup.TryBegin(key));   // 重复
        Assert.False(UiWarmup.TryBegin(key));   // 再重复
    }

    [Fact]
    public void 不同键互不影响()
    {
        var a = "test.a." + System.Guid.NewGuid();
        var b = "test.b." + System.Guid.NewGuid();
        UiWarmup.RegisterScene(a, () => Task.CompletedTask);
        UiWarmup.RegisterScene(b, () => Task.CompletedTask);

        Assert.True(UiWarmup.TryBegin(a));
        Assert.True(UiWarmup.TryBegin(b));    // a 跑过不影响 b
        Assert.False(UiWarmup.TryBegin(a));
    }

    [Fact]
    public void 触发过的键_在耗时表里可见()
    {
        var key = "test.cost." + System.Guid.NewGuid();
        UiWarmup.RegisterScene(key, () => Task.CompletedTask);
        Assert.True(UiWarmup.LastCost.ContainsKey(key));
        Assert.Equal(-1, UiWarmup.LastCost[key]);   // 未执行过标记为 -1
    }
}
