namespace SideDesk.TestKit;

/// <summary>
/// Wine 档下线程池「按需注入」很慢——#617/#620 的实测：池被占满时 <c>StubHttpServer</c>
/// 连一次请求都收不到（探针 48 个阻塞任务铺满池 → 桩日志 0 条），而隔离环境下跑全量 ×2 全绿。
/// 两相对照说明 CI 上的红是**环境负载**抽干池线程所致：同一台机上 <c>build-test</c> 与
/// <c>build-test-integration</c> 并发跑，两个 Wine 进程互相抢 CPU，按需注入的新线程迟迟不到位，
/// 本地回环 HTTP 的 accept 与完成回调都排不上队，表现为 8s 非确定性超时。
/// 在程序集加载时把池下线抬高并主动铺满，把「建线程」的开销从测试运行期挪到加载期。
/// </summary>
public static class ThreadPoolWarmup
{
    /// <summary>下限目标：远超串行测试的并发峰值，也为被长期任务占用的线程留出余量。</summary>
    internal const int Target = 64;

    /// <summary>抬高 worker / IO 两个池的下限并实际铺满；30s 兜底，超时不阻断测试。</summary>
    public static void Warm()
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, Target), Math.Max(io, Target));

        using var done = new CountdownEvent(Target);
        for (var i = 0; i < Target; i++)
        {
            ThreadPool.QueueUserWorkItem(_ => done.Signal());
        }
        done.Wait(TimeSpan.FromSeconds(30));
    }
}
