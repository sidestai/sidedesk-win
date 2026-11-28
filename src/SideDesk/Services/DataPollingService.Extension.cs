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

/// <summary>数据轮询：扩展模式轮询、分组 URL 与任务推送（#333 从主文件拆出）。</summary>
public partial class DataPollingService
{
    /// <summary>
    /// 轮询单个数据项：获取连接 → 查找 Tab → 执行 JS → 更新值。
    /// forceLaunch=true（手动刷新）时允许再试一次自动启动浏览器；定时轮询默认 false，失败后不再重复启动。
    /// </summary>
    private async Task PollItemAsync(DataDashboardItem item, bool forceLaunch = false)
    {
        // 手动值覆盖：外部已设置值时跳过轮询（含 API 模式），保持手动值直到解除
        if (!string.IsNullOrEmpty(item.VarKey) && GetManualValue(item.VarKey!) != null)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ↷ \"{item.Label}\" has manual value, skipping poll");
            return;
        }

        // API 请求模式：HTTP 直连取数，无需浏览器
        if (!string.IsNullOrEmpty(item.ApiMethod))
        {
            await PollApiAsync(item);
            return;
        }

        // 插件模式：不走 CDP；向已连接扩展下发取数请求（扩展按 URL 匹配已打开的标签页执行选择器后经 WS 回传）。
        // 扩展未连接/页面未打开时保留当前值——页面加载或刷新完成时扩展会按任务清单主动推送，属正常状态而非失败
        var appSettings = _settings;
        if (string.Equals(appSettings.DataConnectionMode, "extension", StringComparison.OrdinalIgnoreCase))
        {
            await PollViaExtensionAsync(item, appSettings, forceLaunch);
            return;
        }
        var key = GetConnectionKey(item);

        Framework.RuntimeLog.Debug($"[DataPolling] === polling \"{item.Label}\" === key={key}, url={item.TargetUrl}");

        try
        {
            // 1. 获取或建立 CDP 连接
            var conn = await GetOrCreateConnectionAsync(item, _settings, forceLaunch);
            if (conn?.Client == null)
            {
                Framework.RuntimeLog.Debug($"[DataPolling] ✗ cannot establish connection: {key}");
                UpdateItemValue(item, "--");
                return;
            }

            // 2. 查找匹配 URL 的 Tab（优先复用本服务记录过的 app 窗口，
            //    覆盖页面重定向改写了 URL 导致 URL 匹配失败的场景）
            var targetId = await FindRecordedAppTargetAsync(conn.Client, item.TargetUrl);
            if (targetId == null)
                targetId = await FindTabByUrlAsync(conn.Client, item.TargetUrl);

            // 3. 找不到 Tab → 尝试自动打开（每会话最多自动尝试 MaxAutoOpenAttempts 次，预算用尽后不再拉起）
            if (targetId == null)
            {
                var launchKey = $"{key}|{item.TargetUrl}";

                if (appSettings.EnableAutoLaunchHiddenBrowser && conn.IsSelfLaunched)
                {
                    // 自启动的浏览器：导航已有 Tab 到目标 URL（不新开浏览器）
                    targetId = await NavigateToUrlAsync(conn.Client, item.TargetUrl);
                }
                else if (appSettings.EnableAutoLaunchHiddenBrowser && !conn.IsSelfLaunched)
                {
                    // 用户浏览器：目标页未打开时需自动打开才能拉到数据；
                    // 按尝试次数预算限制（首次等待超时但页面随后加载完成的场景仍有重试机会，SyncFromConfigs 不重置），
                    // 预算用尽后安静显示 --，不再反复弹窗；手动「立即刷新」/点击卡片重置预算、不受限。
                    var attempts = _autoLaunchDone.TryGetValue(launchKey, out var tried) ? tried : (byte)0;
                    var allowOpen = forceLaunch || attempts < MaxAutoOpenAttempts;
                    if (!allowOpen)
                    {
                        Framework.RuntimeLog.Debug($"[DataPolling] ↷ target page {item.TargetUrl} auto-opened {MaxAutoOpenAttempts} times with no data, no more auto-opens (right-click 'Refresh Data Now' to retry)");
                        UpdateItemValue(item, "--");
                        return;
                    }
                    // 记录一次尝试（手动刷新时重置计数重新起算）
                    _autoLaunchDone[launchKey] = forceLaunch ? (byte)1 : (byte)(attempts + 1);

                    // 同一数据项并发轮询时只允许一个启动流程在执行
                    if (_launchingItems.TryAdd(launchKey, 0))
                    {
                        try
                        {
                            var (exePath, userDataDir, _) = ResolveBrowserConfig(item, appSettings);
                            if (!string.IsNullOrEmpty(exePath))
                                targetId = await LaunchAppModeAsync(conn.Client, exePath, userDataDir, item.TargetUrl);
                        }
                        finally
                        {
                            _launchingItems.TryRemove(launchKey, out _);
                        }
                    }
                    else
                    {
                        Framework.RuntimeLog.Debug($"[DataPolling] ↷ target page {item.TargetUrl} already has a launch in progress, skipping");
                        UpdateItemValue(item, "--");
                        return;
                    }
                }
            }

            if (targetId == null)
            {
                Framework.RuntimeLog.Debug($"[DataPolling] ✗ no matching tab found: {item.TargetUrl}");
                UpdateItemValue(item, "--");
                return;
            }

            // 4. Attach + Evaluate（后台 app 窗口可能被浏览器重新显示，取数前先再隐藏一次）
            ReassertHiddenAppWindows(GetDashboardWindowKey(item), item.TargetUrl);
            var value = await EvaluateOnTargetAsync(conn.Client, targetId, item.SelectorType, item.Selector);
            if (value != "--") value = Models.DataDashboardItem.ApplyValueExtract(value, item.ExtractRegex, item.ExtractFormat);
            UpdateItemValue(item, value);
            Framework.RuntimeLog.Debug($"[DataPolling] ✓ \"{item.Label}\" = \"{value}\"");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ poll error \"{item.Label}\": {ex.GetType().Name}: {ex.Message}");
            // 连接可能已断开，清除以便下次重连
            InvalidateConnection(key);
            UpdateItemValue(item, "--");
        }
    }

    // ==================== 插件（extension）模式：经 WS(19191) 由浏览器扩展代取 ====================

    /// <summary>
    /// 插件模式取数：广播 fetch 并汇总各扩展应答（20 秒超时）；任一扩展确认页面存在即停止等待，
    /// 只有全部应答都表示未打开时才自动开窗，避免无关扩展抢先返回 tab_not_open 造成重复窗口。
    /// 扩展侧：页面已打开 → 直接刷新该页（回 error=reloading，值在加载完成后经主动推送到达）；
    /// 页面未打开 → 回 error=tab_not_open，由本方法拉起目标浏览器独立隐藏 app 窗口（--app + profile）。
    /// 扩展未连接、失败或超时都保留当前值不清零——页面打开/刷新完成时扩展会按任务清单主动推送。
    /// </summary>
    private async Task PollViaExtensionAsync(DataDashboardItem item, Settings? appSettings, bool forceLaunch)
    {
        var ws = Composition.AppContainer.Resolve<WebSocketServerService>();
        if (!ws.IsRunning || ws.ClientCount == 0)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ↷ \"{item.Label}\" extension fetch skipped: no extension connected");
            return;
        }
        if (string.IsNullOrEmpty(item.TargetUrl) || string.IsNullOrEmpty(item.Selector))
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ↷ \"{item.Label}\" extension fetch skipped: no url/selector");
            return;
        }

        if (_disposed) return;
        var requestId = Guid.NewGuid().ToString("N");
        var recipients = ws.ConnectedClientIds;
        var request = new ExtensionFetchRequest(recipients);
        _extensionFetchPending[requestId] = request;
        try
        {
            var msg = Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                type = "fetch",
                requestId,
                varKey = item.VarKey ?? "",
                label = item.Label ?? "",
                url = item.TargetUrl,
                selector = item.Selector,
                selectorType = string.IsNullOrEmpty(item.SelectorType) ? "css" : item.SelectorType,
                groupKey = GetDashboardWindowKey(item),
                urls = CollectGroupUrls(item, GetDashboardGroupKey(item)),
            });
            await ws.BroadcastAsync(recipients, msg);
            Framework.RuntimeLog.Debug($"[DataPolling] === extension fetch \"{item.Label}\" === requestId={requestId}, url={item.TargetUrl}, clients={request.ExpectedClientCount}");

            var done = await Task.WhenAny(request.Completion.Task, Task.Delay(TimeSpan.FromSeconds(20)));
            if (done != request.Completion.Task)
            {
                Framework.RuntimeLog.Debug($"[DataPolling] ✗ extension fetch timeout \"{item.Label}\" (requestId={requestId})");
                UpdateItemError(item, "timeout");
                return;
            }

            var (ok, value, error) = await request.Completion.Task;
            if (!ok)
            {
                if (error == "reloading")
                {
                    // 扩展正在刷新已打开的页面：值将在加载完成后经主动推送（无 requestId，按 varKey）到达
                    Framework.RuntimeLog.Debug($"[DataPolling] ↷ \"{item.Label}\" page is being refreshed by extension; value will arrive via push");
                }
                else
                {
                    Framework.RuntimeLog.Debug($"[DataPolling] ↷ extension fetch failed \"{item.Label}\": {error}");
                    // 目标页未打开：拉起目标浏览器独立隐藏 app 窗口（--app + profile），
                    // 加载完成后扩展按任务清单主动推送值；其余错误保留旧值并显示手动处理入口
                    if (request.AllTabNotOpen)
                        await TryAutoOpenForExtension(item, appSettings, forceLaunch);
                    else
                        UpdateItemError(item, string.IsNullOrEmpty(error) ? "fetch_failed" : error);
                }
                return;
            }
            ApplyExtensionValue(item, value);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ extension fetch error \"{item.Label}\": {ex.Message}");
            UpdateItemError(item, "fetch_failed");
        }
        finally
        {
            _extensionFetchPending.TryRemove(requestId, out _);
        }
    }

    /// <summary>
    /// 插件模式目标页未打开时拉起浏览器：按「看板分组」开一个 --app 独立应用窗口（带数据项配置的 profile user-data-dir，
    /// 委托给已运行实例时扩展即在其中，页面加载完成后按任务清单推送值）；首个页面由命令行打开，其余同组页面由扩展补到同一窗口。
    /// 新窗口经白名单快照 SW_HIDE 隐藏并记录句柄（点击数据项可恢复显示，程序退出/看板整组删除时统一关闭）。
    /// 尝试次数预算与 CDP 路径一致：每分组最多 MaxAutoOpenAttempts 次，手动「立即刷新」重置。
    /// </summary>
    private async Task TryAutoOpenForExtension(DataDashboardItem item, Settings? appSettings, bool forceLaunch)
    {
        if (_disposed || appSettings == null || string.IsNullOrEmpty(item.TargetUrl)) return;

        // 浏览器 + Profile + 看板分组共同确定复用边界，避免不同账号窗口互相顶替
        var groupKey = GetDashboardWindowKey(item);
        var dashboardGroupKey = GetDashboardGroupKey(item);
        var launchKey = $"extension|{groupKey}";
        var attempts = _autoLaunchDone.TryGetValue(launchKey, out var tried) ? tried : (byte)0;
        if (!forceLaunch && attempts >= MaxAutoOpenAttempts)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ↷ dashboard group {groupKey} auto-opened {MaxAutoOpenAttempts} times with no data (extension mode), no more auto-opens (right-click 'Refresh Data Now' to retry)");
            UpdateItemError(item, "page_not_open");
            return;
        }
        _autoLaunchDone[launchKey] = forceLaunch ? (byte)1 : (byte)(attempts + 1);

        // 之前拉起的后台窗口若被浏览器重新显示，先压回隐藏；用户主动显示过的窗口不受影响
        ReassertHiddenAppWindows(groupKey, item.TargetUrl);

        // 已有同组自持进程窗口（隐藏或已显示）→ 直接复用；无效句柄会在查找时清理
        if (DataDashboardWindowRegistry.FindReusable(groupKey) != null)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ↷ owned window for dashboard group {groupKey} still alive, skip relaunch (extension mode)");
            UpdateItemError(item, "page_not_open");
            return;
        }

        if (!_launchingItems.TryAdd(launchKey, 0)) return; // 已有启动流程在执行
        try
        {
            var (exePath, userDataDir, _) = ResolveBrowserConfig(item, appSettings);
            if (string.IsNullOrEmpty(exePath))
            {
                Framework.RuntimeLog.Debug($"[DataPolling] ✗ extension auto-open skipped: browser exe not resolved for \"{item.Label}\"");
                UpdateItemError(item, "browser_not_resolved");
                return;
            }
            // 收集本看板分组当前全部数据点 URL（去重保序，触发项置首），一次开齐为同一窗口的多 tab
            var groupUrls = CollectGroupUrls(item, dashboardGroupKey);
            var markedUrls = await PrepareExtensionWindowAsync(groupKey, groupUrls);
            if (markedUrls == null)
            {
                UpdateItemError(item, "prepare_failed");
                return;
            }
            if (LaunchAppModeProcess(exePath, userDataDir, item.TargetUrl!, hideWindow: true,
                    newWindowUrls: markedUrls, groupKey: groupKey) != null)
                Framework.RuntimeLog.Debug($"[DataPolling] ✓ extension mode: dashboard group launched in hidden app window ({groupUrls.Count} url(s)): {string.Join(", ", groupUrls)}");
            else
                UpdateItemError(item, "launch_failed");
        }
        finally
        {
            _launchingItems.TryRemove(launchKey, out _);
        }
    }

    /// <summary>数据项的看板分组键：有 DashboardGroupId 用之（同批多数据点共享）；否则按项独立（solo:Id）</summary>
    private static string GetDashboardGroupKey(DataDashboardItem item)
        => !string.IsNullOrEmpty(item.DashboardGroupId) ? item.DashboardGroupId! : ("solo:" + item.Id);

    private static string GetDashboardWindowKey(DataDashboardItem item)
        => $"{item.BrowserId}|{item.ProfileId}|{GetDashboardGroupKey(item)}";

    private static async Task<List<string>?> PrepareExtensionWindowAsync(string groupKey, List<string> urls)
    {
        var ws = Composition.AppContainer.Resolve<WebSocketServerService>();
        if (!ws.IsRunning || ws.ClientCount == 0 || _disposed) return null;
        var token = Guid.NewGuid().ToString("N");
        await ws.BroadcastAsync(Newtonsoft.Json.JsonConvert.SerializeObject(new
        {
            type = "prepareDashboardWindow",
            token,
            groupKey,
            urls,
        }));
        var marked = new List<string>();
        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            var builder = new UriBuilder(uri);
            var fragment = builder.Fragment.TrimStart('#');
            builder.Fragment = string.IsNullOrEmpty(fragment)
                ? $"sidedesk-window={token}"
                : $"{fragment}&sidedesk-window={token}";
            marked.Add(builder.Uri.ToString());
        }
        return marked;
    }

    private static async Task CloseExtensionWindowsAsync(IEnumerable<string>? groupKeys = null)
    {
        var ws = Composition.AppContainer.Resolve<WebSocketServerService>();
        if (!ws.IsRunning || ws.ClientCount == 0) return;
        var recipients = ws.ConnectedClientIds;
        if (recipients.Count == 0) return;
        var requestId = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = (completion, new HashSet<Guid>(recipients), new ConcurrentDictionary<Guid, byte>());
        _dashboardClosePending[requestId] = pending;
        try
        {
            await ws.BroadcastAsync(recipients, Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                type = "closeDashboardWindows",
                requestId,
                groupKeys = groupKeys?.ToArray() ?? Array.Empty<string>(),
            }));
            await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromMilliseconds(750)));
        }
        finally
        {
            _dashboardClosePending.TryRemove(requestId, out _);
        }
    }

    public static void HandleExtensionWindowsClosed(Guid clientId, string? requestId)
    {
        if (string.IsNullOrEmpty(requestId)
            || !_dashboardClosePending.TryGetValue(requestId, out var pending)) return;
        if (!pending.ExpectedClients.Contains(clientId)) return;
        if (pending.Responded.TryAdd(clientId, 0) && pending.Responded.Count >= pending.ExpectedClients.Count)
            pending.Completion.TrySetResult(true);
    }

    /// <summary>收集同一看板分组下当前全部数据点的目标 URL（去重保序；触发项置首，跳过 API 型项）</summary>
    private List<string> CollectGroupUrls(DataDashboardItem item, string groupKey)
    {
        var urls = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? u)
        {
            if (string.IsNullOrEmpty(u) || !seen.Add(u!)) return;
            urls.Add(u!);
        }
        Add(item.TargetUrl); // 触发项优先，保证第一个 tab 是它
        foreach (var other in GetAllItems())
        {
            if (!string.IsNullOrEmpty(other.ApiMethod)) continue; // API 型不经浏览器
            if (GetDashboardGroupKey(other) != groupKey) continue;
            if (!string.Equals(other.BrowserId, item.BrowserId, StringComparison.Ordinal)
                || !string.Equals(other.ProfileId, item.ProfileId, StringComparison.Ordinal)) continue;
            Add(other.TargetUrl);
        }
        return urls;
    }

    /// <summary>关闭已无对应数据项的自开窗口（数据项/看板删除时清理）：
    /// 看板分组窗口按「组是否仍有存活项」判断（组内部分删除时保留窗口，仅整组删除才关）；
    /// solo/CDP 窗口（GroupKey=url:..）按 URL 是否仍被引用判断。用户点击显示过的已移出记录，不受影响。</summary>
    private void CloseOrphanedAppModeWindows()
    {
        var liveGroupKeys = new HashSet<string>(GetAllItems().Select(GetDashboardWindowKey), StringComparer.Ordinal);
        var liveUrls = new HashSet<string>(
            GetAllItems().Where(i => !string.IsNullOrEmpty(i.TargetUrl)).Select(i => i.TargetUrl!),
            StringComparer.OrdinalIgnoreCase);

        DataDashboardWindowRegistry.CloseOrphaned(liveGroupKeys, liveUrls, hwnd =>
        {
            CloseOwnedWindow(hwnd);
            Framework.RuntimeLog.Debug($"[DataPolling] 🧹 owned data window closed (item/dashboard removed): hwnd=0x{hwnd.ToInt64():X}");
        });
    }

    /// <summary>应用扩展取回的值（提取规则与 CDP 路径一致），并同步全部重复实例</summary>
    private void ApplyExtensionValue(DataDashboardItem item, string rawValue)
    {
        var value = string.IsNullOrWhiteSpace(rawValue) ? "--" : rawValue.Trim();
        if (value != "--") value = Models.DataDashboardItem.ApplyValueExtract(value, item.ExtractRegex, item.ExtractFormat);
        UpdateItemValue(item, value);
        Framework.RuntimeLog.Debug($"[DataPolling] ✓ (extension) \"{item.Label}\" = \"{value}\"");
    }

    /// <summary>
    /// 处理扩展经 WS 回传的 fetchResult（App.BackendWs 调用）：
    /// requestId 命中在途拉取请求则按客户端汇总应答（由 PollViaExtensionAsync 应用值）；
    /// 无 requestId 视为扩展主动推送（页面加载/刷新完成触发），按 varKey 定位数据项直接落值。
    /// </summary>
    public void HandleExtensionFetchResult(Guid clientId, string? requestId, string? varKey, bool success, string? value, string? error)
    {
        if (!string.IsNullOrEmpty(requestId))
        {
            if (_extensionFetchPending.TryGetValue(requestId, out var request))
            {
                request.Record(clientId, success, value ?? "", error ?? "");
                if (request.Completion.Task.IsCompletedSuccessfully)
                    _extensionFetchPending.TryRemove(requestId, out _);
            }
            return; // 已消费/超时的拉取应答：不再按 varKey 重复落值
        }
        if (string.IsNullOrEmpty(varKey)) return;
        var item = FindItemByVarKey(varKey);
        if (item == null)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] extension push ignored: no item for varKey={varKey}");
            return;
        }
        if (success)
            ApplyExtensionValue(item, value ?? "");
        else
            UpdateItemError(item, string.IsNullOrEmpty(error) ? "fetch_failed" : error);
    }

    /// <summary>
    /// 把当前需要扩展代取的数据任务清单推给所有已连接扩展（syncTasks）。
    /// 扩展收到后：缓存清单；对已打开的匹配标签页立即补推一次；此后页面加载/刷新完成时按清单取数推送。
    /// 调用时机：配置同步（SyncFromConfigs）、扩展首次 register、扩展主动 getTasks、切换到插件模式。
    /// </summary>
    public void PushTasksToExtensions()
    {
        try
        {
            var ws = Composition.AppContainer.Resolve<WebSocketServerService>();
            if (!ws.IsRunning || ws.ClientCount == 0) return;
            var tasks = GetAllItems()
                .Where(i => string.IsNullOrEmpty(i.ApiMethod) && !string.IsNullOrEmpty(i.TargetUrl) && !string.IsNullOrEmpty(i.Selector))
                .Select(i => new
                {
                    varKey = i.VarKey ?? "",
                    label = i.Label ?? "",
                    targetUrl = i.TargetUrl ?? "",
                    selector = i.Selector ?? "",
                    selectorType = string.IsNullOrEmpty(i.SelectorType) ? "css" : i.SelectorType,
                    refreshIntervalSeconds = i.RefreshIntervalSeconds,
                    groupKey = GetDashboardWindowKey(i),
                })
                .ToList();
            var liveGroupKeys = GetAllItems().Select(GetDashboardWindowKey).Distinct(StringComparer.Ordinal).ToArray();
            _ = ws.BroadcastAsync(Newtonsoft.Json.JsonConvert.SerializeObject(new { type = "syncTasks", tasks, liveGroupKeys }));
            Framework.RuntimeLog.Debug($"[DataPolling] syncTasks pushed to extensions: {tasks.Count} task(s)");
        }
        catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] syncTasks push failed: {ex.Message}"); }
    }

    /// <summary>扩展 register 到达（App.BackendWs 调用）：新连接推一次任务清单；同一连接的重复 register（切标签页触发）不重推</summary>
    public void OnExtensionRegistered(Guid clientId)
    {
        if (!_tasksPushedClients.TryAdd(clientId, 0)) return;
        PushTasksToExtensions();
    }

}
