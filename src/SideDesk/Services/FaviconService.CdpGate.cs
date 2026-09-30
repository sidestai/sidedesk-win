using System;

namespace SideDesk.Services;

/// <summary>
/// <see cref="FaviconService"/> 的 CDP 模式闸（partial——主文件冻结只减不增）：
/// 直连失败后的浏览器兜底仅 CDP 模式启用（产品决策，直推 5c8edf8）；
/// 测试缝隙 CdpModeGateOverride 供无头单测注入（无 Application.Current 时闸恒关会饿死兜底路径）。
/// </summary>
public static partial class FaviconService
{
    /// <summary>CDP 模式闸测试缝隙（ADR-0003 属性形态——ref 程序集剥字段）。</summary>
    internal static Func<bool>? CdpModeGateOverride;

    /// <summary>当前是否允许 CDP 兜底（仅 CDP 模式启用；测试可经缝隙注入）。</summary>
    private static bool IsCdpModeAllowed()
    {
        if (CdpModeGateOverride != null) return CdpModeGateOverride();
        try
        {
            var mode = (System.Windows.Application.Current as App)?.AppSettings?.DataConnectionMode;
            return string.Equals(mode, "cdp", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}
