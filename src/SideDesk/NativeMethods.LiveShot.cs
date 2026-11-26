using System;
using System.Runtime.InteropServices;

namespace SideDesk;

/// <summary>
/// <see cref="NativeMethods"/> 的「动态窗口」分片（#860）。
/// 主文件在**文件行数冻结**名单里（ADR-0011 只减不增），新 Win32 声明落在新分片。
/// </summary>
internal static partial class NativeMethods
{
    /// <summary>
    /// 让目标窗口把自身渲染进指定 DC。与 BitBlt 屏幕抓取的区别：**窗口被遮挡也能截到**，
    /// 适合侧栏卡片的周期抓取（目标窗口不必在前台）。
    /// </summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    /// <summary>PrintWindow 标志：走 DWM 完整内容渲染（非客户区 + DirectX 内容，Win8.1+）。</summary>
    internal const uint PW_RENDERFULLCONTENT = 0x00000002;

    /// <summary>SetWindowPos 的 hwndInsertAfter：Z 序最底（沉底但不隐藏，窗口仍继续绘制）。</summary>
    internal static readonly IntPtr HWND_BOTTOM = new IntPtr(1);

    /// <summary>ShowWindow：按最近尺寸/位置显示但**不抢焦点**（最小化窗口用它还原不会打断用户）。</summary>
    internal const int SW_SHOWNOACTIVATE = 4;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetClientRect(IntPtr hwnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ScreenToClient(IntPtr hwnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    internal static extern IntPtr ChildWindowFromPoint(IntPtr hwndParent, POINT point);
}
