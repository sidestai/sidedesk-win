using System;
using System.Collections.Generic;
using System.Linq;

namespace SideDesk.Services;

internal static class DataDashboardWindowRegistry
{
    private sealed class WindowInfo
    {
        public string GroupKey = "";
        public List<string> Urls = new();
        public bool IsHidden;
        public uint ProcessId;
    }

    private static readonly Dictionary<IntPtr, WindowInfo> Windows = new();
    private static readonly object Lock = new();
    private static bool ShutdownRequested;

    public static bool Register(IntPtr hwnd, string groupKey, IReadOnlyList<string> urls, bool isHidden, int processId)
    {
        if (hwnd == IntPtr.Zero) return false;
        lock (Lock) { if (ShutdownRequested) return false; }
        uint windowProcessId;
        if (processId == 0) NativeMethods.GetWindowThreadProcessId(hwnd, out windowProcessId);
        else windowProcessId = (uint)processId;
        var effectiveGroupKey = string.IsNullOrEmpty(groupKey) ? ("url:" + (urls.FirstOrDefault() ?? "")) : groupKey;
        lock (Lock)
        {
            if (ShutdownRequested || Windows.ContainsKey(hwnd)) return false;
            Windows[hwnd] = new WindowInfo
            {
                GroupKey = effectiveGroupKey,
                Urls = new List<string>(urls),
                IsHidden = isHidden,
                ProcessId = windowProcessId,
            };
            return true;
        }
    }

    public static IntPtr? FindReusable(string groupKey)
    {
        lock (Lock)
        {
            foreach (var (hwnd, window) in Windows)
            {
                if (window.GroupKey != groupKey) continue;
                if (!IsValid(hwnd, window))
                {
                    Windows.Remove(hwnd);
                    continue;
                }
                return hwnd;
            }
        }
        return null;
    }

    public static void MarkShown(IntPtr hwnd)
    {
        lock (Lock)
        {
            if (Windows.TryGetValue(hwnd, out var window)) window.IsHidden = false;
        }
    }

    public static bool IsHidden(IntPtr hwnd)
    {
        lock (Lock)
        {
            return Windows.TryGetValue(hwnd, out var window) && window.IsHidden;
        }
    }

    public static List<IntPtr> GetMatching(Func<string, bool> matches, bool hiddenOnly)
    {
        var result = new List<IntPtr>();
        lock (Lock)
        {
            foreach (var (hwnd, window) in Windows)
            {
                if (hiddenOnly && !window.IsHidden) continue;
                if (!window.Urls.Any(matches)) continue;
                if (!IsValid(hwnd, window))
                {
                    Windows.Remove(hwnd);
                    continue;
                }
                result.Add(hwnd);
            }
        }
        return result;
    }

    public static void CloseOrphaned(HashSet<string> liveGroupKeys, HashSet<string> liveUrls, Action<IntPtr> close)
    {
        var targets = new List<(IntPtr hwnd, WindowInfo window)>();
        lock (Lock)
        {
            targets = Windows
                .Where(kv => !liveGroupKeys.Contains(kv.Value.GroupKey) && !kv.Value.Urls.Any(u => liveUrls.Contains(u)))
                .Select(kv => (kv.Key, kv.Value)).ToList();
            foreach (var (hwnd, _) in targets) Windows.Remove(hwnd);
        }
        CloseValid(targets, close);
    }

    public static List<IntPtr> GetMatchingGroup(string groupKey, Func<string, bool>? matches = null, bool hiddenOnly = false)
    {
        var result = new List<IntPtr>();
        lock (Lock)
        {
            foreach (var (hwnd, window) in Windows)
            {
                if (window.GroupKey != groupKey || (hiddenOnly && !window.IsHidden)) continue;
                if (matches != null && !window.Urls.Any(matches)) continue;
                if (!IsValid(hwnd, window))
                {
                    Windows.Remove(hwnd);
                    continue;
                }
                result.Add(hwnd);
            }
        }
        return result;
    }

    public static void Shutdown(Action<IntPtr> close)
    {
        List<(IntPtr hwnd, WindowInfo window)> targets;
        lock (Lock)
        {
            ShutdownRequested = true;
            targets = Windows.Select(kv => (kv.Key, kv.Value)).ToList();
            Windows.Clear();
        }
        CloseValid(targets, close);
    }

    public static void Reset()
    {
        lock (Lock)
        {
            ShutdownRequested = false;
            Windows.Clear();
        }
    }

    private static void CloseValid(List<(IntPtr hwnd, WindowInfo window)> targets, Action<IntPtr> close)
    {
        foreach (var (hwnd, window) in targets)
        {
            if (IsValid(hwnd, window)) close(hwnd);
        }
    }

    private static bool IsValid(IntPtr hwnd, WindowInfo window)
    {
        if (!NativeMethods.IsWindow(hwnd)) return false;
        if (window.ProcessId == 0) return true;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
        return processId == window.ProcessId;
    }
}
