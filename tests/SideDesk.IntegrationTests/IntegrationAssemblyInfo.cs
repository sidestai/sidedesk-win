using Xunit;

// 程序集内测试并行仍禁用：xunit 的并行开关是程序集级的，而 Desktop 档（AppBar/Z 序/钩子）
// 无论怎么隔离都要求全机串行，Service 档并行收益又不足以冒混跑风险。
// **跨会话（跨进程）的多会话冲突已由 #707 治理**：E2eScheduler 调度锁（Desktop 档排队）+
// 会话专属数据目录/动态端口（Service 档直接并行），两个 AI 会话并发跑集成档互不干扰。
[assembly: CollectionBehavior(DisableTestParallelization = true)]

internal static class TestProcessInit
{
    /// <summary>线程池预热（#617/#620）：见 <see cref="SideDesk.TestKit.ThreadPoolWarmup"/> 的成因说明。</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Init() => SideDesk.TestKit.ThreadPoolWarmup.Warm();
}
