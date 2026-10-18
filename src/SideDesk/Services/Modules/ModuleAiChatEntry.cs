using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SideDesk.Services.Modules;

/// <summary>
/// 「AI 助手按钮的模块接管」落点（#742）：把按钮的**模式值**与模块外部调用桥接起来。
///
/// <para><b>解决的正是 <c>Settings.cs</c> 那句悬空承诺</b>（见 #743）：注释写着「其余取值由插件提供
/// （IAiAssistantModeProvider，如 DSH 插件注册 "dsh"）」，而那个接口从未存在。本类给出**不需要
/// 新接口**的等价能力——模式值直接写成外部词法 <c>module::&lt;id&gt;::&lt;method&gt;</c>，
/// 按钮点击时经 <see cref="ModuleInvocationRouter"/> 调用；模块（如 Vcode 的 <c>dsh.open</c>）
/// 不需要注册任何模式，装上了就能被点名。</para>
///
/// <para><b>未装时的口径：引导 + 回落</b>。用户选过的模式指向的模块被卸载/从没装时，按钮不能变成死的：
/// 先引导到插件页第三方模块区（<see cref="ModuleInvocationRouter"/> 的引导出口），**再回落内置逻辑**
/// （返回 false，调用方继续走 web/client 分支）。「引导」与「回落」都要，缺一条要么死按钮、
/// 要么用户永远不知道差什么。</para>
///
/// <para><b>放这里而不是 NativeModePanel 分片</b>：面板类在巨类冻结名单里（ADR-0011 只减不增），
/// 面板侧只留一行调用；跨领域的活（模块目录 + 调用桥）收口在本文件。</para>
/// </summary>
public static class ModuleAiChatEntry
{
    /// <summary>模式值前缀（与外部词法同源，不另立一套——#742 的纪律：词法只有一份）。</summary>
    public const string ModePrefix = ModuleInvocationRouter.Scheme;

    /// <summary>最近一次接管的飞行任务（测试等待用；生产 fire-and-forget——按钮点击语义）。</summary>
    internal static Task? LastFlightForTest { get; set; }

    /// <summary>调用桥（测试可换；默认新建一个——引导出口经静态兜底接线）。</summary>
    internal static ModuleInvocationRouter? RouterOverride { get; set; }

    /// <summary>
    /// 模式值是否是模块模式（形如 <c>module::…</c>）。面板侧据此决定是否把点击交出来。
    /// </summary>
    public static bool IsModuleMode(string? mode)
        => !string.IsNullOrWhiteSpace(mode) && mode.Trim().StartsWith(ModePrefix, StringComparison.Ordinal);

    /// <summary>
    /// 尝试接管一次按钮点击。返回 <c>true</c> = 本次点击已消费（模块模式且调用已受理）；
    /// <c>false</c> = 调用方继续内置 web/client 逻辑（非模块模式，或模块未装已给出引导）。
    /// </summary>
    public static bool TryTakeOver(string? mode)
    {
        if (!IsModuleMode(mode)) return false;

        var router = RouterOverride ?? new ModuleInvocationRouter();
        // 先做只读检查：未装/产物缺失时**不接管**（让按钮回落内置逻辑），但引导照给——
        // 这是"检测是否安装（失败就进插件库）"那条要求的落点（外加入口传 guideOnNotInstalled=false，
        // 免得探测本身弹安装引导）。
        var (state, moduleId, _, _) = router.ParseAndCheck(mode);
        if (state != ModuleInvocationRouter.InvocationState.Ok)
        {
            Framework.RuntimeLog.Info("Modules",
                $"[ai-chat] 模式 {mode} 不可用（{state}）→ 引导安装并回落内置逻辑");
            if (state == ModuleInvocationRouter.InvocationState.NotInstalled)
                (router.ShowInstallGuide ?? ModuleInvocationRouter.ShowInstallGuideGlobal)?.Invoke(moduleId);
            else
                (router.ShowNotice ?? ModuleInvocationRouter.ShowNoticeGlobal)?.Invoke(
                    new ModuleInvocationRouter.ModuleInvocationResult(state, moduleId, "").Message, null);
            return false;
        }

        LastFlightForTest = Task.Run(async () =>
        {
            try
            {
                var result = await router.InvokeAsync(mode!, guideOnNotInstalled: false).ConfigureAwait(false);
                if (!result.Ok)
                    Framework.RuntimeLog.Warn("Modules",
                        $"[ai-chat] {mode} 调用未成功：{result.State} {result.ErrorMessage}");
            }
            catch (Exception ex)
            {
                // 调用桥自己不该抛（失败走返回值）；这里兜住"接线代码吃异常"这条最后的边界
                Framework.RuntimeLog.Warn("Modules", $"[ai-chat] {mode} 调用异常：{ex.GetType().Name}: {ex.Message}");
            }
        });
        return true;
    }

    /// <summary>
    /// 列出可当作 AI 助手的**模块模式候选**（已装且产物齐备的模块）。
    ///
    /// <para>给设置面/其它入口做动态枚举用，而不是把某个第三方模块的 id 写死进宿主——与
    /// <see cref="ModuleInvocationRouter.ListInvocable"/> 同一份判据。方法名用各模块的
    /// AI 助手入口约定 <c>open</c>（Vcode 的 <c>dsh.open</c> 即是）。</para>
    /// </summary>
    /// <returns>(显示名, 模式值) —— 显示名取清单 <c>DisplayName</c>。</returns>
    public static IReadOnlyList<(string Label, string Mode)> ListModes()
    {
        var list = new List<(string, string)>();
        foreach (var m in ModuleInvocationRouter.ListInvocable())
            list.Add((m.DisplayName, ModePrefix + m.Id + "::open"));
        return list;
    }
}
