using System.Linq;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 宿主能力注册表（ADR-0019 §1/§2）：判据是 capabilities.v1.json（静态半
/// check-module-manifest.ps1 与本类同源）。wildcard 能力族覆盖、host 能力只可消费、
/// 提供方唯一性。
/// </summary>
public class CapabilityRegistryTests
{
    [Fact]
    public void 番茄钟的声明与提供_全部覆盖()
    {
        var errs = CapabilityRegistry.Validate("pomodoro",
            new[] { "timer.*", "config.*" },
            new[] { "pomodoro.state" });
        Assert.Empty(errs);
    }

    [Fact]
    public void wildcard族覆盖具体能力()
    {
        // timer.* 覆盖 timer 下的任何具体能力
        Assert.True(CapabilityRegistry.IsCovered("timer.start"));
        Assert.True(CapabilityRegistry.IsCovered("timer.*"));
        Assert.False(CapabilityRegistry.IsCovered("timer"));
        Assert.False(CapabilityRegistry.IsCovered("made.up"));
    }

    [Fact]
    public void 未登记能力_报capability_not_declared()
    {
        var errs = CapabilityRegistry.Validate("pomodoro",
            new[] { "made.up" }, System.Array.Empty<string>());
        Assert.Single(errs);
        Assert.Contains("capability_not_declared", errs[0]);
    }

    [Fact]
    public void 提供宿主能力_拒绝()
    {
        // timer.* 是 host 拥有的能力族——模块只能消费
        var errs = CapabilityRegistry.Validate("pomodoro",
            System.Array.Empty<string>(), new[] { "timer.start" });
        Assert.Single(errs);
        Assert.Contains("宿主能力", errs[0]);
    }

    [Fact]
    public void 提供他人拥有的能力_拒绝()
    {
        var errs = CapabilityRegistry.Validate("other-module",
            System.Array.Empty<string>(), new[] { "pomodoro.state" });
        Assert.Single(errs);
        Assert.Contains("'pomodoro'", errs[0]);   // 指名真正提供方
    }

    [Fact]
    public void 注册表_包含网关两侧已用的全部能力()
    {
        var e = CapabilityRegistry.Entries;
        Assert.Equal("host", e["timer.*"]);
        Assert.Equal("host", e["config.*"]);
        Assert.Equal("host", e["test.*"]);
        Assert.Equal("pomodoro", e["pomodoro.state"]);
    }
}
