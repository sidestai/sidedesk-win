using System;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;

namespace SideDesk.UI;

/// <summary>
/// 「模块卡」内容构建（#657 批 2）：渲染**第三方模块自己声明的** <c>sideui/v1</c> 布局。
///
/// <para>放在 UI 层而非 <c>NativeModePanel</c> 分片：面板类在巨类冻结名单里（ADR-0011 只减不增），
/// 新卡片的构建体落在这里，面板侧只留一行分派与一次包裹。</para>
///
/// <para><b>三道显式降级</b>（不静默空白）：未选模块 / 模块未装或产物缺失 / 模块未（或非法）声明界面。
/// 声明到达前先示「等待声明」，到达后回调面板重绘——首次构建时模块往往还没握手完。</para>
/// </summary>
public static class ModuleUiCardBuilder
{
    /// <summary>构建卡片内容。返回标题与内容元素（包裹由调用方做）。</summary>
    /// <param name="render">声明到达后请求重绘（面板的重渲染入口）</param>
    public static (string Title, UIElement Content) Build(PanelItem item, Action render)
    {
        var fallbackTitle = Framework.Lang.T("nativePanel.moduleUi");
        var moduleId = item.ModuleId;
        if (string.IsNullOrEmpty(moduleId))
            return (fallbackTitle, Tip(Framework.Lang.T("moduleUi.notPicked")));

        var manifest = ModuleCatalog.Find(moduleId);
        if (manifest == null)
            return (fallbackTitle, Tip(Framework.Lang.TF("moduleUi.notInstalled", moduleId!)));

        var runtime = ModuleUiRuntime.ForCard(item.Id, manifest);
        // 产物缺失：清单还在、入口文件没了（手工删过 / 解压不全）。必须在**起进程之前**判——
        // 否则 EnsureStartedAsync 抛的 SidecarSpawnFailed 只会进日志，卡片停在「等待声明」等不到头。
        // 这条降级与上面「未装」共用同一条文案（「模块未安装或产物缺失」），文案早就这么写了。
        if (!runtime.Exists)
            return (fallbackTitle, Tip(Framework.Lang.TF("moduleUi.notInstalled", moduleId!)));
        // 懒激活：失败不阻塞构建——原因进日志，卡片走「等待声明」态
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try { await runtime.EnsureStartedAsync().ConfigureAwait(false); }
            catch (ModuleSidecarException ex)
            {
                Framework.RuntimeLog.Warn("Modules", $"[moduleUi] {moduleId} 启动失败：{ex.Kind}: {ex.Message}");
            }
        });
        SubscribeFirstDeclaration(runtime, render);

        var doc = runtime.Declaration == null
            ? null
            : UiCardHost.LoadFromText(runtime.Declaration, "module:" + moduleId, out _);
        if (doc == null)
        {
            var tip = runtime.Declaration == null
                ? Framework.Lang.T("moduleUi.waitingDeclaration")
                : Framework.Lang.TF("moduleUi.declarationRejected", moduleId!);
            return (manifest.DisplayName, Tip(tip));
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
            return (manifest.DisplayName, Tip(reason ?? Framework.Lang.T("moduleUi.declarationRejected")));

        return (UiCardHost.ResolveTitle(doc, source), view.Element);
    }

    /// <summary>面板级模块选择菜单（列出已装模块；无模块时给一条禁用的空态项）。</summary>
    public static ContextMenu BuildPicker(PanelItem item, Action render, Action persist)
    {
        var menu = new ContextMenu();
        foreach (var m in new ModuleCatalog().Scan())
        {
            var mi = new MenuItem { Header = m.DisplayName };
            var id = m.Id;
            mi.Click += (_, _) =>
            {
                item.ModuleId = id;
                ModuleUiRuntime.RetreatAll();
                persist();
                render();
            };
            menu.Items.Add(mi);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = Framework.Lang.T("settings.moduleDirEmpty"), IsEnabled = false });
        return menu;
    }

    /// <summary>声明首次到达后请求一次重绘（整集替换语义下后续声明由同一路径再次进入）。</summary>
    private static void SubscribeFirstDeclaration(ModuleUiRuntime runtime, Action render)
    {
        Action? handler = null;
        handler = () =>
        {
            if (runtime.Declaration == null) return;
            runtime.Changed -= handler;
            render();
        };
        runtime.Changed += handler;
    }

    /// <summary>弱化提示（与 PluginHostNode 同款：不透明度 0.6、语义 token 取色）。</summary>
    private static TextBlock Tip(string text)
    {
        var tb = new TextBlock { Text = text, Opacity = 0.6, Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
        UiTokens.SetBrush(tb, TextBlock.ForegroundProperty, "text.muted");
        return tb;
    }
}
