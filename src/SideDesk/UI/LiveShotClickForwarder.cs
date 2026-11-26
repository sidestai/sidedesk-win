using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.UI;

/// <summary>把卡片内 Stretch.Uniform 图片的 DIP 点击点映射为截图位图像素。</summary>
internal static class LiveShotClickMapper
{
    internal static bool TryMap(Point point, Size displaySize, Size pixelSize,
        LiveShotRegion region, out Point windowPoint)
    {
        windowPoint = default;
        if (!region.IsClickable || !IsFinitePositive(displaySize.Width) ||
            !IsFinitePositive(displaySize.Height) || !IsFinitePositive(pixelSize.Width) ||
            !IsFinitePositive(pixelSize.Height) || region.X < 0 || region.Y < 0 ||
            !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            point.X < 0 || point.Y < 0 || point.X >= displaySize.Width || point.Y >= displaySize.Height)
            return false;

        double scale = Math.Min(displaySize.Width / pixelSize.Width, displaySize.Height / pixelSize.Height);
        double contentWidth = pixelSize.Width * scale;
        double contentHeight = pixelSize.Height * scale;
        double offsetX = (displaySize.Width - contentWidth) / 2;
        double offsetY = (displaySize.Height - contentHeight) / 2;
        double localX = point.X - offsetX;
        double localY = point.Y - offsetY;
        if (localX < 0 || localY < 0 || localX >= contentWidth || localY >= contentHeight)
            return false;

        int pixelX = Math.Clamp((int)Math.Floor(localX / scale + 1e-7), 0, (int)pixelSize.Width - 1);
        int pixelY = Math.Clamp((int)Math.Floor(localY / scale + 1e-7), 0, (int)pixelSize.Height - 1);
        windowPoint = new Point(region.X + pixelX, region.Y + pixelY);
        return true;
    }

    private static bool IsFinitePositive(double value) => double.IsFinite(value) && value > 0;
}

/// <summary>区域采集时的目标身份；点击前必须全部匹配，避免跨设备或句柄复用误点。</summary>
internal sealed record LiveShotTargetIdentity(
    string DeviceId, int ProcessId, long ProcessStartTimeTicks, string WindowClass)
{
    internal bool Matches(LiveShotRegion region) =>
        !string.IsNullOrEmpty(region.OriginDeviceId) &&
        !string.IsNullOrEmpty(region.TargetWindowClass) &&
        region.TargetProcessStartTimeTicks > 0 &&
        region.OriginDeviceId == DeviceId &&
        region.TargetProcessId == ProcessId &&
        region.TargetProcessStartTimeTicks == ProcessStartTimeTicks &&
        region.TargetWindowClass == WindowClass;

    internal static LiveShotTargetIdentity? Capture(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return null;
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
        if (processId == 0) return null;

        try
        {
            using var process = Process.GetProcessById((int)processId);
            long startTicks = process.StartTime.ToUniversalTime().Ticks;
            string windowClass = GetWindowClass(hwnd);
            if (string.IsNullOrEmpty(windowClass)) return null;
            return new LiveShotTargetIdentity(
                DeviceIdService.DeviceId, (int)processId, startTicks, windowClass);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            Framework.RuntimeLog.Debug("liveshot", $"读取目标窗口身份失败：{ex.GetType().Name}");
            return null;
        }
    }

    private static string GetWindowClass(IntPtr hwnd)
    {
        var builder = new StringBuilder(256);
        return NativeMethods.GetClassName(hwnd, builder, builder.Capacity) > 0
            ? builder.ToString()
            : "";
    }
}

internal static class LiveShotClickForwarder
{
    private const uint SendTimeoutMs = 150;
    private const int MaxChildDepth = 16;

    internal static bool IsTargetAlive(LiveShotRegion region)
    {
        if (region.Hwnd == 0) return false;
        var identity = LiveShotTargetIdentity.Capture(new IntPtr(region.Hwnd));
        return identity != null && identity.Matches(region);
    }

    internal static bool TryForward(LiveShotRegion region, Point windowPoint)
    {
        if (!region.IsClickable || region.Hwnd == 0) return false;
        var hwnd = new IntPtr(region.Hwnd);
        var identity = LiveShotTargetIdentity.Capture(hwnd);
        if (identity == null || !identity.Matches(region)) return false;
        if (!NativeMethods.GetWindowRect(hwnd, out RECT windowRect)) return false;

        long screenX = (long)windowRect.Left + (long)Math.Round(windowPoint.X);
        long screenY = (long)windowRect.Top + (long)Math.Round(windowPoint.Y);
        if (screenX < int.MinValue || screenX > int.MaxValue ||
            screenY < int.MinValue || screenY > int.MaxValue) return false;
        var screenPoint = new POINT { X = (int)screenX, Y = (int)screenY };
        if (!TryResolveReceiver(hwnd, screenPoint, identity.ProcessId, out var receiver, out var clientPoint))
            return false;

        return SendClick(receiver, clientPoint);
    }

    private static bool TryResolveReceiver(IntPtr hwnd, POINT screenPoint, int processId,
        out IntPtr receiver, out POINT clientPoint)
    {
        receiver = hwnd;
        clientPoint = screenPoint;
        if (!NativeMethods.GetClientRect(hwnd, out RECT clientRect)) return false;
        if (!NativeMethods.ScreenToClient(hwnd, ref clientPoint) || !Contains(clientRect, clientPoint))
            return false;

        for (int depth = 0; depth < MaxChildDepth; depth++)
        {
            var probe = screenPoint;
            if (!NativeMethods.ScreenToClient(receiver, ref probe)) return false;
            var child = NativeMethods.ChildWindowFromPoint(receiver, probe);
            if (child == IntPtr.Zero || child == receiver) break;
            receiver = child;
        }

        clientPoint = screenPoint;
        if (!NativeMethods.ScreenToClient(receiver, ref clientPoint) ||
            !NativeMethods.GetClientRect(receiver, out RECT receiverRect) ||
            !Contains(receiverRect, clientPoint)) return false;
        NativeMethods.GetWindowThreadProcessId(receiver, out uint receiverProcessId);
        return receiverProcessId == processId;
    }

    private static bool Contains(RECT rect, POINT point) =>
        point.X >= rect.Left && point.X < rect.Right &&
        point.Y >= rect.Top && point.Y < rect.Bottom;

    private static bool SendClick(IntPtr hwnd, POINT point)
    {
        if (point.X < 0 || point.Y < 0 || point.X > ushort.MaxValue || point.Y > ushort.MaxValue)
            return false;
        var lParam = new IntPtr((point.Y << 16) | (point.X & 0xFFFF));
        bool down = NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_LBUTTONDOWN,
            new IntPtr(NativeMethods.MK_LBUTTON), lParam, NativeMethods.SMTO_ABORTIFHUNG,
            SendTimeoutMs, out _) != IntPtr.Zero;
        bool up = NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_LBUTTONUP,
            IntPtr.Zero, lParam, NativeMethods.SMTO_ABORTIFHUNG, SendTimeoutMs, out _) != IntPtr.Zero;
        return down && up;
    }
}
