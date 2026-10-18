using System.Runtime.CompilerServices;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 集成测试宿主的组合根装配（ADR-0025：登记只发生在 <c>App.OnStartup</c> 一处）。
///
/// <para><b>为什么需要</b>：设置页冒烟测试（模块 / 通用 / 账户 / 工具 / 关于 / 开发者六类）在**测试宿主进程**里
/// 直接构造页面与 ViewModel，而生产装配只发生在应用进程的 <c>App.OnStartup</c> 里（<c>--test-mode</c> 也照常装配，
/// 但那条路径只在被拉起的应用进程内）。于是这些用例渲染到「经组合根取服务」的绑定时就抛
/// 「服务 X 未在组合根登记」——本轮 #270 把第六批服务迁入容器后，一次暴露 35 条（#270 的收尾批）。</para>
///
/// <para><b>为什么整程序集登记一次而不是逐个用例补</b>：失败面横跨六个测试类、六个服务，逐个补必然漏；
/// 而登记**生产默认清单**使测试与生产口径完全一致 —— 将来 <c>AppBootstrap</c> 新增服务，集成测试自动跟随，
/// 不再需要人工同步。（单测侧仍按用例登记最小集合，见 <c>UiRendererTests</c> / <c>ClipboardHistoryNodeTests</c>：
/// 那里测的是节点渲染，登记面越窄越能暴露「忘记登记」。）</para>
///
/// <para>登记项全部是**延迟工厂**，因此本初始化不构造任何服务、不产生副作用。</para>
///
/// <para><b>Settings 与 ProgramRegistryManager 走 RegisterRuntimeInstances 单一出处</b>（#618）：这两项是
/// **运行时实例**（生产由 <c>App.OnStartup</c> 从磁盘 Load 后登记），不在 <c>RegisterDefaults</c> 的延迟工厂清单里。
/// 为使「登记生产默认清单」在它们身上也自动成立，生产与测试宿主同调 <c>AppBootstrap.RegisterRuntimeInstances</c>——
/// 将来新增运行时登记只改那一处，两边自动跟随，从根上消灭「测试宿主静默脱队」（#285/#618 同形态复发）。
/// 测试宿主给**内存实例**而不是 <c>Settings.Load()</c> / <c>ProgramRegistryManager.Load()</c>：测试进程不该
/// 读写真实用户目录（同 <c>SideDesk.Tests/Ui/UiRendererTests</c> 的既有做法）。</para>
/// </summary>
internal static class TestCompositionInit
{
    [ModuleInitializer]
    internal static void RegisterProductionDefaults()
    {
        SideDesk.Composition.AppBootstrap.RegisterDefaults();
        // #618：与生产同走 RegisterRuntimeInstances 单一出处——取内存实例而非 Load()（测试进程不读写真实用户目录）
        SideDesk.Composition.AppBootstrap.RegisterRuntimeInstances(new SideDesk.Settings(), new SideDesk.Models.ProgramRegistryManager());
    }
}
