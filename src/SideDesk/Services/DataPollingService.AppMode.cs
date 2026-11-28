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
            // 已有页面只用于复用取数，不能作为自有资源登记
            var beforeResult = await client.SendCommandAsync(Target.GetTargets());
            var beforePages = beforeResult.TargetInfos.Where(t => t.Type == "page").ToList();

            // 已存在属于该 URL 的页面（上次打开的窗口还在、或页面停在登录重定向页）→ 直接复用，
            // 不再启动新窗口（避免每次超时都多弹一个窗口）
            var matches = beforePages.Where(t => PageBelongsToUrl(t.Url, url)).ToList();
            if (matches.Count > 0)
            {
                // 已有页面可能属于用户：只复用取数，不最小化、不登记、不关闭任何匹配页面
                var existing = matches[0];
                Framework.RuntimeLog.Debug($"[DataPolling] ✓ reusing existing app-mode page: {url} -> {existing.TargetId} (actual URL: {existing.Url})");
                return existing.TargetId;
            }

            var proc = LaunchAppModeProcess(exePath, userDataDir, url, hideWindow: true);
            if (proc == null) return null;

            // app 窗口会在已运行的浏览器进程中打开，等待其页面出现在 CDP target 列表
            List<string>? lastUrls = null;
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(1000);
                var result = await client.SendCommandAsync(Target.GetTargets());
                var pages = result.TargetInfos.Where(t => t.Type == "page" && !string.IsNullOrEmpty(t.Url)).ToList();
                lastUrls = pages.Select(p => p.Url ?? "").ToList();

                // 只认启动后新增且 URL 归属匹配的 target，不按同域名兜底误抓用户页面
                var found = pages.FirstOrDefault(t => !beforePages.Any(p => p.TargetId == t.TargetId)
                    && PageBelongsToUrl(t.Url, url));
                if (found != null)
                {
                    bool accepted;
                    lock (_lifecycleLock)
                    {
                        accepted = !_disposed;
                        if (accepted) lock (_openedAppTargetsLock) { _openedAppTargets.Add((client, found.TargetId, url)); }
                    }
                    if (!accepted)
                    {
                        try { await client.SendCommandAsync(Target.CloseTarget(found.TargetId)); } catch { }
                        return null;
                    }
                    Framework.RuntimeLog.Debug($"[DataPolling] ✓ app-mode page ready: {url} -> {found.TargetId} (actual URL: {found.Url})");
                    // 稍候委托完成（启动进程退出）再判断是否需要 CDP 最小化兜底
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

    /// <summary>启动 app 模式浏览器进程（无地址栏/标签栏的独立应用窗口）。启动成功返回进程，失败返回 null。
    /// hideWindow=true 时在窗口出现后隐藏；newWindowUrls 用于登记同组全部 URL，其余页面由扩展补到同一窗口。</summary>
    private static Process? LaunchAppModeProcess(string exePath, string userDataDir, string url, bool hideWindow = false, bool hideFromTaskbar = false, IReadOnlyList<string>? newWindowUrls = null, string? groupKey = null)
    {
        try
        {
            var winUrls = newWindowUrls != null && newWindowUrls.Count > 0
                ? newWindowUrls.ToList()
                : new List<string> { url };
            var args = BuildAppModeArguments(winUrls[0], hideWindow, userDataDir);

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                // STARTF_USESHOWWINDOW + SW_HIDE：浏览器若尊重启动显示状态则首帧即隐藏（与 off-screen 双保险）
                WindowStyle = hideWindow ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
            };
            var browserName = Path.GetFileNameWithoutExtension(exePath);
            var tracker = new DataDashboardAppWindowTracker(
                () => _disposed, HideWindowFromTaskbar, CloseOwnedWindow);
            var whitelist = hideWindow ? tracker.EnumerateBrowserWindows(browserName) : null;
            Process? proc;
            lock (_lifecycleLock)
            {
                if (_disposed) return null;
                proc = Process.Start(psi);
                if (proc != null)
                {
                    _launchedBrowserProcesses.Add(proc);
                    lock (_appModeWindowsLock) { _appModeWindows.Add((proc, url, groupKey ?? "")); }
                }
            }
            if (proc != null)
            {
                _ = Task.Run(() => tracker.TrackProcessWindowAsync(proc, winUrls, groupKey ?? "", hideWindow));
                if (whitelist != null)
                    _ = Task.Run(() => tracker.TrackNewWindowAsync(browserName, winUrls, groupKey ?? "", whitelist));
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

    internal static string BuildAppModeArguments(string url, bool hideWindow, string userDataDir)
    {
        var args = $"--app=\"{url}\" --no-restore-session";
        if (hideWindow)
        {
            args += " --start-minimized --window-position=-32000,-32000";
        }
        if (!string.IsNullOrEmpty(userDataDir))
            args += $" --user-data-dir=\"{userDataDir}\"";
        return args;
    }

    /// <summary>移除窗口的任务栏按钮：加 WS_EX_TOOLWINDOW 并去掉 WS_EX_APPWINDOW。
    /// 数据卡片打开的 app 窗口统一由点击数据项管理显隐，不占用任务栏</summary>
    private static void HideWindowFromTaskbar(IntPtr hwnd)
    {
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        ex = (ex | NativeMethods.WS_EX_TOOLWINDOW) & ~NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, ex);
    }

    /// <summary>重新隐藏仍标记为后台窗口的自开窗口；用户点击显示过的窗口不再自动隐藏。</summary>
    private static void ReassertHiddenAppWindows(string groupKey, string url)
    {
        foreach (var hwnd in DataDashboardWindowRegistry.GetMatchingGroup(groupKey, u => UrlMatches(u, url), hiddenOnly: true))
        {
            if (NativeMethods.IsWindowVisible(hwnd))
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
        }
    }

    /// <summary>按浏览器、Profile 与看板分组显示自开窗口；只改显隐状态，不移除所有权记录。</summary>
    private static bool ShowAppModeHwnds(string groupKey)
    {
        bool shown = false;
        foreach (var hwnd in DataDashboardWindowRegistry.GetMatchingGroup(groupKey))
        {
            try
            {
                BringOnScreenIfOffScreen(hwnd);
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
                NativeMethods.SetForegroundWindow(hwnd);
                HideWindowFromTaskbar(hwnd);
                DataDashboardWindowRegistry.MarkShown(hwnd);
                shown = true;
            }
            catch { }
        }
        if (shown) Framework.RuntimeLog.Debug($"[DataPolling] ✓ owned app-mode window shown: {groupKey}");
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
    /// 进程还活着则窗口追踪器已用 ShowWindow(SW_HIDE) 处理，跳过</summary>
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
        var target = string.IsNullOrEmpty(item?.RefVarKey)
            ? item
            : FindItemByVarKey(item!.RefVarKey) ?? item;
        var url = target?.TargetUrl;
        if (string.IsNullOrEmpty(url)) return;
        _ = OpenOrShowAppModeAsync(target!);
    }

    /// <summary>先尝试显示已打开的 app 窗口；没有才启动新窗口，启动成功后记录 target 供下次复用。
    /// 插件模式：优先复用之前 --app 拉起的窗口（含隐藏窗口，上面第 1/2 步已覆盖）；
    /// 其次请扩展把浏览器里已打开的匹配标签页切到前台（含用户自己开的页）；
    /// 都没有才以 --app 新开可见窗口</summary>
    private async Task OpenOrShowAppModeAsync(DataDashboardItem item)
    {
        if (await TryShowOpenedAppWindowAsync(item)) return;

        var appSettings = _settings;
        var isExtensionMode = string.Equals(appSettings?.DataConnectionMode, "extension", StringComparison.OrdinalIgnoreCase);

        // 插件模式：请扩展把已打开的匹配标签页切到前台（可能是用户自己开的页，避免重复开窗）
        if (isExtensionMode && await RequestExtensionShowTabAsync(item)) return;

        var (exePath, userDataDir, _) = ResolveBrowserConfig(item, _settings);

        // 未指定 Profile 时，自动检测浏览器默认 User Data 目录以复用登录态
        if (string.IsNullOrEmpty(userDataDir) && !string.IsNullOrEmpty(exePath))
            userDataDir = DetectDefaultUserDataDir(exePath);

        List<Target.TargetIDType>? beforeTargetIds = null;
        if (!isExtensionMode)
        {
            var conn = GetConnection(GetConnectionKey(item));
            if (conn?.Client != null)
            {
                try
                {
                    var targets = await conn.Client.SendCommandAsync(Target.GetTargets());
                    beforeTargetIds = targets.TargetInfos.Where(t => t.Type == "page").Select(t => t.TargetId).ToList();
                }
                catch { }
            }
        }

        // 插件模式用带归属标记的 --app；扩展只按标记认领，避免误关用户窗口
        List<string>? markedUrls = null;
        var groupKey = GetDashboardWindowKey(item);
        if (isExtensionMode)
        {
            markedUrls = await PrepareExtensionWindowAsync(groupKey, new List<string> { item.TargetUrl });
            if (markedUrls == null) return;
        }

        // 自动取数与手动查看统一用 --app，避免普通窗口被其他程序追加标签页
        if (!string.IsNullOrEmpty(exePath) && LaunchAppModeProcess(exePath, userDataDir, item.TargetUrl, hideFromTaskbar: true,
                newWindowUrls: markedUrls, groupKey: groupKey) != null)
        {
            // CDP target 记录仅对 CDP 模式有意义（插件模式下等不到 CDP 连接，白白耗时 8 秒）
            if (!isExtensionMode) await RecordClickedAppTargetAsync(item, beforeTargetIds);
            return;
        }

        // 回退：找不到浏览器或启动失败 → 系统默认方式打开
        try { Process.Start(new ProcessStartInfo(item.TargetUrl) { UseShellExecute = true }); } catch { }
    }

    /// <summary>待应答的 showTab 请求（requestId → 扩展是否成功把标签页切到前台）</summary>
    private static readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _showTabPending = new();

    /// <summary>插件模式：请扩展把匹配 URL 的已打开标签页切到前台（showTab/showTabResult，3 秒超时），
    /// 成功返回 true。用于点击数据项时直接展示取数页面（含登录态/报错现场），方便排查数据问题</summary>
    private async Task<bool> RequestExtensionShowTabAsync(DataDashboardItem item)
    {
        var ws = Composition.AppContainer.Resolve<WebSocketServerService>();
        if (!ws.IsRunning || ws.ClientCount == 0 || string.IsNullOrEmpty(item.TargetUrl)) return false;
        var url = item.TargetUrl;

        var requestId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _showTabPending[requestId] = tcs;
        try
        {
            await ws.BroadcastAsync(Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                type = "showTab",
                requestId,
                url,
                groupKey = GetDashboardWindowKey(item),
                urls = CollectGroupUrls(item, GetDashboardGroupKey(item))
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
        var groupKey = GetDashboardWindowKey(item);
        List<(Process proc, string url, string groupKey)> procSnapshot;
        lock (_appModeWindowsLock) { procSnapshot = new List<(Process, string, string)>(_appModeWindows); }
        foreach (var (proc, procUrl, procGroupKey) in procSnapshot)
        {
            if (procGroupKey != groupKey || !UrlMatches(procUrl, url)) continue;
            bool exited;
            try { exited = proc.HasExited; } catch { exited = true; }
            if (exited)
            {
                lock (_appModeWindowsLock) { _appModeWindows.Remove((proc, procUrl, procGroupKey)); }
                continue;
            }
            try
            {
                proc.WaitForInputIdle(500);
                var hwnd = proc.MainWindowHandle;
                if (hwnd != IntPtr.Zero)
                {
                    // 恢复最小化或被隐藏的窗口（数据卡片后台窗口默认以 SW_HIDE 隐藏）；
                    // 所有权独立登记，显示后仍供下次复用和退出清理
                    NativeMethods.ShowWindow(hwnd, NativeMethods.IsIconic(hwnd) ? NativeMethods.SW_RESTORE : NativeMethods.SW_SHOW);
                    NativeMethods.SetForegroundWindow(hwnd);
                    HideWindowFromTaskbar(hwnd);
                    DataDashboardWindowRegistry.Register(hwnd, groupKey, CollectGroupUrls(item, GetDashboardGroupKey(item)), isHidden: false, proc.Id);
                    DataDashboardWindowRegistry.MarkShown(hwnd);
                    Framework.RuntimeLog.Debug($"[DataPolling] ✓ previously opened app window activated and shown: {url}");
                    return true;
                }
            }
            catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] failed to activate app window: {ex.Message}"); }
        }

        // 2. 委托给已运行浏览器或尚未被进程路径登记的自开窗口 → 按句柄恢复显示
        if (ShowAppModeHwnds(groupKey)) return true;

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
    private async Task RecordClickedAppTargetAsync(DataDashboardItem item, List<Target.TargetIDType>? beforeTargetIds)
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
            if (conn?.Client == null || beforeTargetIds == null) return; // 无启动前快照时不能证明 target 归属

            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(800);
                var result = await conn.Client.SendCommandAsync(Target.GetTargets());
                var target = result.TargetInfos.FirstOrDefault(t => t.Type == "page"
                    && (beforeTargetIds == null || !beforeTargetIds.Contains(t.TargetId))
                    && PageBelongsToUrl(t.Url, item.TargetUrl));
                if (target != null)
                {
                    lock (_openedAppTargetsLock) { _openedAppTargets.Add((conn.Client, target.TargetId, item.TargetUrl)); }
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
