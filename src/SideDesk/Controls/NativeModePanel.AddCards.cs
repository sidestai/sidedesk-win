using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace SideDesk.Controls
{
    /// <summary>
    /// 添加卡片目录（<see cref="NativeModePanel"/> 的分片）。
    /// 目录数据与构建逻辑独立成文件：巨类基线"只减不增"，目录这种**会长**的数据表
    /// 不能放在基线文件里 —— 每加一张卡它都该是免费的。
    /// </summary>
    public partial class NativeModePanel
    {
        /// <summary>可添加卡片的目录条目：图标语义名（UiIcons）+ i18n key + 原添加 handler + 面板类型 + 对话框分类。</summary>
        internal sealed record AddableCard(string Icon, string Key, RoutedEventHandler Add, SideDesk.Models.PanelType Type,
            string CategoryKey, bool Hidden = false);

        /// <summary>
        /// 可添加卡片**单一事实源**（#469）：四个入口全部从这里派生——
        /// 空白右键菜单 / 窗口右上角菜单（经 PopulateAddModuleMenu）/ 分组菜单 / 添加卡片对话框（BuildCardCatalog）。
        /// 加一张卡 = 这里加一行；入口收敛用 Hidden（原「注释残迹」语义的显式化）。
        /// 条目顺序 = 菜单线性序；对话框分组顺序另见 <see cref="CatalogCategoryOrder"/>。
        /// handler 必须用原 Add*_Click（Timer/DataDashboard 等带默认数据初始化，不能降级成 AddPanel(type)）。
        /// </summary>
        private AddableCard[] BuildAddableCards() => new[]
        {
            new AddableCard("bolt", "common.shortcut", AddQuickGroupPanel_Click, SideDesk.Models.PanelType.QuickGroup, "addCard.catEfficiency"),
            new AddableCard("edit", "common.stickyNotes", AddStickyNotesPanel_Click, SideDesk.Models.PanelType.StickyNotes, "addCard.catBasic"),
            new AddableCard("edit", "common.notes", AddNotesPanel_Click, SideDesk.Models.PanelType.Notes, "addCard.catBasic"),
            new AddableCard("todo", "common.todayTodos", AddTodoPanel_Click, SideDesk.Models.PanelType.TodoList, "addCard.catTodo"),
            new AddableCard("clipboard", "common.clipboardFavorites", AddClipboardPanel_Click, SideDesk.Models.PanelType.Clipboard, "addCard.catTodo"),
            new AddableCard("monitor", "common.systemInfo", AddSystemMonitorPanel_Click, SideDesk.Models.PanelType.SystemMonitor, "addCard.catData"),
            new AddableCard("stats", "common.usageStatistics", AddUsageStatsPanel_Click, SideDesk.Models.PanelType.UsageStats, "addCard.catData", Hidden: true),   // 入口收敛（原三处注释残迹之一）
            new AddableCard("stats", "common.screenTime", AddScreenTimePanel_Click, SideDesk.Models.PanelType.ScreenTime, "addCard.catData"),
            new AddableCard("chat", "common.aiChat", AddAIChatPanel_Click, SideDesk.Models.PanelType.AIChat, "addCard.catEfficiency"),   // 接回入口（#512）：胶囊默认走 DSH（#494），内置对话卡片是退路，须可达
            new AddableCard("folder", "common.fileArea", AddFileAreaPanel_Click, SideDesk.Models.PanelType.FileArea, "addCard.catBasic"),
            new AddableCard("trend", "common.dataDashboard", AddDataDashboard_Click, SideDesk.Models.PanelType.DataDashboard, "addCard.catData"),
            new AddableCard("timer", "common.timer", AddTimerPanel_Click, SideDesk.Models.PanelType.Timer, "addCard.catTime"),
            new AddableCard("hourglass", "common.countdown", AddCountdownPanel_Click, SideDesk.Models.PanelType.Countdown, "addCard.catTime"),
            new AddableCard("tomato", "common.pomodoroAlarm", AddPomodoroPanel_Click, SideDesk.Models.PanelType.Pomodoro, "addCard.catEfficiency"),
            new AddableCard("diamond", "nativePanel.moduleUi", AddModuleUiPanel_Click, SideDesk.Models.PanelType.ModuleUi, "addCard.catEfficiency"),
            new AddableCard("traffic", "common.signalLight", AddSignalLightPanel_Click, SideDesk.Models.PanelType.SignalLight, "addCard.catData"),
            new AddableCard("check", "common.checkIn", AddCheckInPanel_Click, SideDesk.Models.PanelType.CheckIn, "addCard.catTodo"),
            new AddableCard("image", "common.imageCarousel", AddImageCarouselPanel_Click, SideDesk.Models.PanelType.ImageCarousel, "addCard.catData"),
            new AddableCard("image", "common.liveScreenshot", AddLiveScreenshotPanel_Click, SideDesk.Models.PanelType.LiveScreenshot, "addCard.catData"),
            new AddableCard("fire", "common.dailyActivity", AddDailyActivityPanel_Click, SideDesk.Models.PanelType.DailyActivity, "addCard.catTodo"),
            new AddableCard("calendar", "common.calendar", AddCalendarPanel_Click, SideDesk.Models.PanelType.Calendar, "addCard.catTime"),
            new AddableCard("user", "common.digitalEmployees", AddDigitalEmployeePanel_Click, SideDesk.Models.PanelType.DigitalEmployee, "addCard.catSocial", Hidden: true),   // 入口收敛（半退休，云同步仍保留类型）
            new AddableCard("friends", "common.friends", AddFriendPanel_Click, SideDesk.Models.PanelType.Friend, "addCard.catSocial"),
            new AddableCard("robot", "common.agentCard", AddAgentPanel_Click, SideDesk.Models.PanelType.Agent, "addCard.catData"),
            new AddableCard("search", "settings.baiduSearch", AddWebBaiduPanel_Click, SideDesk.Models.PanelType.WebBaidu, "addCard.catSocial"),
        };

        /// <summary>添加卡片对话框的分组顺序（与条目线性序解耦：分类表按此序输出）。</summary>
        private static readonly string[] CatalogCategoryOrder =
        {
            "addCard.catBasic", "addCard.catEfficiency", "addCard.catTodo",
            "addCard.catTime", "addCard.catData", "addCard.catSocial", "addCard.catTeam",
        };

        /// <summary>
        /// 可添加卡片的对话框目录（ADR-0017 §2 注册表思路）：从 <see cref="BuildAddableCards"/> 派生，
        /// 结构项（分组、团队组件库）不是 PanelType 卡片，在此单独插入。
        /// </summary>
        internal IReadOnlyList<SideDesk.UI.CardCategory> BuildCardCatalog()
        {
            var args = new RoutedEventArgs();
            SideDesk.UI.CardCategory Cat(string catKey, params SideDesk.UI.CardEntry[] entries)
                => new(Framework.Lang.T(catKey), entries);

            var cards = BuildAddableCards();
            var categories = new List<SideDesk.UI.CardCategory>();
            foreach (var catKey in CatalogCategoryOrder)
            {
                var entries = cards.Where(c => c.CategoryKey == catKey && !c.Hidden)
                    .Select(c => new SideDesk.UI.CardEntry(c.Icon, Framework.Lang.T(c.Key), () => c.Add(this, args)))
                    .ToList();
                // catBasic 首插结构项「分组」（创建分组流程，非 PanelType.AddPanel 卡片）
                if (catKey == "addCard.catBasic" && entries.Count > 0)
                    entries.Insert(0, new SideDesk.UI.CardEntry("group", Framework.Lang.T("common.group"), () => AddGroupPanel_Click(this, args)));
                if (entries.Count > 0) categories.Add(Cat(catKey, entries.ToArray()));
            }
            // 团队组件库：动作型入口（非 PanelType），单独分类收尾
            categories.Add(Cat("addCard.catTeam",
                new SideDesk.UI.CardEntry("package", Framework.Lang.T("nativePanel.addFromTeamComponent"), () => AddFromTeamLibrary_Click(this, args))));
            return categories;
        }
    }
}
