using Xunit;

// 单测默认并行；但 AppContainer（ADR-0025）是进程级静态状态，AppContainerTests 会 Clear() 供自身隔离 ——
// 并行时会把别的测试类注册的服务清掉（本会话踩过：PluginHostNodeTests 全量跑红、单独跑绿）。
// 与集成测试一致，禁用程序集内测试并行；再用例侧配合「使用前注册」双保险。
[assembly: CollectionBehavior(DisableTestParallelization = true)]

internal static class TestProcessInit
{
    /// <summary>线程池预热（#617/#620）：见 <see cref="SideDesk.TestKit.ThreadPoolWarmup"/> 的成因说明。</summary>
    /// <remarks>
    /// 顺带固定 i18n 语言（#660 取证副产物）：<c>Lang</c> 的词典表只在 <c>Lang.Init()</c> 里加载，
    /// 而它此前仅由 <c>App.xaml.cs</c>（生产入口）调用 —— 单测从不经过那里，于是 <c>Lang.T()</c>
    /// 在用例里一律回落键名本身。zh-CN 机器上碰巧还能过（旧键映射兜底），英文系统上就整片假红
    /// （真 Windows VM 实测：4 个 ViewModel 用例因 <c>T("settings.windowItemsSummary")</c> 返回键名而失败）。
    /// 固定 zh-CN 与 CI 基线一致，也让断言里的中文文案有准头。
    /// </remarks>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Init()
    {
        SideDesk.TestKit.ThreadPoolWarmup.Warm();
        SideDesk.Framework.Lang.Init("zh-CN");
    }
}
