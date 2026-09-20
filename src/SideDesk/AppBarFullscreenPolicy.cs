namespace SideDesk;

/// <summary>AppBar 面对全屏应用的动作（决策纯函数输出，可单测穷举）</summary>
internal enum AppBarFullscreenAction
{
    /// <summary>不动（异屏全屏 / 退出通知但从未让位）</summary>
    None,
    /// <summary>置底让位（同屏全屏进入）</summary>
    Yield,
    /// <summary>恢复常驻置顶（全屏退出且此前让过位）</summary>
    Restore,
}

/// <summary>
/// 全屏让位决策策略（纯函数，issue #35）：
/// ABN_FULLSCREENAPP 通知路径与启动自查路径共用，保证两处行为一致。
/// </summary>
internal static class AppBarFullscreenPolicy
{
    /// <summary>
    /// entering+同屏 → 让位（无论此前是否让过——重复让位幂等）；
    /// 退出+曾让位 → 恢复；退出+从未让位 → 不动（避免虚假恢复干扰 Z 序）；
    /// 进入+异屏 → 不动（副屏全屏视频不应压主屏侧栏）。
    /// </summary>
    internal static AppBarFullscreenAction Decide(bool fullscreenEntering, bool sameMonitor, bool hasYielded) =>
        (fullscreenEntering, sameMonitor, hasYielded) switch
        {
            (true, true, _) => AppBarFullscreenAction.Yield,
            (false, _, true) => AppBarFullscreenAction.Restore,
            _ => AppBarFullscreenAction.None,
        };
}
