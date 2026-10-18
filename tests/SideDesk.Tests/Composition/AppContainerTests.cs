using System;
using SideDesk.Composition;
using Xunit;

namespace SideDesk.Tests.Composition;

/// <summary>
/// 组合根（ADR-0025）：注册 / 解析 / 未注册抛错点名 / 工厂的延迟构造 / Clear 隔离。
/// 容器本身是纯逻辑（无 WPF 依赖），不需要 STA。
/// </summary>
public class AppContainerTests : IDisposable
{
    private sealed class Sample { public int Value { get; set; } }
    private sealed class Other { }

    // 用例之间必须隔离：容器是静态的
    public void Dispose() => AppContainer.Clear();

    [Fact]
    public void 登记实例_可按类型取回同一对象()
    {
        AppContainer.Clear();
        var s = new Sample { Value = 7 };
        AppContainer.Register(s);

        Assert.Same(s, AppContainer.Resolve<Sample>());
        Assert.True(AppContainer.IsRegistered<Sample>());
        Assert.Contains(nameof(Sample), AppContainer.RegisteredNames());
    }

    [Fact]
    public void 登记工厂_首次解析才构造且只构造一次()
    {
        AppContainer.Clear();
        var calls = 0;
        AppContainer.Register(() => { calls++; return new Sample { Value = calls }; });

        Assert.Equal(0, calls);                        // 登记不构造
        var a = AppContainer.Resolve<Sample>();
        var b = AppContainer.Resolve<Sample>();
        Assert.Equal(1, calls);                        // 懒且幂等
        Assert.Same(a, b);
        Assert.Equal(1, a.Value);
    }

    [Fact]
    public void 未登记_抛错并点名类型与注册处()
    {
        AppContainer.Clear();
        var ex = Assert.Throws<InvalidOperationException>(() => AppContainer.Resolve<Other>());
        Assert.Contains(nameof(Other), ex.Message);
        Assert.Contains("App.OnStartup", ex.Message);  // 静默降级会把问题拖到运行时深处，故点名注册处
    }

    [Fact]
    public void TryResolve_未登记返回false不抛()
    {
        AppContainer.Clear();
        Assert.False(AppContainer.TryResolve<Sample>(out var s));
        Assert.Null(s);

        AppContainer.Register(new Sample());
        Assert.True(AppContainer.TryResolve<Sample>(out s));
        Assert.NotNull(s);
    }

    [Fact]
    public void 同类型重复登记_后者覆盖前者()
    {
        AppContainer.Clear();
        var first = new Sample { Value = 1 };
        var second = new Sample { Value = 2 };
        AppContainer.Register(first);
        AppContainer.Register(second);

        Assert.Same(second, AppContainer.Resolve<Sample>());
    }

    [Fact]
    public void Clear_清空登记供用例隔离()
    {
        AppContainer.Register(new Sample());
        AppContainer.Register(new Other());
        AppContainer.Clear();

        Assert.False(AppContainer.IsRegistered<Sample>());
        Assert.False(AppContainer.IsRegistered<Other>());
        Assert.Empty(AppContainer.RegisteredNames());
    }

    [Fact]
    public void 登记null_立即抛错()
    {
        AppContainer.Clear();
        Assert.Throws<ArgumentNullException>(() => AppContainer.Register<Sample>((Sample)null!));
        Assert.Throws<ArgumentNullException>(() => AppContainer.Register<Sample>((Func<Sample>)null!));
    }

    [Fact]
    public void 登记的服务_就是生产代码会用的那个()
    {
        // 冒烟：容器能装下真实服务类型（DialogService 无状态，是首个样板）
        AppContainer.Clear();
        AppContainer.Register(new SideDesk.Services.UI.DialogService());
        Assert.NotNull(AppContainer.Resolve<SideDesk.Services.UI.DialogService>());
    }

    [Fact]
    public void RegisterRuntimeInstances_同时登记Settings与ProgramRegistryManager()
    {
        // #618 机制层：运行时实例登记抽成单一出处后，生产（App.OnStartup）与集成测试宿主
        // （TestCompositionInit）共调本函数——本用例钉住它的登记面：新增运行时登记只改这一处，
        // 两边自动跟随；若有人把登记改回内联语句或漏登记，这里先红。
        AppContainer.Clear();
        var settings = new Settings();
        var registry = new SideDesk.Models.ProgramRegistryManager();

        AppBootstrap.RegisterRuntimeInstances(settings, registry);

        Assert.Same(settings, AppContainer.Resolve<Settings>());
        Assert.Same(registry, AppContainer.Resolve<SideDesk.Models.ProgramRegistryManager>());
    }
}
