using Xunit;

// 单测默认并行；但 AppContainer（ADR-0025）是进程级静态状态，AppContainerTests 会 Clear() 供自身隔离 ——
// 并行时会把别的测试类注册的服务清掉（本会话踩过：PluginHostNodeTests 全量跑红、单独跑绿）。
// 与集成测试一致，禁用程序集内测试并行；再用例侧配合「使用前注册」双保险。
[assembly: CollectionBehavior(DisableTestParallelization = true)]

internal static class TestProcessInit
{
    /// <summary>线程池预热（#617/#620）：见 <see cref="SideDesk.TestKit.ThreadPoolWarmup"/> 的成因说明。</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Init() => SideDesk.TestKit.ThreadPoolWarmup.Warm();
}
