using System;
using System.Windows;
using System.Windows.Media.Imaging;
using SideDesk.Models;

namespace SideDesk.UI;

/// <summary>
/// 「实时截屏」卡片的区域抓取（#860）：PrintWindow 把目标窗口渲染进内存 DC 后裁剪区域。
/// <para>
/// 选 PrintWindow 而不是 BitBlt 屏幕抓取：**窗口被遮挡也能截到**（BitBlt 屏幕只能拿到
/// 合成结果，目标被盖住就截到遮挡物）。代价是少数应用（受 DRM 保护的视频、部分游戏）
/// 对 WM_PRINT 渲染黑屏——该类窗口本就适合用失效态提示，不做兜底。
/// </para>
/// <para>
/// 可在后台线程调用（PrintWindow 是 SendMessage 语义，跨线程安全）；返回的
/// <see cref="BitmapSource"/> 已 Freeze，可跨线程交给 UI。坐标全程物理像素。
/// </para>
/// </summary>
internal static class LiveShotCapture
{
    /// <summary>目标窗口是否仍存活（关闭/句柄失效即 false，行进入失效态）</summary>
    internal static bool IsAlive(LiveShotRegion region) =>
        region.Hwnd != 0 && NativeMethods.IsWindow(new IntPtr(region.Hwnd)) &&
        (!region.IsClickable || LiveShotClickForwarder.IsTargetAlive(region));

    /// <summary>
    /// 抓取整个窗口（不裁剪）；失败返回 null。用于框选对话框的底图：把目标窗口一次性截下来，
    /// 用户在这张静态图上画框——避免透明覆盖层对下层窗口的鼠标穿透（#860 反馈）。
    /// 返回位图的 <c>PixelWidth/Height</c> 即窗口物理像素尺寸，图上坐标除以显示缩放就是
    /// 「相对窗口左上」的物理像素，与 <see cref="LiveShotRegion"/> 存储口径一致。
    /// </summary>
    internal static BitmapSource? CaptureWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return null;
        if (!NativeMethods.GetWindowRect(hwnd, out var rc)) return null;
        int ww = rc.Right - rc.Left, hh = rc.Bottom - rc.Top;
        if (ww <= 0 || hh <= 0) return null;

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
        IntPtr hBmp = NativeMethods.CreateCompatibleBitmap(screenDc, ww, hh);
        IntPtr oldBmp = IntPtr.Zero;
        try
        {
            oldBmp = NativeMethods.SelectObject(memDc, hBmp);
            if (!NativeMethods.PrintWindow(hwnd, memDc, NativeMethods.PW_RENDERFULLCONTENT)) return null;
            var full = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            full.Freeze();
            return full;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Error("liveshot", ex);
            return null;
        }
        finally
        {
            if (oldBmp != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldBmp);
            NativeMethods.DeleteObject(hBmp);
            NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>抓取一个区域；窗口已关闭或抓取失败返回 null（调用方展示失效/重试）。</summary>
    internal static BitmapSource? Capture(LiveShotRegion region)
    {
        var hwnd = new IntPtr(region.Hwnd);
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return null;
        if (!NativeMethods.GetWindowRect(hwnd, out var rc)) return null;
        int ww = rc.Right - rc.Left, hh = rc.Bottom - rc.Top;
        if (ww <= 0 || hh <= 0) return null;

        // 窗口可能比框选时变小：区域钳进当前窗口范围，越界即视为无效
        int x = Math.Clamp(region.X, 0, ww - 1);
        int y = Math.Clamp(region.Y, 0, hh - 1);
        int w = Math.Min(region.Width, ww - x);
        int h = Math.Min(region.Height, hh - y);
        if (w <= 0 || h <= 0) return null;

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
        IntPtr hBmp = NativeMethods.CreateCompatibleBitmap(screenDc, ww, hh);
        IntPtr oldBmp = IntPtr.Zero;
        try
        {
            oldBmp = NativeMethods.SelectObject(memDc, hBmp);
            if (!NativeMethods.PrintWindow(hwnd, memDc, NativeMethods.PW_RENDERFULLCONTENT)) return null;
            var full = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var cropped = new CroppedBitmap(full, new Int32Rect(x, y, w, h));
            cropped.Freeze();
            return cropped;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Error("liveshot", ex);
            return null;
        }
        finally
        {
            if (oldBmp != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldBmp);
            NativeMethods.DeleteObject(hBmp);
            NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
