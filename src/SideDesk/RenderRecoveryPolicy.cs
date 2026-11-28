using System;

namespace SideDesk;

/// <summary>
/// 渲染恢复标记文件的解析结果（跨进程状态，落在 %LocalAppData%\SideDesk\render-recovery.marker）。
/// 四个量分别回答：本次连败从何时起算、该窗口内已重启几次、上次重启时刻、突发窗口内已重启几次。
/// </summary>
internal readonly record struct RenderRecoveryMarker(long WindowStartUnix, int WindowCount, long LastUnix, int BurstCount);

/// <summary>重启判定结果：<see cref="AllowRestart"/> 为 false 时 <see cref="Next"/> 即维持原状的落盘值。</summary>
internal readonly record struct RenderRecoveryDecision(bool AllowRestart, RenderRecoveryMarker Next);

/// <summary>
/// 渲染线程死亡后的自重启环回保护（纯函数，可单测穷举，issue #532）。
/// 原实现只有一个 60s 突发窗口：失败间隔一旦超过 60s（例如 90s 一次），计数每次归零，
/// 保护永不生效——表现为无限重启。本策略在突发窗口之外补一层绝对窗口（重启次数上限），
/// 使任何间隔下的重启链都收敛。
/// </summary>
internal static class RenderRecoveryPolicy
{
    /// <summary>突发窗口：该时段内重启次数达 <see cref="MaxRestartsPerBurst"/> 即判定为死循环。</summary>
    internal const long BurstWindowSeconds = 60;

    /// <summary>突发窗口内允许的最大重启次数。</summary>
    internal const int MaxRestartsPerBurst = 3;

    /// <summary>绝对窗口：无论间隔多大，该时段内重启总数不得超过 <see cref="MaxRestartsPerWindow"/>。</summary>
    internal const long AbsoluteWindowSeconds = 600;

    /// <summary>绝对窗口内允许的最大重启次数。</summary>
    internal const int MaxRestartsPerWindow = 6;

    /// <summary>
    /// 解析标记内容。容错两种形态：
    /// 现行 <c>windowStart|windowCount|lastUnix|burstCount</c>；
    /// 旧版 <c>lastUnix|count</c>（升级前遗留的标记文件，按"计数全记在突发窗口上"折算）。
    /// 内容为空/截断/非数字一律视为全新（计数归零），避免脏标记永久压制恢复。
    /// </summary>
    internal static RenderRecoveryMarker Parse(string? content, long nowUnix)
    {
        if (string.IsNullOrWhiteSpace(content))
            return new RenderRecoveryMarker(nowUnix, 0, 0, 0);

        var parts = content.Trim().Split('|');
        if (parts.Length == 4
            && long.TryParse(parts[0], out long windowStart)
            && int.TryParse(parts[1], out int windowCount)
            && long.TryParse(parts[2], out long last)
            && int.TryParse(parts[3], out int burstCount))
        {
            return new RenderRecoveryMarker(windowStart, windowCount, last, burstCount);
        }

        if (parts.Length == 2
            && long.TryParse(parts[0], out long legacyLast)
            && int.TryParse(parts[1], out int legacyCount))
        {
            // 旧格式只有"上次重启 | 累计次数"：窗口起点与突发计数都按它折算
            return new RenderRecoveryMarker(legacyLast, legacyCount, legacyLast, legacyCount);
        }

        return new RenderRecoveryMarker(nowUnix, 0, 0, 0);
    }

    /// <summary>
    /// 判定本次渲染失败是否允许自重启，并给出应落盘的下一个标记。
    /// 突发计数超 60s 未更新即归零（原逻辑）；绝对窗口超 600s 则重开窗口。
    /// </summary>
    internal static RenderRecoveryDecision Decide(string? content, long nowUnix)
    {
        var marker = Parse(content, nowUnix);

        int windowCount = nowUnix - marker.WindowStartUnix <= AbsoluteWindowSeconds ? marker.WindowCount : 0;
        long windowStart = windowCount == 0 ? nowUnix : marker.WindowStartUnix;

        int burstCount = nowUnix - marker.LastUnix <= BurstWindowSeconds ? marker.BurstCount : 0;

        bool allow = burstCount < MaxRestartsPerBurst && windowCount < MaxRestartsPerWindow;
        if (!allow)
        {
            // 抑制时不动标记：证据保留，且 60s 突发窗口不会因"被抑制期间的静默"而提前放行
            return new RenderRecoveryDecision(false, new RenderRecoveryMarker(windowStart, windowCount, marker.LastUnix, burstCount));
        }

        return new RenderRecoveryDecision(true, new RenderRecoveryMarker(windowStart, windowCount + 1, nowUnix, burstCount + 1));
    }

    /// <summary>序列化为标记文件内容。</summary>
    internal static string Serialize(RenderRecoveryMarker marker) =>
        $"{marker.WindowStartUnix}|{marker.WindowCount}|{marker.LastUnix}|{marker.BurstCount}";
}
