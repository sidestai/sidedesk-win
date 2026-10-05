using SideDesk.Models;

namespace SideDesk;

/// <summary>面板类型 → 本地化类型名（2026-10-05 自 SettingsWindow.xaml.cs 拆出，ADR-0011）。</summary>
public partial class SettingsWindow
{
        #region 微屏窗口管理
        /// <summary>PanelType → 中文类型名（与「添加卡片」菜单的标准命名一致）。
        /// internal：通知文案在服务端未给显示名时（便签/待办等）按类型回退本地化名，复用同一份映射避免多处不一致</summary>
        internal static string GetPanelTypeName(PanelType type) => type switch
        {
            PanelType.QuickGroup => Framework.Lang.T("common.shortcut"),
            PanelType.StickyNotes => Framework.Lang.T("common.stickyNotes"),
            PanelType.Notes => Framework.Lang.T("common.notes"),
            PanelType.Clipboard => Framework.Lang.T("common.clipboardFavorites"),
            PanelType.SystemMonitor => Framework.Lang.T("common.systemInfo"),
            PanelType.UsageStats => Framework.Lang.T("common.usageStatistics"),
            PanelType.AIChat => Framework.Lang.T("common.aiChat"),
            PanelType.FileArea => Framework.Lang.T("common.fileArea"),
            PanelType.ClipboardHistory => Framework.Lang.T("common.clipboardHistory"),
            PanelType.DataDashboard => Framework.Lang.T("common.dataDashboard"),
            PanelType.Timer => Framework.Lang.T("common.timer"),
            PanelType.Group => Framework.Lang.T("common.group"),
            PanelType.TodoList => Framework.Lang.T("common.todayTodos"),
            PanelType.SignalLight => Framework.Lang.T("common.signalLight"),
            PanelType.DigitalEmployee => Framework.Lang.T("common.digitalEmployees"),
            PanelType.Friend => Framework.Lang.T("common.friends"),
            PanelType.ImageCarousel => Framework.Lang.T("common.imageCarousel"),
            PanelType.DailyActivity => Framework.Lang.T("common.dailyActivity"),
            PanelType.Calendar => Framework.Lang.T("common.calendar"),
            PanelType.Plugin => Framework.Lang.T("common.plugins"),
            PanelType.ScreenTime => Framework.Lang.T("common.screenTime"),
            PanelType.Countdown => Framework.Lang.T("common.countdown"),
            PanelType.Pomodoro => Framework.Lang.T("common.pomodoroAlarm"),
            PanelType.WebBaidu => Framework.Lang.T("settings.baiduSearch"),
            _ => type.ToString()
        };
        #endregion
}
