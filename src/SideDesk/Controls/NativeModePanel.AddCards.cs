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
            SideDesk.UI.CardEntry E(string icon, string nameKey, Action add)
                => new(icon, Framework.Lang.T(nameKey), () => add());
            SideDesk.UI.CardCategory Cat(string catKey, params SideDesk.UI.CardEntry[] entries)
                => new(Framework.Lang.T(catKey), entries);

            return new[]
            {
                Cat("addCard.catBasic",
                    E("📂", "common.group", () => AddGroupPanel_Click(this, args)),
                    E("📝", "common.stickyNotes", () => AddStickyNotesPanel_Click(this, args)),
                    E("📁", "common.fileArea", () => AddFileAreaPanel_Click(this, args))),
                Cat("addCard.catEfficiency",
                    E("⚡", "common.shortcut", () => AddQuickGroupPanel_Click(this, args)),
                    E("🍅", "common.pomodoroAlarm", () => AddPomodoroPanel_Click(this, args)),
                    E("◆", "nativePanel.dsh", () => AddDshPanel_Click(this, args))),
                Cat("addCard.catTodo",
                    E("✅", "common.todayTodos", () => AddTodoPanel_Click(this, args)),
                    E("📋", "common.clipboardFavorites", () => AddClipboardPanel_Click(this, args)),
                    E("✔", "common.checkIn", () => AddCheckInPanel_Click(this, args)),
                    E("🔥", "common.dailyActivity", () => AddDailyActivityPanel_Click(this, args))),
                Cat("addCard.catTime",
                    E("⏱", "common.timer", () => AddTimerPanel_Click(this, args)),
                    E("⏳", "common.countdown", () => AddCountdownPanel_Click(this, args)),
                    E("📅", "common.calendar", () => AddCalendarPanel_Click(this, args))),
                Cat("addCard.catData",
                    E("💻", "common.systemInfo", () => AddSystemMonitorPanel_Click(this, args)),
                    E("📊", "common.screenTime", () => AddScreenTimePanel_Click(this, args)),
                    E("📈", "common.dataDashboard", () => AddDataDashboard_Click(this, args)),
                    E("🚦", "common.signalLight", () => AddSignalLightPanel_Click(this, args))),
                Cat("addCard.catSocial",
                    E("👥", "common.friends", () => AddFriendPanel_Click(this, args)),
                    E("🔍", "settings.baiduSearch", () => AddWebBaiduPanel_Click(this, args))),
                Cat("addCard.catTeam",
                    E("📦", "nativePanel.addFromTeamComponent", () => AddFromTeamLibrary_Click(this, args))),
            };
        }

    }
}
