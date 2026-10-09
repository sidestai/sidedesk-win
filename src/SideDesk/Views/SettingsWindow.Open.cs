using System;

namespace SideDesk;

/// <summary>
/// 设置窗口的全进程单例打开入口（<see cref="SettingsWindow"/> 的分片，#467）。
/// 独立成文件：主文件在巨类冻结名单（只减不增），单例入口这类会长的小成员不该占主文件预算。
/// </summary>
public partial class SettingsWindow
{
    /// <summary>全进程单例打开（#467）：侧栏菜单/托盘/通知动作等所有入口统一走这里去重——
    /// 原侧栏实例字段路径与 App 遍历路径互不感知可各开一个（Both 布局双侧栏同罪）。</summary>
    public static void Open(string? page = null, Action<SettingsWindow>? afterOpen = null)
    {
        if (Instance is not { IsLoaded: true } win)
            win = new SettingsWindow();   // Instance 已在构造里自登记
        win.Show();
        win.Activate();
        if (!string.IsNullOrEmpty(page)) win.NavigateToPage(page);
        afterOpen?.Invoke(win);
    }
}
