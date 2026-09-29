using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SideDesk.Models;
using SideDesk.Windows;

namespace SideDesk.Controls
{
    /// <summary>
    /// 「屏幕时长」卡片：基于 WindowUsageStats 采集数据，支持 列表 / 饼图 / 分类 / 窗口 四种展示风格，
    /// 风格持久化到 PanelItem.ScreenTimeStyle。
    /// </summary>
    public partial class NativeModePanel
    {
        /// <summary>风格定义：显示名 → 存储键</summary>
        private static readonly (string Label, string Key)[] ScreenTimeStyles =
        {
            (Framework.Lang.T("common.list"), "List"),
            (Framework.Lang.T("screenTime.pieChart"), "Pie"),
            (Framework.Lang.T("common.category"), "Category"),
            (Framework.Lang.T("common.window"), "Window")
        };

        /// <summary>窄宽紧凑模式：卡片宽度低于 100px 时为 true，时长省略秒数</summary>
        private bool _screenTimeCompact;

        private UIElement BuildScreenTimeWidget(PanelItem item)
        {
            // ===== 视觉：四视图各一份声明（自绘批次；风格分支是字符串比较，YAML 表达不了）=====
            // 聚合/文案/比例/颜色语义全在 ScreenTimeSource；紧凑模式是宿主的 SizeChanged
            // 面板状态，经构造参数进数据源（改紧凑 → RenderPanels 全量重建，与旧实现一致）。
            string style = string.IsNullOrEmpty(item.ScreenTimeStyle) ? "List" : item.ScreenTimeStyle;
            var source = new SideDesk.UI.Yaml.Cards.ScreenTimeSource(style, _screenTimeCompact);
            var cardId = "screen-time-" + style.ToLowerInvariant();
            var view = SideDesk.UI.Yaml.UiCardHost.Build(cardId, source, null, out var reason);
            UIElement content = view?.Element
                ?? DeclFailedTip(cardId, reason);

            // ===== 右上角下拉菜单：展示方式切换（宿主，与旧实现逐项一致）=====
            var module = CreateModuleControl(Framework.Lang.T("screenTime.screenTime"), item);
            var styleMenu = new MenuItem { Header = Framework.Lang.T("screenTime.displayMode") };
            foreach (var (label, key) in ScreenTimeStyles)
            {
                string capturedKey = key;
                var mi = new MenuItem
                {
                    Header = label,
                    IsCheckable = true,
                    IsChecked = key == style
                };
                mi.Click += (s, e) =>
                {
                    item.ScreenTimeStyle = capturedKey;
                    CardCtx.ConfigManager?.Save();
                    RenderPanels();
                };
                styleMenu.Items.Add(mi);
            }
            module.AddCustomMenuItem(styleMenu);

            module.SetContent(content);

            // 窄宽自适应：宽度低于 100px 时切换紧凑模式（隐藏秒数）并重新渲染
            module.SizeChanged += (s, e) =>
            {
                double w = e.NewSize.Width;
                if (w <= 0) return;
                bool compact = w < 100;
                if (compact != _screenTimeCompact)
                {
                    _screenTimeCompact = compact;
                    RenderPanels();
                }
            };

            return module;
        }
    }
}
