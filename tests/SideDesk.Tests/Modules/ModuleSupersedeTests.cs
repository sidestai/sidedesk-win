using System;
using System.IO;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 接管（supersede）流程单测（ADR-0019 §3，#214）：接管确认的落盘/幂等/撤销/通知事件，
/// 以及 <see cref="CapabilityRegistry.Validate"/> 的三态分流——
/// 「声明了但未确认」（pending）/「已确认」（通过）/「根本没声明」（not_declared）。
///
/// <para>触静态 <c>DirOverride</c> 接缝，必须与其他用该接缝的类串行（<c>PomodoroServiceSeam</c>）。</para>
/// </summary>
[Collection("PomodoroServiceSeam")]
public class ModuleSupersedeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-sup-" + Guid.NewGuid().ToString("N"));

    public ModuleSupersedeTests()
    {
        Directory.CreateDirectory(_dir);
        ModuleAuthorizationStore.DirOverride = _dir;
    }

    public void Dispose() => ModuleAuthorizationStore.DirOverride = null;

    // ---------- 存储层 ----------

    [Fact]
    public void 接管确认_往返与幂等()
    {
        ModuleAuthorizationStore.SetSupersedeConsent("newmod", "pomodoro.state", "pomodoro");

        var c = ModuleAuthorizationStore.GetSupersedeConsent("newmod", "pomodoro.state");
        Assert.NotNull(c);
        Assert.Equal("pomodoro.state", c!.Capability);
        Assert.Equal("pomodoro", c.PreviousProvider);
        Assert.NotEmpty(c.DecidedAt);

        // 幂等：同一能力重复确认只更新，不产生重复条目（否则 UI 会出现两行同名接管）
        ModuleAuthorizationStore.SetSupersedeConsent("newmod", "pomodoro.state", "pomodoro");
        Assert.Single(ModuleAuthorizationStore.ListSupersedeConsents("newmod"));
    }

    [Fact]
    public void 接管确认_不丢模块授权段()
    {
        ModuleAuthorizationStore.Set("pomodoro",
            ModuleAuthorizationStore.ModuleGrant.Granted, new[] { "timer.*", "config.*" });
        ModuleAuthorizationStore.SetSupersedeConsent("newmod", "pomodoro.state", "pomodoro");

        // 两段同文件互不覆盖：写 supersedes 不能把 modules 段洗掉
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Granted,
            ModuleAuthorizationStore.Get("pomodoro")!.Status);
        Assert.Contains("timer.*", ModuleAuthorizationStore.Get("pomodoro")!.GrantedFamilies);
    }

    [Fact]
    public void 授权写入_不丢接管段()
    {
        ModuleAuthorizationStore.SetSupersedeConsent("newmod", "pomodoro.state", "pomodoro");
        ModuleAuthorizationStore.Set("newmod",
            ModuleAuthorizationStore.ModuleGrant.Granted, new[] { "pomodoro.state" });

        // 反向：写 modules 段不能把 supersedes 段洗掉
        Assert.NotNull(ModuleAuthorizationStore.GetSupersedeConsent("newmod", "pomodoro.state"));
    }

    [Fact]
    public void 接管确认_触发旧提供方通知事件()
    {
        string? gotModule = null, gotCapability = null, gotPrevious = null;
        Action<string, string, string> handler = (m, c, p) => { gotModule = m; gotCapability = c; gotPrevious = p; };
        ModuleAuthorizationStore.Superseded += handler;
        try
        {
            ModuleAuthorizationStore.SetSupersedeConsent("newmod", "dsh.state", "dsh");
        }
        finally
        {
            ModuleAuthorizationStore.Superseded -= handler;
        }

        // ADR-0019 §3「旧提供方被通知」：v1 形态 = 事件 + 审计日志
        Assert.Equal("newmod", gotModule);
        Assert.Equal("dsh.state", gotCapability);
        Assert.Equal("dsh", gotPrevious);
    }

    [Fact]
    public void 撤销接管_清空该能力条目()
    {
        ModuleAuthorizationStore.SetSupersedeConsent("newmod", "pomodoro.state", "pomodoro");
        ModuleAuthorizationStore.RevokeSupersedeConsent("newmod", "pomodoro.state");

        Assert.Null(ModuleAuthorizationStore.GetSupersedeConsent("newmod", "pomodoro.state"));
        Assert.Empty(ModuleAuthorizationStore.ListSupersedeConsents("newmod"));
    }

    [Fact]
    public void 撤销接管_只移除目标能力()
    {
        ModuleAuthorizationStore.SetSupersedeConsent("newmod", "pomodoro.state", "pomodoro");
        ModuleAuthorizationStore.SetSupersedeConsent("newmod", "dsh.state", "dsh");
        ModuleAuthorizationStore.RevokeSupersedeConsent("newmod", "pomodoro.state");

        var rest = ModuleAuthorizationStore.ListSupersedeConsents("newmod");
        Assert.Single(rest);
        Assert.Equal("dsh.state", rest[0].Capability);
    }

    [Fact]
    public void 无接管记录_返回null与空列表()
    {
        Assert.Null(ModuleAuthorizationStore.GetSupersedeConsent("never-seen", "pomodoro.state"));
        Assert.Empty(ModuleAuthorizationStore.ListSupersedeConsents("never-seen"));
    }

    [Fact]
    public void 损坏文件_接管查询按无记录fail_closed()
    {
        File.WriteAllText(Path.Combine(_dir, "module-authorizations.json"), "{ BROKEN");
        Assert.Null(ModuleAuthorizationStore.GetSupersedeConsent("newmod", "pomodoro.state"));
        Assert.Empty(ModuleAuthorizationStore.ListSupersedeConsents("newmod"));
    }

    // ---------- CapabilityRegistry.Validate 三态 ----------

    [Fact]
    public void 声明接管但未确认_报待确认而不是未声明()
    {
        var errors = CapabilityRegistry.Validate("newmod",
            declared: new[] { "pomodoro.state" },
            provided: new[] { "pomodoro.state" },
            supersedes: new[] { "pomodoro.state" },
            supersedeConsent: (_, _) => false);

        Assert.Contains(errors, e => e.StartsWith("capability_supersede_pending"));
        Assert.DoesNotContain(errors, e => e.StartsWith("capability_not_declared"));
    }

    [Fact]
    public void 声明接管且已确认_通过()
    {
        var errors = CapabilityRegistry.Validate("newmod",
            declared: new[] { "pomodoro.state" },
            provided: new[] { "pomodoro.state" },
            supersedes: new[] { "pomodoro.state" },
            supersedeConsent: (m, c) => m == "newmod" && c == "pomodoro.state");

        Assert.Empty(errors);
    }

    [Fact]
    public void 未声明接管_抢注他人能力报未声明()
    {
        var errors = CapabilityRegistry.Validate("newmod",
            declared: new[] { "pomodoro.state" },
            provided: new[] { "pomodoro.state" });

        Assert.Contains(errors, e => e.StartsWith("capability_not_declared"));
        Assert.DoesNotContain(errors, e => e.StartsWith("capability_supersede_pending"));
    }

    [Fact]
    public void 声明接管却没提供该能力_报无效声明()
    {
        // supersedes 声明了 pomodoro.state，provides 里却是 dsh.state —— 一条永远不生效的接管声明
        var errors = CapabilityRegistry.Validate("newmod",
            declared: new[] { "pomodoro.state", "dsh.state" },
            provided: new[] { "dsh.state" },
            supersedes: new[] { "pomodoro.state" });

        Assert.Contains(errors, e => e.StartsWith("capability_supersede_invalid"));
    }

    [Fact]
    public void 提供方查询_命中具体条目与能力族()
    {
        Assert.Equal("pomodoro", CapabilityRegistry.ProviderOf("pomodoro.state"));
        Assert.Equal("dsh", CapabilityRegistry.ProviderOf("dsh.state"));
        Assert.Equal("host", CapabilityRegistry.ProviderOf("timer.arm"));   // 经能力族 timer.* 命中
        Assert.Null(CapabilityRegistry.ProviderOf("nope.nope"));
    }

    [Fact]
    public void 端到端_确认后校验通过_撤销后回到待确认()
    {
        Func<string, string, bool> consentFromStore =
            (m, c) => ModuleAuthorizationStore.GetSupersedeConsent(m, c) != null;
        var declared = new[] { "pomodoro.state" };
        var provided = new[] { "pomodoro.state" };
        var claims = new[] { "pomodoro.state" };

        // 确认前：恒拒（fail-closed）
        Assert.Contains(CapabilityRegistry.Validate("newmod", declared, provided, claims, consentFromStore),
            e => e.StartsWith("capability_supersede_pending"));

        ModuleAuthorizationStore.SetSupersedeConsent("newmod", "pomodoro.state", "pomodoro");
        Assert.Empty(CapabilityRegistry.Validate("newmod", declared, provided, claims, consentFromStore));

        // 撤销 → 回到待确认（接管确认是唯一开关）
        ModuleAuthorizationStore.RevokeSupersedeConsent("newmod", "pomodoro.state");
        Assert.Contains(CapabilityRegistry.Validate("newmod", declared, provided, claims, consentFromStore),
            e => e.StartsWith("capability_supersede_pending"));
    }
}
