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
/// <para><b>为什么还要补 Settings 与 ProgramRegistryManager</b>：这两项的登记不在
/// <c>AppBootstrap.RegisterDefaults</c> 里，而在 <c>App.OnStartup</c> 中 RegisterDefaults **之后**的
/// 169 / 221 行（顺序要求：服务首次构造前必须已登记）。故「登记生产默认清单」这句在它们身上不自动成立 ——
/// 缺了它们，设置页 ViewModel 构造注入时抛「服务 Settings / ProgramRegistryManager 未在组合根登记」。
/// 取**内存实例**而不是 <c>Settings.Load()</c> / <c>ProgramRegistryManager.Load()</c>：测试进程不该
/// 读写真实用户目录（同 <c>SideDesk.Tests/Ui/UiRendererTests</c> 的既有做法）。</para>
/// </summary>
internal static class TestCompositionInit
{
    [ModuleInitializer]
    internal static void RegisterProductionDefaults()
    {
        SideDesk.Composition.AppBootstrap.RegisterDefaults();
        SideDesk.Composition.AppContainer.Register(new SideDesk.Settings());
        SideDesk.Composition.AppContainer.Register(new SideDesk.Models.ProgramRegistryManager());
    }
}
