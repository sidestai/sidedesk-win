using System;
using System.Collections.Generic;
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
        /// <summary>
        /// 可添加卡片的目录（ADR-0017 §2 注册表思路用在卡片目录上）。
        /// **取代两处靠方法名字符串对齐的旧实现**：AddCardDialog 的 33 行硬编码目录 +
        /// InvokeAddCardHandler 的 20-case switch（未知名字静默什么都不做）。
        /// 现在是编译期检查的委托：加一张卡 = 这里加一行。顺序即对话框分组顺序。
        /// </summary>
        internal IReadOnlyList<SideDesk.UI.CardCategory> BuildCardCatalog()
        {
            var args = new RoutedEventArgs();
            // 图标参数是**语义图标名**（Controls/UiIcons 取矢量图），不是字形（红线 10，issue #252）
            SideDesk.UI.CardEntry E(string icon, string nameKey, Action add)
                => new(icon, Framework.Lang.T(nameKey), () => add());
            SideDesk.UI.CardCategory Cat(string catKey, params SideDesk.UI.CardEntry[] entries)
                => new(Framework.Lang.T(catKey), entries);

            return new[]
            {
                Cat("addCard.catBasic",
                    E("group", "common.group", () => AddGroupPanel_Click(this, args)),
                    E("notes", "common.stickyNotes", () => AddStickyNotesPanel_Click(this, args)),
                    E("edit", "common.notes", () => AddNotesPanel_Click(this, args)),
                    E("folder", "common.fileArea", () => AddFileAreaPanel_Click(this, args))),
                Cat("addCard.catEfficiency",
                    E("bolt", "common.shortcut", () => AddQuickGroupPanel_Click(this, args)),
                    E("tomato", "common.pomodoroAlarm", () => AddPomodoroPanel_Click(this, args)),
                    E("diamond", "nativePanel.dsh", () => AddDshPanel_Click(this, args))),
                Cat("addCard.catTodo",
                    E("todo", "common.todayTodos", () => AddTodoPanel_Click(this, args)),
                    E("clipboard", "common.clipboardFavorites", () => AddClipboardPanel_Click(this, args)),
                    E("check", "common.checkIn", () => AddCheckInPanel_Click(this, args)),
                    E("fire", "common.dailyActivity", () => AddDailyActivityPanel_Click(this, args))),
                Cat("addCard.catTime",
                    E("timer", "common.timer", () => AddTimerPanel_Click(this, args)),
                    E("hourglass", "common.countdown", () => AddCountdownPanel_Click(this, args)),
                    E("calendar", "common.calendar", () => AddCalendarPanel_Click(this, args))),
                Cat("addCard.catData",
                    E("monitor", "common.systemInfo", () => AddSystemMonitorPanel_Click(this, args)),
                    E("stats", "common.screenTime", () => AddScreenTimePanel_Click(this, args)),
                    E("trend", "common.dataDashboard", () => AddDataDashboard_Click(this, args)),
                    E("traffic", "common.signalLight", () => AddSignalLightPanel_Click(this, args))),
                Cat("addCard.catSocial",
                    E("friends", "common.friends", () => AddFriendPanel_Click(this, args)),
                    E("search", "settings.baiduSearch", () => AddWebBaiduPanel_Click(this, args))),
                Cat("addCard.catTeam",
                    E("package", "nativePanel.addFromTeamComponent", () => AddFromTeamLibrary_Click(this, args))),
            };
        }

    }
}
