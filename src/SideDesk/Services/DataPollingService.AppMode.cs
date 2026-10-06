using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ChromeProtocol.Domains;
using ChromeProtocol.Runtime.Messaging.WebSockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using SideDesk.Models;


namespace SideDesk.Services;

/// <summary>数据轮询：app 模式窗口启动/隐藏/唤出（#333 从主文件拆出）。</summary>
public partial class DataPollingService
{
    /// <summary>以 app 模式在用户浏览器中启动 URL（干净独立窗口，不在主浏览器新建普通标签页）</summary>
    private async Task<Target.TargetIDType?> LaunchAppModeAsync(DefaultProtocolClient client, string exePath, string userDataDir, string url)
    {
        try
        {
            // 启动前快照已有 page target：新窗口 URL 被重定向改写（登录/语言跳转）时，
            // 也能按“新增 target”识别出我们打开的窗口
            var beforeResult = await client.SendCommandAsync(Target.GetTargets());
            var beforePages = beforeResult.TargetInfos.Where(t => t.Type == "page").ToList();
            var beforeIds = beforePages.Select(t => t.TargetId).ToList();

            // 已存在属于该 URL 的页面（上次打开的窗口还在、或页面停在登录重定向页）→ 直接复用，
            // 不再启动新窗口（避免每次超时都多弹一个窗口）
            var matches = beforePages.Where(t => PageBelongsToUrl(t.Url, url)).ToList();
            if (matches.Count > 0)
            {
                // 历史失败遗留的重复窗口（修复前每次超时多弹一个）：保留一个，其余经 CDP 关掉
                foreach (var extra in matches.Skip(1))
                {
                    try
                    {
                        await client.SendCommandAsync(Target.CloseTarget(extra.TargetId));
                        Framework.RuntimeLog.Debug($"[DataPolling] 🧹 closing duplicate app-mode window: {extra.TargetId} ({extra.Url})");
                    }
                    catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] failed to close duplicate window: {ex.Message}"); }
                }
                var existing = matches[0];
                lock (_openedAppTargetsLock) { _openedAppTargets.Add((client, existing.TargetId, url)); }
                Framework.RuntimeLog.Debug($"[DataPolling] ✓ reusing existing app-mode page: {url} -> {existing.TargetId} (actual URL: {existing.Url})");
                // 仅当页面位于单标签窗口（我们打开的 app 窗口）才最小化；
                // 多标签窗口说明可能是用户自己在主浏览器开的页，不能把用户整个浏览器最小化
                if (await IsSingleTabWindowAsync(client, existing.TargetId))
                    await MinimizeTargetWindowAsync(client, existing.TargetId);
                else
                    Framework.RuntimeLog.Debug("[DataPolling] reused page is in a multi-tab window (not an app window), skipping hide to avoid affecting the user's browser");
                return existing.TargetId;
            }

            var proc = LaunchAppModeProcess(exePath, userDataDir, url, hideWindow: true);
            if (proc == null) return null;

            // app 窗口会在已运行的浏览器进程中打开，等待其页面出现在 CDP target 列表
            var host = GetUrlHost(url);
            List<string>? lastUrls = null;
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(1000);
                var result = await client.SendCommandAsync(Target.GetTargets());
                var pages = result.TargetInfos.Where(t => t.Type == "page" && !string.IsNullOrEmpty(t.Url)).ToList();
                lastUrls = pages.Select(p => p.Url ?? "").ToList();

                // 1) URL 归属匹配（含页面被重定向到登录页、回调参数指向目标 URL 的情形）
                var found = pages.FirstOrDefault(t => PageBelongsToUrl(t.Url, url));
                // 2) 归属匹配不上 → 按新增 target 识别，限同域名避免误抓用户另开的页面
                if (found == null && host != null)
                    found = pages.FirstOrDefault(t => !beforeIds.Any(id => id == t.TargetId) && GetUrlHost(t.Url ?? "") == host);
                if (found != null)
                {
                    // 记录本次打开的页面，关闭软件时经 CDP 关闭该窗口；点击数据项时也用它直接显示已打开的窗口
                    lock (_openedAppTargetsLock) { _openedAppTargets.Add((client, found.TargetId, url)); }
                    Framework.RuntimeLog.Debug($"[DataPolling] ✓ app-mode page ready: {url} -> {found.TargetId} (actual URL: {found.Url})");
                    // 稍候委托完成（启动进程退出）再判断是否需要 CDP 兜底：
                    // 进程自持 → HideAppWindowWhenReadyAsync 已用 SW_HIDE 处理；已委托 → 监视器已 SW_HIDE，最小化仅作兜底
                    for (int w = 0; w < 8; w++)
                    {
                        bool exitedNow;
                        try { exitedNow = proc.HasExited; } catch { exitedNow = false; }
                        if (exitedNow) break;
                        await Task.Delay(250);
                    }
                    await HideDelegatedAppWindowAsync(client, found.TargetId, proc);
                    return found.TargetId;
                }
            }

            // 诊断：打印当前 CDP 连接可见的全部页面，帮助定位“页面明明打开了却找不到”：
            // - 列表中根本没有目标页 → 窗口开在了另一个浏览器进程（--app 未带 --user-data-dir，
            //   被委托给拥有默认用户数据目录的实例，而 SideDesk 连接的不是它）；
            // - 列表中有目标页但 URL 不同 → 页面重定向改写了地址
            var visible = lastUrls == null || lastUrls.Count == 0 ? "（无页面）" : string.Join(" | ", lastUrls);
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ app-mode page wait timeout: {url}; visible pages on current connection: {visible}");
            return null;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ app-mode page wait error: {ex.Message}");
            return null;
        }
    }

    /// <summary>取 URL 的域名（无法解析时返回 null）</summary>
    private static string? GetUrlHost(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : null;

    /// <summary>启动 app 模式浏览器进程（干净独立窗口，无地址栏/标签栏）。启动成功返回进程，失败返回 null。
    /// hideWindow=true 时（数据卡片后台抓取）在窗口出现后用 ShowWindow(SW_HIDE) 隐藏，不占用屏幕。
    /// hideFromTaskbar=true 时（点击数据项打开）在窗口出现后设为工具窗口样式，不在任务栏显示。
    /// useNewWindow + newWindowUrls：一个 --new-window 窗口内开多个 URL 作为多 tab（同看板分组多数据点共用一窗）。</summary>
    private static Process? LaunchAppModeProcess(string exePath, string userDataDir, string url, bool hideWindow = false, bool hideFromTaskbar = false, bool useNewWindow = false, IReadOnlyList<string>? newWindowUrls = null, string? groupKey = null)
    {
        try
        {
            // 窗口内实际承载的 URL 列表：--new-window 多 URL 时用传入组，否则单个 url
            var winUrls = (useNewWindow && newWindowUrls != null && newWindowUrls.Count > 0)
                ? newWindowUrls.ToList()
                : new List<string> { url };
            // --new-window：普通独立新窗口（插件模式用：页面在用户浏览器实例内加载，扩展内容脚本可注入并推送值；多 URL = 多 tab）；
            // --app：无地址栏的干净应用窗口（CDP 模式用）
            var args = useNewWindow
                ? "--new-window " + string.Join(" ", winUrls.Select(u => $"\"{u}\""))
                : $"--app=\"{url}\"";
            // 后台抓取窗口：创建即落在屏幕外（-32000,-32000），消除“先可见再 SW_HIDE”的肉眼闪烁；
            // 新建进程与委托给已运行浏览器的新窗口都会消费本次命令行；浏览器不认该开关时由监视器兜底
            if (hideWindow)
                args += " --window-position=-32000,-32000";
            if (!string.IsNullOrEmpty(userDataDir))
                args += $" --user-data-dir=\"{userDataDir}\"";

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                // STARTF_USESHOWWINDOW + SW_HIDE：浏览器若尊重启动显示状态则首帧即隐藏（与 off-screen 双保险）
                WindowStyle = hideWindow ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
            };
            // 启动前快照该浏览器的已有窗口（每次启动各自持有，避免并发启动互相污染白名单）；
            // 启动后新出现的同浏览器窗口即为我们打开的 app 窗口（隐藏或去任务栏都靠它识别）
            List<IntPtr>? whitelist = null;
            var browserName = Path.GetFileNameWithoutExtension(exePath);
            if (hideWindow || hideFromTaskbar)
                whitelist = EnumerateBrowserWindows(browserName);

            var proc = Process.Start(psi);
            if (proc != null)
            {
                _launchedProcesses.Add(proc);
                lock (_appModeWindowsLock) { _appModeWindows.Add((proc, url)); }
                if (hideWindow)
                {
                    // 双保险：进程自持 → 拿到窗口句柄直接隐藏；委托给已运行浏览器（进程退出）→ 枚举监视器兜底
                    _ = Task.Run(() => HideAppWindowWhenReadyAsync(proc));
                    _ = Task.Run(() => HideNewBrowserWindowsWatcherAsync(browserName, winUrls, groupKey ?? "", whitelist!));
                }
                else if (hideFromTaskbar)
                {
                    // 点击打开的窗口保持可见，但移除任务栏按钮（进程自持/委托两种情况都由枚举监视器覆盖）
                    _ = Task.Run(() => ExcludeNewAppWindowFromTaskbarAsync(browserName, whitelist!));
                }
            }
            Framework.RuntimeLog.Debug($"[DataPolling] launching in app mode: {exePath} {args}");
            return proc;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ app-mode launch failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>轮询等待 app 窗口句柄出现，然后用 ShowWindow(SW_HIDE) 隐藏（数据卡片后台窗口，不占用屏幕）。
    /// 窗口委托给已运行浏览器（启动进程自身退出）时拿不到本进程句柄，则放弃隐藏。</summary>
    private static async Task HideAppWindowWhenReadyAsync(Process proc)
    {
        try
        {
            for (int i = 0; i < 60; i++) // 最长约 9 秒
            {
                bool exited;
                try { exited = proc.HasExited; } catch { exited = true; }
                if (exited) return; // 已委托给运行中的浏览器，窗口不归本进程管
                var hwnd = proc.MainWindowHandle;
                if (hwnd != IntPtr.Zero)
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                    Framework.RuntimeLog.Debug("[DataPolling] 🙈 app-mode window hidden (background window of data module; click the data item to show again)");
                    return;
                }
                await Task.Delay(i < 20 ? 50 : 200); // 前 1 秒高频，压缩隐藏前的可见残留
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] failed to hide app window: {ex.Message}");
        }
    }

    /// <summary>判断窗口是否指定浏览器的顶层窗口：可见 + Chrome_WidgetWin_1 类 + 归属浏览器进程</summary>
    private static bool IsBrowserTopWindow(IntPtr hwnd, string browserName)
    {
        if (!NativeMethods.IsWindowVisible(hwnd)) return false;
        var cls = new StringBuilder(64);
        NativeMethods.GetClassName(hwnd, cls, cls.Capacity);
        if (cls.ToString() != "Chrome_WidgetWin_1") return false;
        try
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return false;
            using var p = Process.GetProcessById((int)pid);
            return string.Equals(p.ProcessName, browserName, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>枚举指定浏览器当前可见的顶层窗口句柄（供启动前白名单）</summary>
    private static List<IntPtr> EnumerateBrowserWindows(string browserName)
    {
        var list = new List<IntPtr>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            try { if (IsBrowserTopWindow(hwnd, browserName)) list.Add(hwnd); } catch { }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>app 模式启动后的新窗口监视器：短时间内反复枚举，把白名单之外新出现的浏览器窗口
    /// 用 ShowWindow(SW_HIDE) 隐藏。不依赖启动进程句柄——窗口委托给已运行浏览器（进程已退出）也能藏住。
    /// 白名单为本次启动的启动前快照，不受其他并发启动影响。</summary>
    private static async Task HideNewBrowserWindowsWatcherAsync(string browserName, List<string> urls, string groupKey, List<IntPtr> whitelist)
    {
        try
        {
            for (int i = 0; i < 120; i++) // 最长约 18 秒，覆盖页面加载/委托延迟
            {
                NativeMethods.EnumWindows((hwnd, _) =>
                {
                    try
                    {
                        lock (_appModeHiddenHwnds) { if (_appModeHiddenHwnds.ContainsKey(hwnd)) return true; }
                        if (whitelist.Contains(hwnd)) return true;
                        if (!IsBrowserTopWindow(hwnd, browserName)) return true;
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                        lock (_appModeHiddenHwnds)
                        {
                            _appModeHiddenHwnds[hwnd] = new HiddenWindow
                            {
                                GroupKey = string.IsNullOrEmpty(groupKey) ? ("url:" + (urls.FirstOrDefault() ?? "")) : groupKey,
                                Urls = new List<string>(urls)
                            };
                        }
                        Framework.RuntimeLog.Debug($"[DataPolling] 🙈 newly opened app-mode window hidden (hwnd=0x{hwnd.ToInt64():X}, {urls.Count} tab(s)); click the data item to show again");
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
                await Task.Delay(i < 40 ? 50 : 200); // 前 2 秒高频：浏览器不认 off-screen 开关时尽快藏住，压缩闪烁
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] app window watcher error: {ex.Message}");
        }
    }

    /// <summary>移除窗口的任务栏按钮：加 WS_EX_TOOLWINDOW 并去掉 WS_EX_APPWINDOW。
    /// 数据卡片打开的 app 窗口统一由点击数据项管理显隐，不占用任务栏</summary>
    private static void HideWindowFromTaskbar(IntPtr hwnd)
    {
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        ex = (ex | NativeMethods.WS_EX_TOOLWINDOW) & ~NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, ex);
    }

    /// <summary>app 模式启动后的新窗口监视器（点击数据项打开场景）：把白名单之外新出现的浏览器窗口
    /// 设为工具窗口样式（不进任务栏）。不依赖启动进程句柄——窗口委托给已运行浏览器也能覆盖。
    /// 命中后继续重套样式约 2 秒，对抗浏览器初始化阶段可能重置扩展样式</summary>
    private static async Task ExcludeNewAppWindowFromTaskbarAsync(string browserName, List<IntPtr> whitelist)
    {
        try
        {
            int styledPasses = 0;
            for (int i = 0; i < 50; i++) // 最长约 10 秒，覆盖页面加载/委托延迟
            {
                bool styledAny = false;
                NativeMethods.EnumWindows((hwnd, _) =>
                {
                    try
                    {
                        if (whitelist.Contains(hwnd)) return true;
                        if (!IsBrowserTopWindow(hwnd, browserName)) return true;
                        HideWindowFromTaskbar(hwnd);
                        styledAny = true;
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);

                if (styledAny)
                {
                    if (++styledPasses == 1)
                        Framework.RuntimeLog.Debug("[DataPolling] 🙈 removed clicked app-mode window from taskbar (show/hide still managed by clicking the data item)");
                    if (styledPasses >= 10) break; // 连续重套约 2 秒后停止
                }
                await Task.Delay(200);
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] app window taskbar-removal watcher error: {ex.Message}");
        }
    }

    /// <summary>重新隐藏被 SW_HIDE 藏过、又被浏览器重新显示出来的窗口（页面 JS focus/激活等）。
    /// 用户点击数据项主动显示的窗口已从记录中移除，不受影响</summary>
    private static void ReassertHiddenAppWindows(string url)
    {
        List<IntPtr> targets;
        lock (_appModeHiddenHwnds)
        {
            targets = _appModeHiddenHwnds.Where(kv => kv.Value.Urls.Any(u => UrlMatches(u, url))).Select(kv => kv.Key).ToList();
        }
        foreach (var hwnd in targets)
        {
            try
            {
                if (!NativeMethods.IsWindow(hwnd))
                {
                    lock (_appModeHiddenHwnds) { _appModeHiddenHwnds.Remove(hwnd); }
                    continue;
                }
                if (NativeMethods.IsWindowVisible(hwnd))
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
            }
            catch { }
        }
    }

    /// <summary>显示被新窗口监视器 SW_HIDE 隐藏的窗口（点击数据项时按网址匹配恢复）；无对应隐藏窗口返回 false</summary>
    private static bool ShowHiddenAppHwnds(string url)
    {
        List<IntPtr> targets;
        lock (_appModeHiddenHwnds)
        {
            targets = _appModeHiddenHwnds.Where(kv => kv.Value.Urls.Any(u => UrlMatches(u, url))).Select(kv => kv.Key).ToList();
        }
        if (targets.Count == 0) return false;
        bool shown = false;
        foreach (var hwnd in targets)
        {
            try
            {
                if (!NativeMethods.IsWindow(hwnd))
                {
                    lock (_appModeHiddenHwnds) { _appModeHiddenHwnds.Remove(hwnd); }
                    continue;
                }
                BringOnScreenIfOffScreen(hwnd); // 创建时在屏幕外的窗口，恢复显示前先移回可见区域
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
                NativeMethods.SetForegroundWindow(hwnd);
                HideWindowFromTaskbar(hwnd); // 数据卡片窗口恢复显示后仍不进任务栏
                lock (_appModeHiddenHwnds) { _appModeHiddenHwnds.Remove(hwnd); }
                shown = true;
            }
            catch { }
        }
        if (shown) Framework.RuntimeLog.Debug($"[DataPolling] ✓ hidden app-mode window shown: {url}");
        return shown;
    }

    /// <summary>恢复显示时把屏幕外窗口（-32000,-32000 创建的后台抓取窗口）移回主屏可见区居中；已在屏内的窗口不动。</summary>
    private static void BringOnScreenIfOffScreen(IntPtr hwnd)
    {
        try
        {
            if (!NativeMethods.GetWindowRect(hwnd, out var rc)) return;
            var wa = new RECT();
            if (!NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETWORKAREA, 0, ref wa, 0)) return;
            // 完全落在可见区外才算屏幕外（含 -32000 创建位）
            bool off = rc.Right <= wa.Left || rc.Left >= wa.Right || rc.Bottom <= wa.Top || rc.Top >= wa.Bottom;
            if (!off) return;
            int w = rc.Width is >= 200 and <= 4096 ? rc.Width : 1024;
            int h = rc.Height is >= 150 and <= 4096 ? rc.Height : 768;
            int x = wa.Left + Math.Max(0, (wa.Right - wa.Left - w) / 2);
            int y = wa.Top + Math.Max(0, (wa.Bottom - wa.Top - h) / 2);
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, 0);
        }
        catch { }
    }

    /// <summary>判断页面所在窗口是否为单标签窗口（app 模式窗口的特征）：
    /// 同窗口内还有其他 page target 则返回 false（说明是用户的多标签浏览器窗口）</summary>
    private static async Task<bool> IsSingleTabWindowAsync(DefaultProtocolClient client, Target.TargetIDType targetId)
    {
        try
        {
            var win = await client.SendCommandAsync(Browser.GetWindowForTarget(targetId));
            var result = await client.SendCommandAsync(Target.GetTargets());
            foreach (var p in result.TargetInfos.Where(t => t.Type == "page" && t.TargetId != targetId))
            {
                try
                {
                    var w2 = await client.SendCommandAsync(Browser.GetWindowForTarget(p.TargetId));
                    if (Equals(w2.WindowId, win.WindowId)) return false;
                }
                catch { }
            }
            return true;
        }
        catch { return true; }
    }

    /// <summary>经 CDP 把 app 窗口最小化隐藏（委托给已运行浏览器的窗口拿不到进程句柄，只能走窗口控制）。
    /// CDP 无真正的 hide，最小化是最佳近似；点击数据项时经 RestoreCdpHiddenTargetAsync 恢复</summary>
    private static async Task MinimizeTargetWindowAsync(DefaultProtocolClient client, Target.TargetIDType targetId)
    {
        try
        {
            var win = await client.SendCommandAsync(Browser.GetWindowForTarget(targetId));
            await client.SendCommandAsync(Browser.SetWindowBounds(win.WindowId,
                new Browser.BoundsType(null, null, null, null, new Browser.WindowStateType("minimized"))));
            _cdpHiddenTargets[targetId] = 0;
            Framework.RuntimeLog.Debug("[DataPolling] 🙈 window delegated to running browser, hidden via CDP (minimized; click the data item to show)");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] failed to hide window via CDP: {ex.Message}");
        }
    }

    /// <summary>启动进程已退出（窗口委托给已运行浏览器）时经 CDP 最小化隐藏；
    /// 进程还活着则 HideAppWindowWhenReadyAsync 已用 ShowWindow(SW_HIDE) 处理，跳过</summary>
    private static async Task HideDelegatedAppWindowAsync(DefaultProtocolClient client, Target.TargetIDType targetId, Process proc)
    {
        bool exited;
        try { exited = proc.HasExited; } catch { exited = false; }
        if (!exited) return;
        await MinimizeTargetWindowAsync(client, targetId);
    }

    /// <summary>CDP 跟踪的 app 窗口（委托给已运行浏览器、无进程句柄）去任务栏：
    /// 按页面标题精确匹配同标题的 Chrome_WidgetWin_1 窗口再套工具窗口样式。
    /// app 模式窗口标题与页面标题一致；用户主浏览器窗口带“- 浏览器名”后缀，不会误伤</summary>
    private static async Task HideTargetWindowFromTaskbarAsync(DefaultProtocolClient client, Target.TargetIDType targetId)
    {
        try
        {
            var result = await client.SendCommandAsync(Target.GetTargets());
            var title = result.TargetInfos.FirstOrDefault(t => t.TargetId == targetId)?.Title;
            if (string.IsNullOrEmpty(title)) return;
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                try
                {
                    if (!NativeMethods.IsWindowVisible(hwnd)) return true;
                    var cls = new StringBuilder(64);
                    NativeMethods.GetClassName(hwnd, cls, cls.Capacity);
                    if (cls.ToString() != "Chrome_WidgetWin_1") return true;
                    var sb = new StringBuilder(512);
                    NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
                    if (sb.ToString() == title) HideWindowFromTaskbar(hwnd);
                }
                catch { }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] failed to remove CDP window from taskbar: {ex.Message}");
        }
    }

    /// <summary>恢复经 CDP 最小化隐藏的窗口（点击数据项显示时调用；未隐藏过则直接跳过）</summary>
    private static async Task RestoreCdpHiddenTargetAsync(DefaultProtocolClient client, Target.TargetIDType targetId)
    {
        if (!_cdpHiddenTargets.TryRemove(targetId, out _)) return;
        try
        {
            var win = await client.SendCommandAsync(Browser.GetWindowForTarget(targetId));
            await client.SendCommandAsync(Browser.SetWindowBounds(win.WindowId,
                new Browser.BoundsType(null, null, null, null, new Browser.WindowStateType("normal"))));
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] failed to restore window: {ex.Message}");
        }
    }

    /// <summary>以 app 模式（干净独立窗口）打开数据项的目标网址，供外部调用（如点击数据看板项）。
    /// 若该网址的 app 窗口已经打开过，则直接把它切到前台，不再重复启动新窗口。</summary>
    public void OpenItemUrlInAppMode(DataDashboardItem item)
    {
        var url = item?.TargetUrl;
        if (string.IsNullOrEmpty(url)) return;
        _ = OpenOrShowAppModeAsync(item!);
    }

    /// <summary>先尝试显示已打开的 app 窗口；没有才启动新窗口，启动成功后记录 target 供下次复用。
    /// 插件模式：优先复用之前 --new-window 拉起的窗口（含隐藏窗口，上面第 1/2 步已覆盖）；
    /// 其次请扩展把浏览器里已打开的匹配标签页切到前台（含用户自己开的页）；
    /// 都没有才以 --new-window 新开可见窗口（与取数窗口同形态，便于直接查看页面出了什么问题）</summary>
    private async Task OpenOrShowAppModeAsync(DataDashboardItem item)
    {
        if (await TryShowOpenedAppWindowAsync(item)) return;

        var appSettings = ((App)Application.Current).AppSettings;
        var isExtensionMode = string.Equals(appSettings?.DataConnectionMode, "extension", StringComparison.OrdinalIgnoreCase);

        // 插件模式：请扩展把已打开的匹配标签页切到前台（可能是用户自己开的页，避免重复开窗）
        if (isExtensionMode && await RequestExtensionShowTabAsync(item.TargetUrl)) return;

        var (exePath, userDataDir, _) = ResolveBrowserConfig(item, appSettings);

        // 未指定 Profile 时，自动检测浏览器默认 User Data 目录以复用登录态
        if (string.IsNullOrEmpty(userDataDir) && !string.IsNullOrEmpty(exePath))
            userDataDir = DetectDefaultUserDataDir(exePath);

        // 优先用数据项配置的浏览器 + Profile 打开（复用登录态）；窗口不进任务栏。
        // 插件模式用 --new-window（与取数窗口同形态），其余用 --app
        if (!string.IsNullOrEmpty(exePath) && LaunchAppModeProcess(exePath, userDataDir, item.TargetUrl, hideFromTaskbar: true, useNewWindow: isExtensionMode) != null)
        {
            // CDP target 记录仅对 CDP 模式有意义（插件模式下等不到 CDP 连接，白白耗时 8 秒）
            if (!isExtensionMode) await RecordClickedAppTargetAsync(item);
            return;
        }

        // 回退：找不到浏览器或启动失败 → 系统默认方式打开
        try { Process.Start(new ProcessStartInfo(item.TargetUrl) { UseShellExecute = true }); } catch { }
    }

    /// <summary>待应答的 showTab 请求（requestId → 扩展是否成功把标签页切到前台）</summary>
    private static readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _showTabPending = new();

    /// <summary>插件模式：请扩展把匹配 URL 的已打开标签页切到前台（showTab/showTabResult，3 秒超时），
    /// 成功返回 true。用于点击数据项时直接展示取数页面（含登录态/报错现场），方便排查数据问题</summary>
    private static async Task<bool> RequestExtensionShowTabAsync(string url)
    {
        var ws = Composition.AppContainer.Resolve<WebSocketServerService>();
        if (!ws.IsRunning || ws.ClientCount == 0 || string.IsNullOrEmpty(url)) return false;

        var requestId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _showTabPending[requestId] = tcs;
        try
        {
            await ws.BroadcastAsync(Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                type = "showTab",
                requestId,
                url
            }));
            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(3)));
            var ok = done == tcs.Task && await tcs.Task;
            if (!ok) Framework.RuntimeLog.Debug($"[DataPolling] showTab no matching tab: {url}");
            return ok;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] showTab failed: {ex.Message}");
            return false;
        }
        finally { _showTabPending.TryRemove(requestId, out _); }
    }

    /// <summary>处理扩展的 showTabResult 应答（App.BackendWs 调用）</summary>
    public void HandleExtensionShowTabResult(string? requestId, bool success)
    {
        if (string.IsNullOrEmpty(requestId)) return;
        if (_showTabPending.TryRemove(requestId, out var tcs)) tcs.TrySetResult(success);
    }

    /// <summary>查找已打开的 app 模式窗口并显示：优先用启动进程句柄直接激活（我们打开的窗口），
    /// 其次查 CDP 记录/同浏览器内匹配页面（窗口被委托给已运行浏览器时的兜底）</summary>
    private async Task<bool> TryShowOpenedAppWindowAsync(DataDashboardItem item)
    {
        var url = item.TargetUrl;

        // 1. 我们启动的 app 窗口进程还活着 → 直接激活显示（最小化则恢复）
        List<(Process proc, string url)> procSnapshot;
        lock (_appModeWindowsLock) { procSnapshot = new List<(Process, string)>(_appModeWindows); }
        foreach (var (proc, procUrl) in procSnapshot)
        {
            if (!UrlMatches(procUrl, url)) continue;
            bool exited;
            try { exited = proc.HasExited; } catch { exited = true; }
            if (exited)
            {
                lock (_appModeWindowsLock) { _appModeWindows.Remove((proc, procUrl)); }
                continue;
            }
            try
            {
                proc.WaitForInputIdle(500);
                var hwnd = proc.MainWindowHandle;
                if (hwnd != IntPtr.Zero)
                {
                    // 恢复最小化或被隐藏的窗口（数据卡片后台窗口默认以 SW_HIDE 隐藏）；
                    // 从隐藏记录中移除，避免后续轮询的 ReassertHiddenAppWindows 把用户正在看的窗口又藏回去
                    NativeMethods.ShowWindow(hwnd, NativeMethods.IsIconic(hwnd) ? NativeMethods.SW_RESTORE : NativeMethods.SW_SHOW);
                    NativeMethods.SetForegroundWindow(hwnd);
                    HideWindowFromTaskbar(hwnd); // 数据卡片窗口重套去任务栏样式（防浏览器重置）
                    lock (_appModeHiddenHwnds) { _appModeHiddenHwnds.Remove(hwnd); }
                    Framework.RuntimeLog.Debug($"[DataPolling] ✓ previously opened app window activated and shown: {url}");
                    return true;
                }
            }
            catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] failed to activate app window: {ex.Message}"); }
        }

        // 2. 委托给已运行浏览器的窗口被新窗口监视器 SW_HIDE 隐藏过 → 按句柄直接恢复显示
        if (ShowHiddenAppHwnds(url)) return true;

        // 3. 本服务经 CDP 记录过的 app 页面（如窗口被委托给已运行浏览器，启动进程已退出）
        List<(DefaultProtocolClient client, Target.TargetIDType targetId, string url)> snapshot;
        lock (_openedAppTargetsLock) { snapshot = new List<(DefaultProtocolClient, Target.TargetIDType, string)>(_openedAppTargets); }
        foreach (var t in snapshot)
        {
            if (!UrlMatches(t.url, url)) continue;
            await RestoreCdpHiddenTargetAsync(t.client, t.targetId);
            if (await BringTargetToFrontAsync(t.client, t.targetId))
            {
                await HideTargetWindowFromTaskbarAsync(t.client, t.targetId);
                return true;
            }
            // target 已不存在（窗口被手动关闭）→ 移除失效记录
            lock (_openedAppTargetsLock) { _openedAppTargets.Remove(t); }
        }

        // 4. 同浏览器内匹配 URL 的其他页面（覆盖此前打开但未记录的窗口）
        var conn = GetConnection(GetConnectionKey(item));
        if (conn?.Client != null)
        {
            try
            {
                var targetId = await FindTabByUrlStrictAsync(conn.Client, url);
                if (targetId != null)
                {
                    await RestoreCdpHiddenTargetAsync(conn.Client, targetId);
                    if (await BringTargetToFrontAsync(conn.Client, targetId))
                    {
                        await HideTargetWindowFromTaskbarAsync(conn.Client, targetId);
                        lock (_openedAppTargetsLock) { _openedAppTargets.Add((conn.Client, targetId, url)); }
                        return true;
                    }
                }
            }
            catch { }
        }
        return false;
    }

    private static bool UrlMatches(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Attach 到 target 并把页面切到前台（app 模式窗口即被激活显示）；target 已失效时返回 false</summary>
    private static async Task<bool> BringTargetToFrontAsync(DefaultProtocolClient client, Target.TargetIDType targetId)
    {
        try
        {
            var result = await client.SendCommandAsync(Target.GetTargets());
            if (!result.TargetInfos.Any(t => t.TargetId == targetId)) return false;
            var attachResult = await client.SendCommandAsync(Target.AttachToTarget(targetId, Flatten: true));
            await client.SendCommandAsync(Page.BringToFront(), sessionId: attachResult.SessionId.Value);
            Framework.RuntimeLog.Debug($"[DataPolling] ✓ previously opened app window brought to front: {targetId}");
            return true;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] failed to show opened window: {ex.Message}");
            return false;
        }
    }

    /// <summary>点击启动 app 窗口后，若该浏览器已有 CDP 连接则等待页面出现并记录，供下次点击直接复用</summary>
    private async Task RecordClickedAppTargetAsync(DataDashboardItem item)
    {
        try
        {
            var key = GetConnectionKey(item);

            // 连接可能稍晚于窗口出现才可用（如浏览器刚以调试端口启动），最多等约 8 秒
            BrowserConnection? conn = null;
            for (int i = 0; i < 10 && conn?.Client == null; i++)
            {
                conn = GetConnection(key);
                if (conn?.Client == null) await Task.Delay(800);
            }
            if (conn?.Client == null) return; // 浏览器未开 CDP 时无法跟踪，保持原行为

            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(800);
                var targetId = await FindTabByUrlStrictAsync(conn.Client, item.TargetUrl);
                if (targetId != null)
                {
                    lock (_openedAppTargetsLock) { _openedAppTargets.Add((conn.Client, targetId, item.TargetUrl)); }
                    Framework.RuntimeLog.Debug($"[DataPolling] ✓ recorded clicked app window: {item.TargetUrl}");
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] failed to record app window: {ex.Message}");
        }
    }

}
