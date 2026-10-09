using System;
using System.Drawing;
using System.Windows;
using WinFormsScreen = System.Windows.Forms.Screen;

namespace SideDesk.Services;

/// <summary>
/// 屏幕几何工具（#464/#465）：以「触发窗口 / 光标所在屏」为准取工作区，替代
/// <see cref="System.Windows.SystemParameters.WorkArea"/>（它只返主屏——副屏侧栏触发的
/// 通知/便签/瞬移会落错屏）。两套口径：
/// DIP 版给 WPF 定位（Window.Left/Top 等）；物理版直接喂 Win32（SetWindowPos 族）。
/// 单位换算只在本类发生，杜绝 DIP/物理混用（审计 #465：同一文件两种口径并存过）。
/// </summary>
public static class ScreenGeometry
{
    /// <summary>owner 所在屏的工作区（WPF 逻辑像素 DIP）；owner 为 null 或取不到时回退主屏。</summary>
    public static Rect WorkAreaOf(Window? owner)
    {
        if (owner == null) return SystemParameters.WorkArea;
        try
        {
            var (wa, sx, sy) = PhysicalOf(owner);
            return new Rect(wa.Left / sx, wa.Top / sy, wa.Width / sx, wa.Height / sy);
        }
        catch { return SystemParameters.WorkArea; } // 静默: 窗口已关闭/未渲染（PresentationSource 取不到）——回退主屏工作区，定位仍可用
    }

    /// <summary>owner 所在屏的工作区（物理像素，直接喂 SetWindowPos / MonitorFromWindow 族）；owner 为 null 回退主屏。</summary>
    public static Rectangle WorkAreaPhysicalOf(Window? owner)
    {
        if (owner == null) return WinFormsScreen.PrimaryScreen!.WorkingArea;
        try { return PhysicalOf(owner).wa; }
        catch { return WinFormsScreen.PrimaryScreen!.WorkingArea; } // 静默: 窗口已关闭/未渲染——回退主屏工作区
    }

    /// <summary>光标所在屏的工作区（物理像素）。「菜单触发、作用于所在屏」类操作（瞬移/平铺）用光标定位
    /// 比追窗口引用更准：用户点哪个屏的菜单就作用于哪个屏（与 FloatingContext 宿主选择同思路）。</summary>
    public static Rectangle WorkAreaPhysicalAtCursor()
    {
        NativeMethods.GetCursorPos(out var pt);
        return WinFormsScreen.FromPoint(new System.Drawing.Point(pt.X, pt.Y)).WorkingArea;
    }

    /// <summary>owner 中心所在屏的物理工作区 + 该屏 DPI 缩放（换算只在此发生）。</summary>
    private static (Rectangle wa, double sx, double sy) PhysicalOf(Window owner)
    {
        var source = PresentationSource.FromVisual(owner);
        double sx = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double sy = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        var wa = WinFormsScreen.FromPoint(new System.Drawing.Point(
            (int)((owner.Left + owner.Width / 2) * sx),
            (int)((owner.Top + owner.Height / 2) * sy))).WorkingArea;
        return (wa, sx, sy);
    }
}
