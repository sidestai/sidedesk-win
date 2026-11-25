using System;
using System.Windows;

namespace SideDesk;

internal static class AppBarDockMode
{
    internal static void ApplyWidth(AppBarWindow window, int width)
    {
        bool registered = window.IsAppBarRegistered;
        window.AppBarWidth = width;
        if (width <= 0)
        {
            if (registered) window.SetHoverExpanded(false);
            window.UnregisterAppBar();
            ActivateZeroWidth(window);
        }
        else if (!registered)
        {
            window.Visibility = Visibility.Visible;
            window.RegisterAppBar();
        }
        else
        {
            window.PositionAppBar();
        }
    }

    internal static void ActivateZeroWidth(AppBarWindow window) => Position(window, expanded: false);

    internal static void SetExpanded(AppBarWindow window, bool expanded) => Position(window, expanded);

    private static void Position(AppBarWindow window, bool expanded)
    {
        var (monitorHandle, monitor) = window.GetTargetMonitorEx();
        window.GetMonitorDpi(monitorHandle, out double dpiX, out double dpiY);
        double scaleX = dpiX / 96.0;
        double scaleY = dpiY / 96.0;
        int widthPhysical = (int)Math.Round(window.ExpandedWidth * scaleX);
        window.Left = window.DockSide == DockEdge.Left
            ? monitor.rcMonitor.Left / scaleX
            : (monitor.rcMonitor.Right - (expanded ? widthPhysical : 0)) / scaleX;
        window.Top = monitor.rcWork.Top / scaleY;
        window.Width = expanded ? window.ExpandedWidth : 0;
        window.Height = monitor.rcWork.Height / scaleY;
        window.Visibility = expanded ? Visibility.Visible : Visibility.Hidden;
    }

    internal static bool IsAtEdge(DockEdge side, RECT monitor, RECT work, POINT cursor)
    {
        const int triggerWidth = 2;
        int offset = side == DockEdge.Left
            ? cursor.X - monitor.Left
            : monitor.Right - 1 - cursor.X;
        return offset >= 0 && offset < triggerWidth
            && cursor.Y >= work.Top && cursor.Y < work.Bottom;
    }
}
