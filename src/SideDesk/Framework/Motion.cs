using System.Windows;

namespace SideDesk.Framework;

/// <summary>
/// 动效助手（issue #48，L1）：统一尊重系统「减少动效」偏好——
/// Codex 有 prefers-reduced-motion ×72 处适配，本仓对应物是 SystemParameters.ClientAreaAnimation。
/// 使用时长助手构造动画（偏好开启时返回 0，动画瞬时完成且不闪烁）；
/// 资源键 UiAnimDuration 仅供代码侧/插件读取，XAML Storyboard 不得用 DynamicResource 消费它
/// （Style.Seal 强制 Freeze 时间线树，DynamicResource 使 Freezable 不可冻结而抛异常）。
/// </summary>
public static class Motion
{
    /// <summary>动画时长：ReduceMotion 时 0（瞬时完成），否则给定毫秒</summary>
    public static Duration Fade(int milliseconds)
        => SystemPreferences.ReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(milliseconds);

    /// <summary>同步 UiAnimDuration 资源键（XAML Storyboard 消费；Typography.xaml 定义默认 0:0:0.2）</summary>
    public static void ApplyToResources()
    {
        try
        {
            if (Application.Current?.Resources is { } res)
                res["UiAnimDuration"] = SystemPreferences.ReduceMotion
                    ? new Duration(TimeSpan.Zero)
                    : new Duration(TimeSpan.FromMilliseconds(200)); // 类型必须与 XAML 声明的 Duration 一致（DynamicResource 不做转换）
        }
        catch { /* 无 Application（单测）忽略 */ }
    }
}
