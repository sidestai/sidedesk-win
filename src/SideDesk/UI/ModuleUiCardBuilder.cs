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
            return (fallbackTitle, ModuleUiSurfaceBuilder.Tip(Framework.Lang.T("moduleUi.notPicked")));

        var manifest = ModuleCatalog.Find(moduleId);
        if (manifest == null)
            return (fallbackTitle, ModuleUiSurfaceBuilder.Tip(Framework.Lang.TF("moduleUi.notInstalled", moduleId!)));

        var runtime = ModuleUiRuntime.ForCard(item.Id, manifest);
        SubscribeFirstDeclaration(runtime, render);
        // 渲染与降级统一走容器无关构建器（#708）：卡片/工具面板/悬浮窗同一套降级文案与动作回投。
        // 降级态标题与原行为一致：找到清单后用模块显示名（notPicked/未装才用面板缺省名）。
        return ModuleUiSurfaceBuilder.Render(runtime, manifest.DisplayName);
    }

    /// <summary>
    /// 面板级模块选择菜单（列出**声明了卡片形态**的已装模块，#708：mounts 含 card 才进选择器——
    /// 后台/工具/悬浮形态的模块列在这里只会引导用户加一张永远等不到声明的空卡）。
    /// 两种空态分开点名：一个模块都没有 / 有模块但都不是卡片形态。
    /// </summary>
    public static ContextMenu BuildPicker(PanelItem item, Action render, Action persist)
    {
        var menu = new ContextMenu();
        var installed = 0;
        foreach (var m in new ModuleCatalog().Scan())
        {
            installed++;
            if (!m.HasMount(Models.ModuleMountKind.Card)) continue;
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
        {
            var emptyText = installed == 0
                ? Framework.Lang.T("settings.moduleDirEmpty")
                : Framework.Lang.T("moduleUi.noCardMountModules");
            menu.Items.Add(new MenuItem { Header = emptyText, IsEnabled = false });
        }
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
}
