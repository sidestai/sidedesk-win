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

/// <summary>数据轮询服务 - 把分散数据源统一成数据看板卡片的定时抓取引擎；卡片只做展示，不管连接。</summary>
public partial class DataPollingService : IDisposable
{
    // #334：构造注入，替代 App 壳静态定位 静态定位
    private readonly Settings _settings;
    private readonly ProgramRegistryManager _programRegistry;

    /// <summary>数据项更新事件 (itemId, newValue)</summary>
    public event Action<string, string>? DataUpdated;

    /// <summary>连接状态变化事件 (connectionKey, newState)</summary>
    public event Action<string, ConnectionState>? ConnectionStateChanged;

    // 所有数据项（按身份去重：同一看板模板/同一变量分布在多个窗口时只轮询一次）
    private readonly List<DataDashboardItem> _items = new();
    // 数据项分组：身份 key -> 所有重复实例（含轮询代表实例）。
    // 值更新后同步给全部重复实例并按各自 Id 发事件，保证多个微屏窗口的面板同步刷新。
    private readonly Dictionary<string, List<DataDashboardItem>> _itemGroups = new();
    private readonly object _itemsLock = new();

    // 每个去重后数据源一个定时器：相同看板（同一数据源）只起一个轮询实例，不同看板各跑各的
    private readonly Dictionary<string, DispatcherTimer> _timers = new();
    // “是否允许远程调试?”确认弹窗自动允许：开启数据卡片时每 5 秒扫一次，检测到就模拟点击“允许”；
    // _lastRemoteDebugNotified 限流气泡通知（15 秒内只提一次）
    private DispatcherTimer? _remoteDebugPromptTimer;
    private DateTime _lastRemoteDebugNotified = DateTime.MinValue;
    // 正在轮询中的数据项（防重叠：上一次抓取未完成时跳过本轮，避免重复建连/重复打开页面）
    private static readonly ConcurrentDictionary<string, byte> _pollingItems = new();

    // 插件（extension）模式取数：在途拉取请求 requestId -> 等待扩展 fetchResult 应答的 TCS
    private static readonly ConcurrentDictionary<string, TaskCompletionSource<(bool ok, string value, string error)>> _extensionFetchPending = new();
    // 已推送过数据任务清单的扩展连接（同一连接重复 register——切标签页触发——不重推；断线重连是新 clientId 自然重推）
    private static readonly ConcurrentDictionary<Guid, byte> _tasksPushedClients = new();

    // CDP 连接池: key = "{browserId}_{profileId}" 或 "default"
    private readonly Dictionary<string, BrowserConnection> _connections = new();
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private int _nextAutoPort = 9300;

    // 全局建连计数器（用于诊断：每建立一条 CDP 连接就 +1，浏览器每收到一条新连接都会弹一次提示）
    private static int _totalConnections = 0;

    // 自动启动浏览器尝试记录：key = "{connectionKey}|{targetUrl}"（app 模式）或 "hiddenlaunch|{connectionKey}"（隐藏浏览器）。
    // value 存尝试次数：app 模式打开目标页每会话最多自动尝试 MaxAutoOpenAttempts 次（页面加载慢/重定向等
    // 首次等待超时的场景还有机会）；隐藏浏览器只自动尝试 1 次。预算用尽后安静显示 --，不再反复拉起浏览器；
    // 手动「立即刷新」重置该数据源预算。注意：SyncFromConfigs 不得清空该记录——新数据源的 key 本来就不在记录里、
    // 首次轮询自然允许尝试；若清空会导致每次增删改数据项后所有数据源重新拉起浏览器。
    private const byte MaxAutoOpenAttempts = 3;
    private static readonly ConcurrentDictionary<string, byte> _autoLaunchDone = new();
    // 防并发启动：已有启动流程在执行时，重叠的轮询跳过
    private static readonly ConcurrentDictionary<string, byte> _launchingItems = new();

    // 本服务拉起/打开的浏览器资源记录，关闭软件时统一清理：
    // - _launchedProcesses：自启动的浏览器进程（隐藏浏览器 / app 模式独立实例；委托给已运行浏览器而自行退出的进程自然跳过，不会误杀用户浏览器）
    // - _openedAppTargets：在浏览器中以 app 模式打开的页面 target（含网址，供点击时复用显示），退出时经 CDP 逐个关闭
    private static readonly ConcurrentBag<Process> _launchedProcesses = new();
    private static readonly List<(DefaultProtocolClient client, Target.TargetIDType targetId, string url)> _openedAppTargets = new();
    private static readonly object _openedAppTargetsLock = new();
    // 以 app 模式启动的窗口进程（含网址）：窗口属于我们启动的进程时直接用 Win32 激活显示，无需 CDP
    private static readonly List<(Process proc, string url)> _appModeWindows = new();
    private static readonly object _appModeWindowsLock = new();
    // app 模式隐藏新窗口（Win32）：--app 常委托给已运行浏览器、启动进程立即退出，拿不到进程窗口句柄；
    // 改为每次启动各自快照白名单（互不干扰），启动后短轮询把新出现的同浏览器窗口 ShowWindow(SW_HIDE)。
    // 记录被隐藏窗口（句柄 -> 窗口信息）：点击对应数据项时按网址/分组恢复显示。
    // 一个窗口可承载同一看板分组的多个数据点（多 tab），故 Urls 为列表
    private sealed class HiddenWindow
    {
        public string GroupKey = "";        // 看板分组键（有 DashboardGroupId 用之；否则 solo:<Id> 或 url:<首个URL>）
        public List<string> Urls = new();   // 窗口内全部数据点 URL（多 tab）
    }
    private static readonly Dictionary<IntPtr, HiddenWindow> _appModeHiddenHwnds = new();
    // 经 CDP 窗口控制隐藏（最小化）的 app 窗口 target：委托给已运行浏览器的窗口无法用进程句柄隐藏，
    // 改用 CDP Browser.SetWindowBounds 最小化；点击数据项显示时先恢复窗口状态
    private static readonly ConcurrentDictionary<Target.TargetIDType, byte> _cdpHiddenTargets = new();

    // 手动值层：varKey -> value（外部程序经本地 HTTP 接口 / 后端推送设置）。
    // 手动值优先于轮询/聚合结果：设置后该变量不再被轮询覆盖，直到 ClearVariableValue 解除；持久化到本地库。
    private readonly Dictionary<string, string> _manualValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _manualLock = new();
    private bool _manualLoaded;
    /// <summary>已加载的手动值所属作用域；与当前作用域不一致时（切换登录/退出）重新加载</summary>
    private string? _manualScopeLoaded;
    private const string ManualValuesStoreKey = "manual_var_values";

    /// <summary>
    /// 当前数据作用域：登录后用 /auth/userinfo 返回的 encrypt2 密文 userId（"u:{密文}"）；
    /// 未登录（含 userinfo 未返回）为未归属作用域 "local"，登录后 local 数据自动晋升归属当前用户。
    /// 本地手动值按作用域隔离，防止切换登录账号后串号。
    /// </summary>
    private string CurrentDataScope()
    {
        var settings = _settings;
        if (!string.IsNullOrEmpty(settings?.AccountUserId)) return "u:" + settings.AccountUserId;
        return "local";
    }

    /// <summary>由组合根构造（<see cref="Composition.AppBootstrap"/>）：构造即订阅后端变量变更推送，
    /// 故登记用工厂、延迟到首次取用（与原先首次经 Instance 取用时构造同语义）。
    /// （#334：构造注入 Settings + ProgramRegistryManager，替代 App 壳静态定位 静态定位）</summary>
    internal DataPollingService(Settings settings, ProgramRegistryManager programRegistry)
    {
        _settings = settings;
        _programRegistry = programRegistry;
        // 后端推送 data_variable_value_changed（外部程序经后端接口改了变量值）→ 本地立即生效
        Composition.AppContainer.Resolve<BackendWebSocketService>().MessageReceived += OnBackendMessage;
    }

    /// <summary>处理后端 WebSocket 推送的变量值变更消息</summary>
    private void OnBackendMessage(string text)
    {
        try
        {
            var obj = Newtonsoft.Json.Linq.JObject.Parse(text);
            if ((string?)obj["event"] != "data_variable_value_changed") return;
            var data = obj["data"];
            // 兼容新旧字段名：key/value（新）与 varKey/varValue（旧）
            var varKey = (string?)data?["key"] ?? (string?)data?["varKey"];
            if (string.IsNullOrWhiteSpace(varKey)) return;
            var varValue = (string?)data?["value"] ?? (string?)data?["varValue"];
            if (varValue == null) ClearVariableValue(varKey);
            else SetVariableValue(varKey, varValue);
            Framework.RuntimeLog.Debug($"[DataPolling] applied backend-pushed variable value: {varKey} = {varValue ?? "(manual value cleared)"}");
        }
        catch { /* 非 JSON 或其它消息：忽略 */ }
    }

    // ==================== 手动变量值（外部设置优先于轮询） ====================

    /// <summary>从本地库加载当前作用域的手动值（懒加载；作用域变化时清空重载，防止切换账号串号）</summary>
    private void EnsureManualLoaded(string scope)
    {
        List<(string VarKey, string VarValue, string? CorpId)>? adopted = null;
        lock (_manualLock)
        {
            if (_manualLoaded && _manualScopeLoaded == scope) return;

            // 未归属数据晋升：登录用户首次加载时，把未登录期间产生的 local 作用域数据归入本人作用域
            //（离线数据“跟人走”，同名 key 离线值更新故覆盖已有；加载完成后转发服务器）
            if (scope != "local")
            {
                try
                {
                    adopted = LocalDbService.LoadDataVariables("local");
                    foreach (var (k, v, c) in adopted)
                    {
                        if (string.IsNullOrWhiteSpace(k)) continue;
                        LocalDbService.UpsertDataVariable(scope, k, v, c);
                        LocalDbService.DeleteDataVariable("local", k);
                    }
                }
                catch (Exception ex)
                {
                    adopted = null;
                    Framework.RuntimeLog.Debug($"[DataPolling] failed to promote orphaned data: {ex.Message}");
                }
            }

            _manualLoaded = true;
            _manualScopeLoaded = scope;
            _manualValues.Clear();
            try
            {
                foreach (var (k, v, _) in LocalDbService.LoadDataVariables(scope))
                    if (!string.IsNullOrWhiteSpace(k)) _manualValues[k] = v;

                // 旧存储迁移：local_app_state 里的 JSON blob → 逐条写入新表（归入当前作用域）
                if (_manualValues.Count == 0)
                {
                    var json = LocalDbService.LoadBusinessData(ManualValuesStoreKey);
                    if (!string.IsNullOrEmpty(json))
                    {
                        var jo = Newtonsoft.Json.Linq.JObject.Parse(json);
                        foreach (var p in jo.Properties())
                        {
                            if (string.IsNullOrWhiteSpace(p.Name) || p.Value == null) continue;
                            var val = p.Value.ToString();
                            _manualValues[p.Name] = val;
                            LocalDbService.UpsertDataVariable(scope, p.Name, val, null);
                        }
                        LocalDbService.DeleteBusinessData(ManualValuesStoreKey);
                    }
                }
            }
            catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] failed to load manual variable values: {ex.Message}"); }
        }

        // 晋升的数据补传服务器（重放离线期间的写入；个人/团队作用域按随行 corpId 区分），fire-and-forget
        if (adopted != null && adopted.Count > 0)
            _ = ForwardAdoptedVariablesAsync(adopted);
    }

    /// <summary>
    /// 把晋升的未归属数据逐条转发后端（复用本地 HTTP 通道的带签转发；失败仅记日志，本地归属已完成不受影响）。
    /// </summary>
    private static async Task ForwardAdoptedVariablesAsync(List<(string VarKey, string VarValue, string? CorpId)> rows)
    {
        foreach (var (k, v, c) in rows)
        {
            if (string.IsNullOrWhiteSpace(k)) continue;
            try
            {
                var (ok, msg) = await HttpServerService.ForwardVariableToBackendAsync(k, v, c).ConfigureAwait(false);
                if (ok) Framework.RuntimeLog.Debug($"[DataPolling] promoted variable backfilled: {k}");
                else Framework.RuntimeLog.Debug($"[DataPolling] promoted variable backfill failed {k}: {msg}");
            }
            catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] promoted variable backfill error {k}: {ex.Message}"); }
        }
    }

    /// <summary>
    /// 登录成功/切换账号后调用：把未归属（local）数据晋升到当前用户作用域并补传服务器，同时把值立即应用到同名运行中变量。
    /// </summary>
    public void AdoptPendingLocalData()
    {
        var scope = CurrentDataScope();
        if (scope != "local")
        {
            // 布局与内容类数据（窗口/卡片/便签/待办/剪贴板收藏等）同步晋升：未归属 local 数据归入当前登录者
            try { LocalDbService.AdoptScope("local", scope); }
            catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] local-db scoped promotion failed: {ex.Message}"); }
        }
        EnsureManualLoaded(scope);
        if (scope == "local") return;
        // 晋升的值立即生效到同名变量（须在锁外：UpdateItemValue 内部会取 _itemsLock）
        foreach (var item in GetAllItems())
        {
            if (string.IsNullOrEmpty(item.VarKey)) continue;
            var manual = GetManualValue(item.VarKey!);
            if (manual != null) UpdateItemValue(item, manual);
        }
    }

    /// <summary>
    /// 手动设置变量值（本地 HTTP 接口 / 后端推送调用）。
    /// 手动值优先：设置后轮询与变量集聚合都不再覆盖该变量，直到 ClearVariableValue 解除。
    /// corpId（团队密文，可空）随行存入 local_data_variable；返回是否找到同名运行中变量（未找到时值仍会记录，变量出现后自动生效）。
    /// </summary>
    public bool SetVariableValue(string varKey, string value, string? corpId = null)
    {
        if (string.IsNullOrWhiteSpace(varKey)) return false;
        varKey = varKey.Trim();

        var scope = CurrentDataScope();
        EnsureManualLoaded(scope);
        lock (_manualLock) _manualValues[varKey] = value;
        try { LocalDbService.UpsertDataVariable(scope, varKey, value, string.IsNullOrWhiteSpace(corpId) ? null : corpId); }
        catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] failed to save manual variable values: {ex.Message}"); }

        var item = FindItemByVarKey(varKey);
        if (item == null) return false;
        UpdateItemValue(item, value);
        return true;
    }

    /// <summary>解除手动值：变量恢复轮询/聚合自动取值。返回是否确实存在手动值</summary>
    public bool ClearVariableValue(string varKey)
    {
        if (string.IsNullOrWhiteSpace(varKey)) return false;
        var scope = CurrentDataScope();
        EnsureManualLoaded(scope);
        bool removed;
        lock (_manualLock) removed = _manualValues.Remove(varKey.Trim());
        if (!removed) return false;
        try { LocalDbService.DeleteDataVariable(scope, varKey.Trim()); }
        catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] failed to delete manual variable values: {ex.Message}"); }
        return true;
    }

    /// <summary>获取指定变量的手动值（null = 无手动覆盖）</summary>
    public string? GetManualValue(string varKey)
    {
        if (string.IsNullOrWhiteSpace(varKey)) return null;
        EnsureManualLoaded(CurrentDataScope());
        lock (_manualLock) return _manualValues.TryGetValue(varKey.Trim(), out var v) ? v : null;
    }

    /// <summary>全部变量快照（轮询项 + 变量集虚拟项 + 仅有手动值的变量），供本地 HTTP 接口列出</summary>
    public List<(string VarKey, string Value, string Label, bool Manual)> GetVariableSnapshot()
    {
        var dict = new Dictionary<string, (string Value, string Label, bool Manual)>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in GetAllItems())
            if (!string.IsNullOrEmpty(item.VarKey))
                dict[item.VarKey!] = (item.Value ?? "--", item.Label ?? "", GetManualValue(item.VarKey!) != null);
        foreach (var item in Composition.AppContainer.Resolve<VariableSetService>().GetItems())
            if (!string.IsNullOrEmpty(item.VarKey) && !dict.ContainsKey(item.VarKey!))
                dict[item.VarKey!] = (item.Value ?? "--", item.Label ?? "", GetManualValue(item.VarKey!) != null);
        EnsureManualLoaded(CurrentDataScope());
        lock (_manualLock)
            foreach (var kv in _manualValues)
                if (!dict.ContainsKey(kv.Key)) dict[kv.Key] = (kv.Value, "", true);
        return dict.Select(kv => (kv.Key, kv.Value.Value, kv.Value.Label, kv.Value.Manual)).ToList();
    }

    /// <summary>
    /// 数据项身份标识 = 数据卡片（后端实例）：同模板+同浏览器+同网址/选择器即同一数据卡片，
    /// 同一卡片出现在多个微屏窗口时共享同一个轮询实例。
    /// 变量名（VarKey）是卡片的属性、不参与身份——避免同一卡片因一个卡片设了变量、另一个没设而被拆成两个实例。
    /// </summary>
    public static string GetItemIdentity(DataDashboardItem item)
    {
        return $"tpl|{item.TemplateId}|{item.BrowserId ?? ""}|{item.ProfileId ?? ""}|{item.TargetUrl}|{item.SelectorType ?? ""}|{item.Selector}|{item.ApiMethod ?? ""}|{item.ResponseExtract ?? ""}|{item.ApiExtractType ?? ""}".ToLowerInvariant();
    }

    /// <summary>
    /// 当前轮询名单中是否已存在同一数据源（同模板/同网址+选择器+提取，且同浏览器+Profile）。
    /// 身份含 BrowserId/ProfileId：浏览器或 Profile 不一致则身份不同、天然不算重复（允许不同会话并行取数）。
    /// 供添加入口做重复添加拦截；轮询层去重另由 SyncFromConfigs 兜底（漏加重复项也只跑一个定时器）。
    /// </summary>
    public bool IsDuplicateSource(DataDashboardItem probe)
    {
        var key = GetItemIdentity(probe);
        return GetAllItems().Any(rep => GetItemIdentity(rep) == key);
    }

    /// <summary>
    /// 从 WindowConfigs 同步数据项（面板项 + 后台项），按身份去重后重建定时器
    /// </summary>
    public void SyncFromConfigs(WindowConfigManager configs)
    {
        int totalBefore;
        lock (_itemsLock)
        {
            _items.Clear();
            _itemGroups.Clear();

            var candidates = new List<DataDashboardItem>();

            // 面板数据项（引用项仅展示、不轮询，不纳入）
            foreach (var win in configs.Windows)
            {
                foreach (var panel in win.Panels)
                {
                    if (panel.DashboardItems == null || panel.DashboardItems.Count == 0) continue;
                    candidates.AddRange(panel.DashboardItems.Where(d => string.IsNullOrEmpty(d.RefVarKey)));
                }
            }

            // 后台数据项
            candidates.AddRange(configs.BackgroundDashboardItems.Where(d => string.IsNullOrEmpty(d.RefVarKey)));

            totalBefore = candidates.Count;

            // 按身份去重：同一数据卡片只保留一个轮询实例，同时记录全部重复实例用于值/事件同步
            foreach (var d in candidates)
            {
                var key = GetItemIdentity(d);
                if (!_itemGroups.TryGetValue(key, out var group))
                {
                    group = new List<DataDashboardItem>();
                    _itemGroups[key] = group;
                    _items.Add(d);
                }
                else if (!string.IsNullOrEmpty(d.VarKey) && string.IsNullOrEmpty(group[0].VarKey))
                {
                    // 变量是卡片属性：代表实例没变量而新成员有则提升为代表，保证按变量名可查到该卡片
                    var idx = _items.IndexOf(group[0]);
                    if (idx >= 0) _items[idx] = d;
                }
                group.Add(d);
            }
        }

        // 新数据源的启动 key 不在 _autoLaunchDone 中，首次轮询自然允许自动尝试一次；
        // 已有数据源失败后保持安静，配置变更不重置该限制（避免增删改后浏览器反复弹出）。

        // 恢复手动值：配置重建后把外部设置的值重新应用到匹配变量（须在锁外：UpdateItemValue 内部会取 _itemsLock）
        EnsureManualLoaded(CurrentDataScope());
        foreach (var item in GetAllItems())
        {
            if (string.IsNullOrEmpty(item.VarKey)) continue;
            var manual = GetManualValue(item.VarKey!);
            if (manual != null) UpdateItemValue(item, manual);
        }

        // 数据项/看板删除：关闭已无对应数据项的隐藏窗口（看板分组按组存活判断；用户点击显示过的已移出记录，不受影响）
        CloseOrphanedHiddenWindows();

        RebuildTimers();
        Framework.RuntimeLog.Debug($"[DataPolling] SyncFromConfigs: {totalBefore} data items in total, {_items.Count} polling instances after dedup");
        // 任务清单可能变化：推给已连接扩展（插件模式下由扩展按清单在页面加载/刷新时取数推送）
        PushTasksToExtensions();
    }

    /// <summary>获取当前所有数据项（只读副本引用）</summary>
    public List<DataDashboardItem> GetAllItems()
    {
        lock (_itemsLock) return new List<DataDashboardItem>(_items);
    }

    /// <summary>按变量名查找实际轮询中的数据项（供引用项展示取值；找不到再查变量集虚拟项；仍无返回 null）</summary>
    public DataDashboardItem? FindItemByVarKey(string? varKey)
    {
        if (string.IsNullOrEmpty(varKey)) return null;
        lock (_itemsLock)
        {
            var found = _items.FirstOrDefault(i => string.Equals(i.VarKey, varKey, StringComparison.OrdinalIgnoreCase));
            if (found != null) return found;
        }
        return Composition.AppContainer.Resolve<VariableSetService>().FindItemByVarKey(varKey);
    }

    /// <summary>广播外部数据项（如变量集虚拟项）的值更新，供订阅方（引用展示/格式渲染/信号灯）刷新</summary>
    public void PublishUpdate(string itemId, string value) => DataUpdated?.Invoke(itemId, value);

    /// <summary>获取指定数据项的连接状态</summary>
    public ConnectionState GetItemState(DataDashboardItem item)
    {
        var key = GetConnectionKey(item);
        lock (_connections)
        {
            return _connections.TryGetValue(key, out var conn) ? conn.State : ConnectionState.Disconnected;
        }
    }

    /// <summary>获取指定数据项的连接 key</summary>
    public string GetConnectionKey(DataDashboardItem item)
    {
        if (!string.IsNullOrEmpty(item.BrowserId))
            return $"{item.BrowserId}_{item.ProfileId ?? ""}";
        return "default";
    }

    /// <summary>获取指定连接 key 的 BrowserConnection</summary>
    public BrowserConnection? GetConnection(string key)
    {
        lock (_connections)
        {
            return _connections.TryGetValue(key, out var conn) ? conn : null;
        }
    }

    /// <summary>
    /// 断开指定连接。如果是自启动的隐藏浏览器则关闭进程。
    /// </summary>
    public void DisconnectConnection(string key)
    {
        BrowserConnection? conn;
        lock (_connections)
        {
            _connections.TryGetValue(key, out conn);
            _connections.Remove(key);
        }

        if (conn == null) return;

        try { conn.Client?.Dispose(); } catch { }

        if (conn.LaunchedProcess != null)
        {
            try
            {
                if (!conn.LaunchedProcess.HasExited)
                    conn.LaunchedProcess.Kill();
            }
            catch { }
        }

        SetConnectionState(key, ConnectionState.Disconnected);
        Framework.RuntimeLog.Debug($"[DataPolling] disconnected: {key}");
    }

    /// <summary>立即刷新指定数据项（手动触发：允许再试一次自动启动浏览器）</summary>
    public async Task RefreshItemAsync(DataDashboardItem item)
    {
        await PollItemAsync(item, true);
    }

    /// <summary>立即刷新所有数据项（手动触发：允许再试一次自动启动浏览器）</summary>
    public async Task RefreshAllAsync()
    {
        var items = GetAllItems();
        foreach (var item in items)
            await PollItemAsync(item, true);
    }

    /// <summary>重建所有定时器（每个去重后的数据源一个轮询实例）</summary>
    private void RebuildTimers()
    {
        var app = Application.Current;
        if (app == null) return;

        app.Dispatcher.Invoke(() =>
        {
            // 清除旧定时器
            foreach (var timer in _timers.Values)
                timer.Stop();
            _timers.Clear();

            var items = GetAllItems();
            foreach (var item in items)
            {
                var interval = Math.Max(item.RefreshIntervalSeconds, 10);
                var capturedItem = item;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(interval) };
                timer.Tick += async (s, e) =>
                {
                    // 上一次抓取还没跑完（如等待页面加载）则跳过本轮，避免重叠执行
                    if (!_pollingItems.TryAdd(capturedItem.Id, 0)) return;
                    try
                    {
                        await PollItemAsync(capturedItem);
                    }
                    catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] scheduled poll failed {capturedItem.Label}: {ex.Message}"); }
                    finally { _pollingItems.TryRemove(capturedItem.Id, out _); }
                };
                timer.Start();
                _timers[item.Id] = timer;
            }

            // 数据卡片开启（存在数据项）时启动远程调试确认弹窗扫描；没有数据项则停掉
            if (_remoteDebugPromptTimer == null)
            {
                _remoteDebugPromptTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _remoteDebugPromptTimer.Tick += (s, e) => _ = Task.Run(ScanRemoteDebugPrompt);
            }
            if (items.Count > 0) _remoteDebugPromptTimer.Start();
            else _remoteDebugPromptTimer.Stop();
        });
    }

    /// <summary>扫描浏览器的“是否允许远程调试?”确认弹窗：找到后向其内类名为 Intermediate D3D Window 的
    /// 渲染面（父窗口即该弹窗）发送模拟点击 (350, 180) 自动确认“允许”，并在主窗口气泡通知。
    /// 点击落空时弹窗仍在，下个周期自动重试。</summary>
    private void ScanRemoteDebugPrompt()
    {
        try
        {
            IntPtr dialogHwnd = IntPtr.Zero;
            IntPtr surfaceHwnd = IntPtr.Zero;
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd)) return true;
                var title = new StringBuilder(256);
                NativeMethods.GetWindowText(hwnd, title, title.Capacity);
                var t = title.ToString();
                if (t.IndexOf("允许远程调试", StringComparison.OrdinalIgnoreCase) < 0
                    && t.IndexOf("allow remote debugging", StringComparison.OrdinalIgnoreCase) < 0)
                    return true;
                // 确认弹窗的子窗口中存在 Intermediate D3D Window（渲染面，其 parent 即本弹窗）
                NativeMethods.EnumChildWindows(hwnd, (child, __) =>
                {
                    var cls = new StringBuilder(64);
                    NativeMethods.GetClassName(child, cls, cls.Capacity);
                    if (cls.ToString() == "Intermediate D3D Window")
                    {
                        dialogHwnd = hwnd;
                        surfaceHwnd = child;
                        return false; // 找到即停
                    }
                    return true;
                }, IntPtr.Zero);
                return surfaceHwnd == IntPtr.Zero;
            }, IntPtr.Zero);

            if (surfaceHwnd == IntPtr.Zero) return;

            // 模拟点击 (350, 180)（“允许”按钮位置）：WM_LBUTTONDOWN + WM_LBUTTONUP 完成确认
            var lParam = (IntPtr)((180 << 16) | (350 & 0xFFFF));
            NativeMethods.SendMessage(surfaceHwnd, NativeMethods.WM_LBUTTONDOWN, (IntPtr)NativeMethods.MK_LBUTTON, lParam);
            NativeMethods.SendMessage(surfaceHwnd, NativeMethods.WM_LBUTTONUP, IntPtr.Zero, lParam);
            Framework.RuntimeLog.Debug($"[DataPolling] ✓ remote debugging auto-allowed (dialog hwnd=0x{dialogHwnd.ToInt64():X}, clicked 350,180)");

            // 主窗口气泡通知（15 秒内只提一次，避免弹窗未消失时反复提醒）
            var now = DateTime.Now;
            if ((now - _lastRemoteDebugNotified).TotalSeconds >= 15)
            {
                _lastRemoteDebugNotified = now;
                var text = Framework.Lang.T("window.remoteDebuggingAllowed");
                Application.Current?.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var w in Application.Current.Windows)
                    {
                        if (w is MainWindow mw && mw.IsLoaded)
                        {
                            try { mw.ShowBubbleNotification(text, 4000); } catch { }
                        }
                    }
                });
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] remote debugging dialog scan error: {ex.Message}");
        }
    }
    /// <summary>使指定连接失效</summary>
    private void InvalidateConnection(string key)
    {
        BrowserConnection? conn;
        lock (_connections)
        {
            _connections.TryGetValue(key, out conn);
            _connections.Remove(key);
        }
        if (conn == null) return;

        try { conn.Client?.Dispose(); } catch { }
        // 注意：不清除 LaunchedProcess，浏览器可能还在运行，下次可以重连
        SetConnectionState(key, ConnectionState.Disconnected);
    }

    /// <summary>设置连接状态并触发事件</summary>
    private void SetConnectionState(string key, ConnectionState state)
    {
        lock (_connections)
        {
            if (_connections.TryGetValue(key, out var conn))
                conn.State = state;
        }
        ConnectionStateChanged?.Invoke(key, state);
    }

    /// <summary>释放所有资源：关闭本服务打开的 app 模式页面、杀死自启动的浏览器进程、断开连接</summary>
    public void Dispose()
    {
        foreach (var timer in _timers.Values)
            timer.Stop();
        _timers.Clear();
        _remoteDebugPromptTimer?.Stop();

        // 关闭软件时把数据看板打开的 app 模式窗口一并关掉（只关本服务打开的页面，不动用户其他标签页）
        List<(DefaultProtocolClient client, Target.TargetIDType targetId, string url)> closeSnapshot;
        lock (_openedAppTargetsLock)
        {
            closeSnapshot = new List<(DefaultProtocolClient, Target.TargetIDType, string)>(_openedAppTargets);
            _openedAppTargets.Clear();
        }
        var closeTasks = closeSnapshot.Select(t => Task.Run(async () =>
        {
            try { await t.client.SendCommandAsync(Target.CloseTarget(t.targetId)); }
            catch { }
        })).ToArray();
        if (closeTasks.Length > 0)
        {
            try { Task.WaitAll(closeTasks, TimeSpan.FromSeconds(2)); } catch { }
        }

        // 杀死本服务拉起的浏览器进程（已委托退出的进程 HasExited=true，自然跳过）
        foreach (var p in _launchedProcesses)
        {
            try { if (!p.HasExited) p.Kill(); } catch { }
        }

        // 关闭本服务以隐藏方式打开的数据窗口（含插件模式 --new-window 拉起的；委托给已运行浏览器、
        // 启动进程已退出的窗口只能按记录的句柄关，不能杀用户浏览器进程）
        List<IntPtr> hiddenHwnds;
        lock (_appModeHiddenHwnds)
        {
            hiddenHwnds = _appModeHiddenHwnds.Keys.ToList();
            _appModeHiddenHwnds.Clear();
        }
        foreach (var hwnd in hiddenHwnds)
        {
            try
            {
                if (NativeMethods.IsWindow(hwnd))
                    NativeMethods.SendMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        lock (_connections)
        {
            foreach (var conn in _connections.Values)
            {
                try { conn.Client?.Dispose(); } catch { }
                if (conn.LaunchedProcess != null)
                {
                    try { if (!conn.LaunchedProcess.HasExited) conn.LaunchedProcess.Kill(); } catch { }
                }
            }
            _connections.Clear();
        }
    }
}
