using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SideDesk.Services;

internal sealed class DataDashboardAppWindowTracker
{
    private readonly Func<bool> _isDisposed;
    private readonly Action<IntPtr> _hideFromTaskbar;
    private readonly Action<IntPtr> _closeOwnedWindow;

    public DataDashboardAppWindowTracker(Func<bool> isDisposed,
        Action<IntPtr> hideFromTaskbar, Action<IntPtr> closeOwnedWindow)
    {
        _isDisposed = isDisposed;
        _hideFromTaskbar = hideFromTaskbar;
        _closeOwnedWindow = closeOwnedWindow;
    }

    public async Task TrackProcessWindowAsync(Process proc, List<string> urls, string groupKey, bool hideWindow)
    {
        try
        {
            for (int i = 0; i < 60; i++)
            {
                if (_isDisposed()) return;
                bool exited;
                try { exited = proc.HasExited; } catch { exited = true; }
                if (exited) return;
                var hwnd = proc.MainWindowHandle;
                if (hwnd != IntPtr.Zero)
                {
                    if (!DataDashboardWindowRegistry.Register(hwnd, groupKey, urls, hideWindow, proc.Id)) return;
                    if (hideWindow) NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                    _hideFromTaskbar(hwnd);
                    Framework.RuntimeLog.Debug($"[DataPolling] app-mode window tracked: hwnd=0x{hwnd.ToInt64():X}, hidden={hideWindow}");
                    return;
                }
                await Task.Delay(i < 20 ? 50 : 200);
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] failed to track app window: {ex.Message}");
        }
    }

    public async Task TrackNewWindowAsync(string browserName, List<string> urls,
        string groupKey, List<IntPtr> whitelist)
    {
        try
        {
            for (int scan = 0; scan < 120 && !_isDisposed(); scan++)
            {
                IntPtr claimed = IntPtr.Zero;
                NativeMethods.EnumWindows((hwnd, _) =>
                {
                    if (claimed != IntPtr.Zero) return false;
                    if (whitelist.Contains(hwnd)) return true;
                    if (!IsBrowserTopWindow(hwnd, browserName) || !WindowMatchesLaunch(hwnd, browserName, urls, scan % 10 == 0)) return true;
                    NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
                    if (!DataDashboardWindowRegistry.Register(hwnd, groupKey, urls, true, (int)processId))
                    {
                        if (_isDisposed()) _closeOwnedWindow(hwnd);
                        return true;
                    }
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                    _hideFromTaskbar(hwnd);
                    claimed = hwnd;
                    return false;
                }, IntPtr.Zero);
                if (claimed != IntPtr.Zero)
                {
                    Framework.RuntimeLog.Debug($"[DataPolling] new app-mode window hidden: hwnd=0x{claimed.ToInt64():X}, group={groupKey}");
                    return;
                }
                await Task.Delay(scan < 80 ? 50 : 100);
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] failed to track new app window: {ex.Message}");
        }
    }

    public List<IntPtr> EnumerateBrowserWindows(string browserName)
    {
        var windows = new List<IntPtr>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (IsBrowserTopWindow(hwnd, browserName)) windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    private static bool IsBrowserTopWindow(IntPtr hwnd, string browserName)
    {
        if (!NativeMethods.IsWindowVisible(hwnd) && !NativeMethods.IsIconic(hwnd)) return false;
        var cls = new StringBuilder(64);
        NativeMethods.GetClassName(hwnd, cls, cls.Capacity);
        if (cls.ToString() != "Chrome_WidgetWin_1") return false;
        try
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return false;
            using var process = Process.GetProcessById((int)pid);
            return string.Equals(process.ProcessName, browserName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] browser window process lookup failed: {ex.Message}");
            return false;
        }
    }

    private static bool WindowMatchesLaunch(IntPtr hwnd, string browserName,
        IReadOnlyList<string> urls, bool probeAddressBar)
    {
        var title = new StringBuilder(1024);
        NativeMethods.GetWindowText(hwnd, title, title.Capacity);
        var titleText = title.ToString();
        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) continue;
            if (titleText.Contains(uri.Host, StringComparison.OrdinalIgnoreCase)) return true;
        }

        if (!probeAddressBar) return false;
        var currentUrl = WindowLogger.TryReadBrowserUrlOnce(hwnd, browserName);
        if (string.IsNullOrEmpty(currentUrl)) return false;
        return urls.Any(expected => BrowserUrlMatches(expected, currentUrl));
    }

    internal static bool BrowserUrlMatches(string expectedUrl, string currentUrl)
    {
        if (!Uri.TryCreate(expectedUrl, UriKind.Absolute, out var expected)
            || !Uri.TryCreate(currentUrl, UriKind.Absolute, out var current)) return false;
        return string.Equals(expected.Scheme, current.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(expected.Host, current.Host, StringComparison.OrdinalIgnoreCase)
            && expected.Port == current.Port
            && string.Equals(expected.AbsolutePath.TrimEnd('/'), current.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            && string.Equals(expected.Query, current.Query, StringComparison.Ordinal)
            && string.Equals(WithoutWindowClaim(expected.Fragment), WithoutWindowClaim(current.Fragment), StringComparison.Ordinal);
    }

    private static string WithoutWindowClaim(string fragment)
    {
        var parts = fragment.TrimStart('#').Split('&', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('&', parts.Where(part => !part.StartsWith("sidedesk-window=", StringComparison.Ordinal)));
    }
}
