using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>按键边沿过滤器单测（#82）：按住自动重复防抖的核心语义。</summary>
public class KeyTransitionFilterTests
{
    [Fact]
    public void 首按跳变true_按住重复false_抬起再按又true()
    {
        var f = new KeyTransitionFilter();
        Assert.True(f.OnKeyDown(0x42), "首按（up→down）应触发");
        Assert.False(f.OnKeyDown(0x42), "按住自动重复不应触发");
        Assert.False(f.OnKeyDown(0x42), "持续重复仍不触发");
        f.OnKeyUp(0x42);
        Assert.True(f.OnKeyDown(0x42), "抬起后再按是新跳变，应触发");
    }

    [Fact]
    public void 多键互不干扰()
    {
        var f = new KeyTransitionFilter();
        Assert.True(f.OnKeyDown(0x42));          // B
        Assert.False(f.OnKeyDown(0x42));         // B 重复
        Assert.True(f.OnKeyDown(0x31), "另一键首按不受 B 状态影响");  // 1
        Assert.False(f.OnKeyDown(0x31));         // 1 重复
    }

    [Fact]
    public void 未按下的抬起无害_重置后全部视为新按()
    {
        var f = new KeyTransitionFilter();
        f.OnKeyUp(0x42); // 多余抬起不抛
        Assert.True(f.OnKeyDown(0x42));
        f.Reset();       // 钩子重装清状态：即使没收到抬起，重置后恢复可触发
        Assert.True(f.OnKeyDown(0x42));
    }
}
