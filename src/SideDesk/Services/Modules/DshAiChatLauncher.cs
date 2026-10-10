using System;
using System.Threading.Tasks;

namespace SideDesk.Services.Modules;

/// <summary>
/// AI 助手按钮的 DSH 接管落点（#494）：<c>AIChatMode=dsh</c> 时按钮点击不再呼出自家 chatui，
/// 转交 DeepSeek DSH 桌面版——经 <see cref="DshModuleService"/> 下发 <c>dsh.open</c> 深链
/// 启动/聚焦（DSH GUI 单实例，天然幂等）。探测/激活仍在模块侧（contracts/dsh/v1 所有权表），
/// 本类只做模式分流、未装提示与按钮路径运行器的持有。
///
/// <para><b>为什么是独立文件而非 NativeModePanel 分片</b>：巨类聚合行数冻结
/// （tools/ui-baseline.json 只减不增，当前零余量），接线体必须落在冻结名单外。</para>
///
/// <para><b>DSH 自升级免重实现</b>：探测按启动器路径/进程名、激活走深链协议，均不随 DSH
/// 版本漂移——DSH 更新由其自身完成，本链路自动适配，无需跟随发版。</para>
/// </summary>
public static class DshAiChatLauncher
{
    /// <summary>未安装提示（可测接缝，默认主题消息框 + UI 线程派发；文案复用 dsh.notInstalled）。</summary>
    internal static Action<string, string?> PromptSeam { get; set; } = DefaultPrompt;

    /// <summary>按钮路径的模块运行器（懒建单例）。不挂卡片生命周期：面板隐藏不撤退——按钮随时可再呼出；
    /// 边车无周期帧，驻留成本可忽略（与 DSH 状态卡各自持有，互不复用实例）。</summary>
    private static DshModuleService? _svc;

    /// <summary>最近一次接管的后台飞行任务（测试等待用；生产不读——按钮是 fire-and-forget 语义）。</summary>
    internal static Task? LastFlightForTest;

    /// <summary>最近一次接管的落点状态（"running"/"not_installed"/null=边车未就绪）。E2E 断言用（/test/dsh 路由读取），生产不读。</summary>
    internal static volatile string? LastStateForTest;

    /// <summary>接管以来「未安装」提示弹出次数。E2E 场景 C 断言「静默不误报」用。</summary>
    internal static int PromptCountForTest;

    /// <summary>
    /// dsh 模式分流入口（<see cref="Controls.NativeModePanel"/> 的 AI 按钮点击处调用）：
    /// 非 dsh 返回 false，调用方继续原 web/client 逻辑；dsh 时异步拉起/聚焦 DSH 并消费本次
    /// 点击（返回 true）。模块明确回答 <c>not_installed</c> 才提示——边车失败（状态未知）
    /// 不提示，避免把「边车起不来」误报成「DSH 未安装」。
    /// </summary>
    public static bool TryTakeOver(string? mode)
    {
        if (!string.Equals(mode, "dsh", StringComparison.Ordinal)) return false;
        var svc = _svc ??= new DshModuleService();
        LastFlightForTest = Task.Run(async () =>
        {
            var state = await svc.OpenWithStateAsync().ConfigureAwait(false);
            LastStateForTest = state;
            if (state == "not_installed")
            {
                System.Threading.Interlocked.Increment(ref PromptCountForTest);
                PromptSeam(SideDesk.Framework.Lang.T("dsh.notInstalled"),
                    SideDesk.Framework.Lang.T("common.notice"));
            }
            else if (state == null)
                SideDesk.Framework.RuntimeLog.Warn("Modules",
                    "[dsh] AI 按钮呼出失败：边车未就绪（状态未知，不提示未安装）");
        });
        return true;
    }

    /// <summary>测试重置：释放单例运行器并还原接缝。</summary>
    internal static void ResetForTest()
    {
        _svc?.Dispose();
        _svc = null;
        LastFlightForTest = null;
        LastStateForTest = null;
        PromptCountForTest = 0;
        PromptSeam = DefaultPrompt;
    }

    /// <summary>默认提示：DialogService 主题消息框（对话框统一入口解析 owner），后台线程经 Dispatcher 派发回 UI。</summary>
    private static void DefaultPrompt(string message, string? title)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        dispatcher.BeginInvoke(() => new SideDesk.Services.UI.DialogService().ShowMessage(message, title));
    }
}
