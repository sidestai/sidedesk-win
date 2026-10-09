namespace SideDesk;

/// <summary>
/// 启动期回收其他 SideDesk 实例时的等待策略（纯函数，可单测穷举，issue #532）。
/// 原实现无条件 <c>Process.Kill()</c>：渲染恢复链「先拉新实例、后退出旧实例」，
/// 新实例启动即把仍在退出的旧实例杀掉，其退出码变成 TerminateProcess(-1)=0xffffffff。
/// 改为先等旧实例自行退出，超时才判定为残留并终止。
/// </summary>
internal static class StaleInstancePolicy
{
    /// <summary>
    /// 渲染恢复链的握手对象：旧实例此刻正在做 Environment.Exit，给它充足的自退窗口；
    /// 渲染线程已死时 Environment.Exit 可能长时间阻塞，故上限只作为安全阀而非预期路径。
    /// </summary>
    internal const int RecoveryHandshakeWaitMs = 5_000;

    /// <summary>非握手场景（用户手动 / 自启动重复拉起）：只给短暂优雅退出机会，避免拖慢启动。</summary>
    internal const int DefaultGraceWaitMs = 2_000;

    /// <summary>
    /// 返回回收某个实例前应等待的毫秒数：命中握手 PID 用长窗口，其余用短宽限。
    /// <paramref name="handshakePid"/> 为 0 表示当前启动不是渲染恢复链拉起的。
    /// </summary>
    internal static int WaitMsFor(int pid, int handshakePid) =>
        handshakePid != 0 && pid == handshakePid ? RecoveryHandshakeWaitMs : DefaultGraceWaitMs;
}
