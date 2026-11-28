using SideDesk;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 渲染恢复自重启环回保护纯函数穷举（issue #532）：
/// 突发窗口（60s/3 次）、绝对窗口（600s/6 次）、旧标记格式兼容、脏内容容错。
/// </summary>
public class RenderRecoveryPolicyTests
{
    [Fact]
    public void Decide_首次空标记_允许且计数从一计起()
    {
        var d = RenderRecoveryPolicy.Decide(null, 1_000);

        Assert.True(d.AllowRestart);
        Assert.Equal(1_000, d.Next.WindowStartUnix);
        Assert.Equal(1, d.Next.WindowCount);
        Assert.Equal(1_000, d.Next.LastUnix);
        Assert.Equal(1, d.Next.BurstCount);
    }

    [Fact]
    public void Decide_突发窗口内第4次_抑制()
    {
        // 5s 间隔连打：突发计数 1→2→3 放行，第 4 次撞 60s/3 次上限
        string? marker = null;
        for (int i = 0; i < RenderRecoveryPolicy.MaxRestartsPerBurst; i++)
        {
            var d = RenderRecoveryPolicy.Decide(marker, i * 5);
            Assert.True(d.AllowRestart);
            marker = RenderRecoveryPolicy.Serialize(d.Next);
        }

        var denied = RenderRecoveryPolicy.Decide(marker, 20);

        Assert.False(denied.AllowRestart);
        Assert.Equal(RenderRecoveryPolicy.MaxRestartsPerBurst, denied.Next.BurstCount);
    }

    [Fact]
    public void Decide_突发窗口过期_突发计数归零后允许()
    {
        // 标记停在 t=10（突发计数已满 3）；61s 后突发窗口失效 → 重新放行
        var d = RenderRecoveryPolicy.Decide("0|3|10|3", 10 + RenderRecoveryPolicy.BurstWindowSeconds + 1);

        Assert.True(d.AllowRestart);
        Assert.Equal(1, d.Next.BurstCount);
    }

    [Fact]
    public void Decide_间隔超过突发窗口_绝对窗口仍收敛()
    {
        // 回归用例（#532）：每 90s 一次，突发窗口每次都已过期，原实现在此永不抑制而无限重启。
        // 绝对窗口兜底：600s 内重启满 6 次即无条件停止拉起。
        string? marker = null;
        for (int i = 0; i < RenderRecoveryPolicy.MaxRestartsPerWindow; i++)
        {
            var allowed = RenderRecoveryPolicy.Decide(marker, i * 90);
            Assert.True(allowed.AllowRestart);
            marker = RenderRecoveryPolicy.Serialize(allowed.Next);
        }

        var denied = RenderRecoveryPolicy.Decide(marker, RenderRecoveryPolicy.MaxRestartsPerWindow * 90);

        Assert.False(denied.AllowRestart);
        Assert.Equal(RenderRecoveryPolicy.MaxRestartsPerWindow, denied.Next.WindowCount);
    }

    [Fact]
    public void Decide_绝对窗口过期_重开窗口后允许()
    {
        // 标记：窗口起点 0、窗口内 6 次（已达上限）、突发计数已过期
        var d = RenderRecoveryPolicy.Decide("0|6|450|1", RenderRecoveryPolicy.AbsoluteWindowSeconds + 1);

        Assert.True(d.AllowRestart);
        Assert.Equal(1, d.Next.WindowCount);
        Assert.Equal(RenderRecoveryPolicy.AbsoluteWindowSeconds + 1, d.Next.WindowStartUnix);
    }

    [Fact]
    public void Decide_抑制时标记不推进()
    {
        // 抑制只留证据：不改写窗口/时刻，避免"被抑制期间的静默"反而让突发窗口提前放行
        var d = RenderRecoveryPolicy.Decide("0|3|10|3", 20);

        Assert.False(d.AllowRestart);
        Assert.Equal(0, d.Next.WindowStartUnix);
        Assert.Equal(3, d.Next.WindowCount);
        Assert.Equal(10, d.Next.LastUnix);
        Assert.Equal(3, d.Next.BurstCount);
    }

    [Theory]
    [InlineData("100|2", 100, 2, 100, 2)]   // 旧格式：lastUnix|count，窗口起点与突发计数按它折算
    [InlineData("10|2|20|1", 10, 2, 20, 1)] // 现行四段格式
    public void Parse_兼容两种格式(string content, long windowStart, int windowCount, long last, int burst)
    {
        Assert.Equal(new RenderRecoveryMarker(windowStart, windowCount, last, burst),
            RenderRecoveryPolicy.Parse(content, 999));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("1|2|3")]      // 截断的三段
    [InlineData("a|b|c|d")]    // 段数对但非数字
    public void Parse_脏内容视为全新(string? content)
    {
        Assert.Equal(new RenderRecoveryMarker(500, 0, 0, 0), RenderRecoveryPolicy.Parse(content, 500));
    }

    [Fact]
    public void Serialize_往返一致()
    {
        var marker = new RenderRecoveryMarker(10, 2, 20, 1);

        Assert.Equal("10|2|20|1", RenderRecoveryPolicy.Serialize(marker));
        Assert.Equal(marker, RenderRecoveryPolicy.Parse(RenderRecoveryPolicy.Serialize(marker), 999));
    }
}
