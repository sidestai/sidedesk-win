using System;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Services.Modules;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;

namespace SideDesk.UI;

/// <summary>
/// 模块声明界面的**容器无关**渲染构建器（#708）：把「运行时 → (标题, 内容元素)」的同步渲染
/// 与三道显式降级从卡片构建器抽出，供三种挂载容器共用——左侧卡片
/// （<see cref="ModuleUiCardBuilder"/>）、工具面板（<c>ModuleToolWindow</c>）、悬浮窗
/// （<c>ModuleOverlayWindow</c>）。同一份 <c>sideui/v1</c> 声明，不同宿主容器。
///
/// <para><b>职责边界（为什么不含订阅）</b>：声明/状态到达后的**重绘策略**（何时重绘、怎么切
/// UI 线程）属于各容器——卡片的首次声明订阅在 <see cref="ModuleUiCardBuilder"/>（#691 在修它的
/// 线程切换），工具/悬浮窗在各自窗口类里订阅并经 Dispatcher 调度。本类只做无副作用的同步渲染
/// （懒启动除外：fire-and-forget 且幂等，重复调用无害）。</para>
///
/// <para><b>三道显式降级</b>（不静默空白，与卡片同一套文案）：模块未装或产物缺失 / 等待声明 /
/// 声明未通过校验。</para>
/// </summary>
public static class ModuleUiSurfaceBuilder
{
    /// <summary>
    /// 渲染一个挂载面的内容：存在性检查 → 懒启动（fire-and-forget，幂等）→ 声明渲染。
    /// 声明未到给「等待声明」提示，非法给「已拒绝」提示——由容器的重绘订阅在声明到达后再次进入。
    /// </summary>
    /// <param name="runtime">挂载面运行时（<see cref="ModuleUiRuntime.ForSurface"/> 取得）</param>
    /// <param name="fallbackTitle">降级态标题（各容器的语义：卡片用面板缺省名，窗口用模块显示名）</param>
    public static (string Title, UIElement Content) Render(ModuleUiRuntime runtime, string fallbackTitle)
    {
        // 产物缺失：清单还在、入口文件没了。必须在起进程之前判（否则启动失败只进日志，
        // 界面停在「等待声明」等不到头）。文案与「未装」共用（卡片侧同一判定的既有口径）。
        if (!runtime.Exists)
            return (fallbackTitle, Tip(Framework.Lang.TF("moduleUi.notInstalled", runtime.ModuleId)));

        // 懒激活：失败不阻塞构建——原因进日志，界面走「等待声明」态（容器订阅会在重绘时再进）
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try { await runtime.EnsureStartedAsync().ConfigureAwait(false); }
            catch (ModuleSidecarException ex)
            {
                Framework.RuntimeLog.Warn("Modules", $"[moduleUi] {runtime.ModuleId} 启动失败：{ex.Kind}: {ex.Message}");
            }
        });

        var doc = runtime.Declaration == null
            ? null
            : UiCardHost.LoadFromText(runtime.Declaration, "module:" + runtime.ModuleId, out _);
        if (doc == null)
        {
            var tip = runtime.Declaration == null
                ? Framework.Lang.T("moduleUi.waitingDeclaration")
                : Framework.Lang.TF("moduleUi.declarationRejected", runtime.ModuleId);
            return (fallbackTitle, Tip(tip));
        }

        var source = ModuleUiSource.For(runtime);
        // 双参重载：带值动作（TextBox 的 submit/input）的值要原样带给模块（#667）——
        // 走单参重载会把值丢在这里，模块的输入通道就是断的。
        var actions = new DelegateUiActionHost((action, value) =>
        {
            _ = runtime.InvokeAsync(action, value);
            return true;
        });
        var view = UiCardHost.BuildDocument(doc, source, actions, out var reason);
        if (view == null)
            return (fallbackTitle, Tip(reason ?? Framework.Lang.TF("moduleUi.declarationRejected", runtime.ModuleId)));

        return (UiCardHost.ResolveTitle(doc, source), view.Element);
    }

    /// <summary>弱化提示（与卡片构建器同款：不透明度 0.6、语义 token 取色）。</summary>
    internal static TextBlock Tip(string text)
    {
        var tb = new TextBlock { Text = text, Opacity = 0.6, Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
        UiTokens.SetBrush(tb, TextBlock.ForegroundProperty, "text.muted");
        return tb;
    }
}
