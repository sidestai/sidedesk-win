namespace SideDesk.UI;

using System;
using System.Diagnostics;
using System.Windows.Controls;
using SideDesk.Services.Modules;

/// <summary>
/// Vcode 模块的工具菜单入口（#732 后续）：已装 id=vcode 的第三方模块时，
/// 在侧边栏「工具」右键菜单追加「打开满血 AI 助手」——点击发 <c>dsh://open</c> 深链，
/// 由 DSH 启动器协议处理（已运行则聚焦，未运行则冷启动），宿主不需要知道 DSH 装在哪。
///
/// <para>独立静态类而非 <c>NativeModePanel</c> 分片：面板类在巨类冻结名单里
/// （ADR-0011 类聚合行数只减不增），新逻辑落在外部，面板侧只留一行分派。</para>
/// </summary>
public static class VcodeToolEntry
{
    /// <summary>模块 id（与 module.json 的 id 字段一致）</summary>
    private const string ModuleId = "vcode";

    /// <summary>DSH 深链：由 DSH 启动器协议处理，等价于 <c>cmd /C start "" dsh://open</c></summary>
    private const string DshOpenUri = "dsh://open";

    /// <summary>
    /// 若 vcode 模块已装，往菜单追加一条「打开满血 AI 助手」。
    /// 未装时静默不追加（工具菜单不出现空态占位）。
    /// </summary>
    public static void TryAppend(MenuItem menu)
    {
        if (ModuleCatalog.Find(ModuleId) == null) return;

        var mi = new MenuItem { Header = Framework.Lang.T("nativePanel.openFullAiAssistant") };
        mi.Click += (_, _) => Open();
        menu.Items.Add(mi);
    }

    /// <summary>发深链拉起 / 聚焦 DSH。失败只进日志，不弹框打断用户。</summary>
    private static void Open()
    {
        try
        {
            Process.Start(new ProcessStartInfo(DshOpenUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[vcode] 打开满血 AI 助手失败：{ex.Message}");
        }
    }
}
