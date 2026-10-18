namespace SideDesk.Services.Modules;

using System;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Models;

/// <summary>
/// 后台模块启动器（#708，mounts 含 <c>background</c> 的消费点）：宿主启动后扫描已装模块，
/// 把声明了后台形态的模块**启动即拉**——与卡片懒激活（首次渲染才 spawn）相对：
/// 后台模块没有渲染时机，不主动拉就永远不活（或只能等被调用），"启动即拉"正是它在
/// mounts 里显式声明 background 的意义。
///
/// <para><b>边界</b>：fire-and-forget——单个模块拉起失败只进日志，不阻塞宿主启动、不影响
/// 其他模块（与卡片懒激活的容错口径一致）；模块进程的存活管理（重启退避/熔断）在
/// ModuleSidecarHost/边车运行器既有链路，本类不重复。</para>
/// </summary>
public static class ModuleBackgroundStarter
{
    /// <summary>
    /// 启动全部后台模块（fire-and-forget；UI 启动链调一次）。
    /// 没装模块 / 目录不存在时静默空转（ModuleCatalog.Scan 自带空态）。
    /// </summary>
    public static void StartAll()
    {
        // test-mode / 集成测试宿主不拉第三方进程（副作用隔离，ADR-0004 口径）——
        // 接线点在组合根 AppBootstrap.RegisterDefaults（生产与测试宿主共调，守卫必须在服务自身）
        if (Framework.RuntimeMode.IsTestMode) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var manifests = new ModuleCatalog().Scan();
                foreach (var m in manifests)
                {
                    if (!m.HasMount(ModuleMountKind.Background)) continue;
                    await StartOneAsync(m).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("Modules", $"[background] 后台模块启动扫描失败：{ex.Message}");
            }
        });
    }

    /// <summary>拉起单个后台模块（复用 UI 运行器的握手与池记账；产物缺失按边界失败进日志）。</summary>
    private static async Task StartOneAsync(ModuleManifest manifest)
    {
        try
        {
            // 挂载面键用 background: 前缀——与卡片/工具/悬浮的键空间互不干扰；
            // 运行器由 ModuleUiRuntime 的登记表持有（Retreat 语义同其他面）
            var runtime = ModuleUiRuntime.ForSurface("background:" + manifest.Id, manifest);
            await runtime.EnsureStartedAsync().ConfigureAwait(false);
            Framework.RuntimeLog.Info("Modules", $"[background] 后台模块已启动：{manifest.Id}");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[background] 后台模块 {manifest.Id} 启动失败：{ex.Message}");
        }
    }
}
