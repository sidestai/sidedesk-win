using Microsoft.Win32;

namespace SideDesk.Framework;

/// <summary>
/// 系统环境偏好（issue #48，L1 无障碍三件套）：高对比度 / 减少动效 / 文本缩放。
/// 借鉴 Codex 的响应式体系（reCodex 采集实测：forced-colors ×16、prefers-reduced-motion ×72）——
/// WPF 对应物是 SystemParameters（HC/动画偏好实时事件）+ 辅助功能注册表（文本缩放）。
/// 环境强制缝隙：SIDESK_FORCE_HC=1 / SIDESK_FORCE_REDUCE_MOTION=1 / SIDESK_TEXT_SCALE=150（E2E 验证用，ADR-0003 模式）。
/// </summary>
public static class SystemPreferences
{
    /// <summary>高对比度（Contrast theme）开启</summary>
    public static bool HighContrast { get; private set; }

    /// <summary>减少动效（Windows 设置→辅助功能→视觉效果→动画效果=关；SPI_GETCLIENTAREAANIMATION）</summary>
    public static bool ReduceMotion { get; private set; }

    /// <summary>系统文本缩放倍数（Windows「文本大小」100~225 → 1.0~2.25；未设置=1.0）</summary>
    public static double TextScale { get; private set; } = 1.0;

    /// <summary>任一偏好变化（HC/动效为系统事件实时触发；文本缩放为启动时读取——注册表无稳定变更事件）</summary>
    public static event Action? Changed;

    /// <summary>启动初始化：读初始值 + 订阅系统偏好变更</summary>
    public static void Init()
    {
        ReadAll();
        try
        {
            System.Windows.SystemParameters.StaticPropertyChanged += (_, e) =>
            {
                var name = e.PropertyName;
                if (name is nameof(System.Windows.SystemParameters.HighContrast)
                    or nameof(System.Windows.SystemParameters.ClientAreaAnimation))
                {
                    ReadAll();
                    Changed?.Invoke();
                }
            };
        }
        catch (Exception ex)
        {
            RuntimeLog.Warn("A11y", $"系统偏好订阅失败（偏好维持启动值）: {ex.Message}");
        }
        RuntimeLog.Info("A11y", $"环境偏好: HighContrast={HighContrast} ReduceMotion={ReduceMotion} TextScale={TextScale:F2}");
    }

    private static void ReadAll()
    {
        // 环境强制（E2E 缝隙）优先于真实系统状态
        var forceHc = Environment.GetEnvironmentVariable("SIDESK_FORCE_HC");
        HighContrast = forceHc == "1" || (forceHc == null && System.Windows.SystemParameters.HighContrast);

        var forceRm = Environment.GetEnvironmentVariable("SIDESK_FORCE_REDUCE_MOTION");
        ReduceMotion = forceRm == "1" || (forceRm == null && !System.Windows.SystemParameters.ClientAreaAnimation);

        TextScale = ReadTextScaleFactor(Environment.GetEnvironmentVariable("SIDESK_TEXT_SCALE"));
    }

    /// <summary>文本缩放倍数（纯函数，单测用）：注册表 100~225 → 1.0~2.25，越界钳位，缺失/非法=1.0</summary>
    internal static double ReadTextScaleFactor(string? envOverride)
    {
        try
        {
            object? raw = null;
            if (!string.IsNullOrWhiteSpace(envOverride))
                raw = envOverride;
            else
                raw = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility")?.GetValue("TextScaleFactor");
            if (raw == null) return 1.0;
            if (!int.TryParse(raw.ToString(), out int v) || v <= 0) return 1.0;
            return Math.Clamp(v / 100.0, 1.0, 2.25);
        }
        catch { return 1.0; }
    }
}
