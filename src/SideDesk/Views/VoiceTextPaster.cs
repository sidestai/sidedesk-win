using System;
using System.Windows;
using SideDesk.Framework;

namespace SideDesk;

/// <summary>
/// 把文本粘贴到前台窗口焦点位置的共用实现（从 MainWindow.VoiceHotkey 抽出，#781）：
/// 记录前台窗口 → 写剪贴板 → 模拟 Ctrl+V → 延迟恢复原剪贴板。静态无状态，供各语音路径复用。
/// </summary>
internal static class VoiceTextPaster
{
    /// <summary>把文本粘贴到当前前台窗口的焦点位置（记录前台窗口 → 剪贴板 → 模拟 Ctrl+V → 恢复原剪贴板文本）</summary>
    public static void PasteToForeground(string text)
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        string? prevClip = null;
        try { if (Clipboard.ContainsText()) prevClip = Clipboard.GetText(); } catch { } // 静默: 剪贴板被其它进程占用时读取失败，无原值可恢复即可，不影响粘贴

        Clipboard.SetText(text);
        try
        {
            // 确保粘贴目标是触发前的前台窗口（期间 SideDesk 自身窗口不应抢占焦点）
            if (fg != IntPtr.Zero) NativeMethods.SetForegroundWindow(fg);
            SendCtrlV();
        }
        finally
        {
            // 延迟恢复剪贴板，给前台应用完成粘贴留出时间
            _ = System.Threading.Tasks.Task.Delay(800).ContinueWith(_ =>
            {
                UiDispatch.Post(new Action(() =>
                {
                    try
                    {
                        if (prevClip != null) Clipboard.SetText(prevClip);
                    }
                    catch { } // 静默: 恢复原剪贴板失败（被占用/已关闭）无副作用，粘贴已完成
                }));
            });
        }
    }

    /// <summary>模拟按下并释放 Ctrl+V</summary>
    private static void SendCtrlV()
    {
        NativeMethods.keybd_event(NativeMethods.VK_CONTROL_KEY, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_V_KEY, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_V_KEY, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_CONTROL_KEY, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
    }
}
