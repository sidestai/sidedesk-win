using System.Windows;
using SideDesk.Framework;

namespace SideDesk
{
    /// <summary>
    /// 设置页的模块授权入口分片（#214）：侧栏「插件」页的按钮打开
    /// <see cref="ModuleAuthorizationWindow"/>——ADR-0019 §2 第一时刻（安装期授权）
    /// 与 §3（supersede 用户确认）的用户交互面。
    ///
    /// <para>入口放插件页而不是新建设置页：授权是「对已装扩展做决定」，与插件的启用/禁用同族；
    /// 拆独立 partial 的理由同其他分片——check-ui-decoupling.ps1 的「巨类只减不增」。</para>
    /// </summary>
    public partial class SettingsWindow
    {
        /// <summary>打开模块授权窗口（取消不写任何东西：授权与接管确认都是显式动作）</summary>
        private void OpenModuleAuth_Click(object sender, RoutedEventArgs e)
        {
            var window = new ModuleAuthorizationWindow { Owner = this };
            window.ShowDialog();
            RuntimeLog.Debug("Modules", "[auth] 模块授权窗口已关闭");
        }
    }
}
