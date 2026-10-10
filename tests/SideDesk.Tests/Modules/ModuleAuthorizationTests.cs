using System;
using System.IO;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 模块授权存储与 Bus 授权维度（ADR-0019 §2 第一/第三时刻，#163）：
/// 授予/拒绝/损坏文件 fail-closed；denied 模块的调用一律 capability_not_granted。
/// </summary>
[Collection("PomodoroServiceSeam")]   // 触静态 DirOverride——与 Bus/E2E 测试串行，防接缝互踩
public class ModuleAuthorizationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-auth-" + Guid.NewGuid().ToString("N"));

    public ModuleAuthorizationTests()
    {
        Directory.CreateDirectory(_dir);
        ModuleAuthorizationStore.DirOverride = _dir;
    }

    public void Dispose() => ModuleAuthorizationStore.DirOverride = null;

    [Fact]
    public void 授权往返_授予与拒绝()
    {
        ModuleAuthorizationStore.Set("pomodoro",
            ModuleAuthorizationStore.ModuleGrant.Granted, new[] { "timer.*", "config.*" });
        var g = ModuleAuthorizationStore.Get("pomodoro");
        Assert.NotNull(g);
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Granted, g!.Status);
        Assert.Contains("timer.*", g.GrantedFamilies);

        ModuleAuthorizationStore.Set("evil", ModuleAuthorizationStore.ModuleGrant.Denied, System.Array.Empty<string>());
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Denied,
            ModuleAuthorizationStore.Get("evil")!.Status);
    }

    [Fact]
    public void 无记录_返回null()
    {
        Assert.Null(ModuleAuthorizationStore.Get("never-seen"));
    }

    [Fact]
    public void 损坏文件_fail_closed按全部未决()
    {
        File.WriteAllText(Path.Combine(_dir, "module-authorizations.json"), "{ BROKEN");
        Assert.Null(ModuleAuthorizationStore.Get("anything"));
    }

    [Fact]
    public void 官方模块种子_授予其声明族()
    {
        ModuleAuthorizationStore.EnsureSeeded("pomodoro", new[] { "timer.*", "config.*" });
        var g = ModuleAuthorizationStore.Get("pomodoro");
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Granted, g!.Status);
        // 二次种子不覆盖已有决定
        ModuleAuthorizationStore.EnsureSeeded("pomodoro", new[] { "http.*" });
        Assert.Contains("timer.*", ModuleAuthorizationStore.Get("pomodoro")!.GrantedFamilies);
        Assert.DoesNotContain("http.*", ModuleAuthorizationStore.Get("pomodoro")!.GrantedFamilies);
    }
}
