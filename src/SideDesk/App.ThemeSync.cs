// ============================================================================
// App.ThemeSync.cs — 主题色到 AppSettings 旧绑定的颜色桥（自 App.xaml.cs 拆出）
// 内容：SyncThemeToAppSettings / SyncSettingsColorBridge / BaseUseLightTheme。
// 迁出原因：ADR-0011 巨类「只减不增」；颜色桥若留在主文件会顶破冻结基线，
//          整块拆出以恢复基线（#274 步骤 2）。基类由主声明给出，partial 不重复 `: Application`。
// ============================================================================
using System;

namespace SideDesk;

public partial class App
{
        /// <summary>
        /// 将当前主题色同步到 AppSettings.Instance 供旧绑定使用。
        /// JSON 自定义主题生效时颜色桥跟随自定义主题色，否则用基础深浅调色板——
        /// 不同步则底部工具栏/状态栏/分组边框等旧绑定停留基础色，与主题文字笔刷反色错配（浅底+白字=看不见）。
        /// </summary>
        private static void SyncThemeToAppSettings(bool useLightTheme)
        {
            try
            {
                var settings = Framework.AppSettings.Instance;
                var bridge = Services.ThemeManager.SettingsColorBridge;
                if (bridge.HasValue)
                {
                    settings.BGColor = bridge.Value.BG;
                    settings.FontColor = bridge.Value.Font;
                    settings.GroupBGColor = bridge.Value.GroupBG;
                    return;
                }
                if (useLightTheme)
                {
                    settings.BGColor = "#F9FAFB";
                    settings.FontColor = "#111827";
                    settings.GroupBGColor = "#F3F4F6";
                }
                else
                {
                    settings.BGColor = "#161616";
                    settings.FontColor = "#FFFFFF";
                    settings.GroupBGColor = "#252525";
                }
            }
            catch { /* 如果 AppSettings 不存在属性则忽略 */ }
        }

        /// <summary>按当前主题（含 JSON 自定义主题）重同步 AppSettings 颜色桥（应用/清除自定义主题后调用）</summary>
        internal static void SyncSettingsColorBridge() => SyncThemeToAppSettings(BaseUseLightTheme());

        /// <summary>基础模式（Dark/Light/System）的明暗判定，不含 JSON 自定义主题覆盖</summary>
        private static bool BaseUseLightTheme()
        {
            if (string.Equals(_currentThemeMode, "System", StringComparison.OrdinalIgnoreCase))
                return IsSystemLightTheme();
            return string.Equals(_currentThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
        }
}
