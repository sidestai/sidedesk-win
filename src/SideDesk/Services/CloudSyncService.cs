using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using SideDesk.Models;
using NJson = Newtonsoft.Json;


namespace SideDesk.Services
{
    /// <summary>云同步状态</summary>
    public enum CloudSyncState
    {
        Idle,
        Syncing,
        Success,
        Failed,
        NotLoggedIn
    }

    /// <summary>
    /// 云同步服务（事件驱动模型）：
    /// - 启动时对账：推送本地未同步结构 → 拉取服务端全量结构补齐本地 → 拉取行级数据；
    /// - 运行中：本地编辑通过行级推送接口即时更新服务端，远端变更通过 WebSocket 通知后拉取；
    /// - 退出/手动同步时做一次全量上传兑底（改名、移动等低频结构变更）。
    /// 上传成功后解析服务器返回的 localId -> serverId 映射并保存到本地（<see cref="Settings.CloudIdMap"/>）。
    /// </summary>
    public sealed partial class CloudSyncService
    {

        /// <summary>上次因「模块不存在」触发愈合同步的时间（UTC），用于节流</summary>
        private DateTime _lastHealSyncUtc = DateTime.MinValue;

        // 接口基址统一收口在 Constants.URLs.ServerBaseUrl，发布时只需改那一处
        private const string SyncEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/sync";
        // 删除接口：软删除 bar/item（JSON Body 传 type + serverId）
        private const string DeleteEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/sync/delete";
        // 新增单个窗口接口：只提交新建的 bar（含 items），不触碰其他窗口
        private const string CreateBarEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/sync/bar";
        // 用户设置同步接口
        private const string SettingSyncEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/setting/sync";
        private const string SettingListEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/setting/list";
        // 模块归属实时变更接口
        private const string ItemOwnerEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/sync/item-owner";
        // 团队组件库接口
        private const string TeamLibraryEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/item/team-library";
        // 行级数据同步接口
        private const string RowPushEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/item-row/push";
        private const string RowPullEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/item-row/pull";
        // 资源排序接口
        private const string ResourcePosEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/resource-pos/save";
        // 轻量创建单个模块接口
        private const string CreateItemEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/sync/item";
        // 全量结构拉取接口（启动对账）
        private const string StructurePullEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/sync/pull";
        // 我仍有效的分享导入记录接口（启动对账清理失效共享组件用）
        private const string ShareImportsEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/share/imports/mine";
        // reference 分享实时刷新：单模块元数据（share_item_meta_updated 通知后拉取）
        private const string SharedItemEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/sync/shared-item";
        // reference 分享实时刷新：源窗口下所有模块（share_source_bar_updated 通知后拉取）
        private const string SharedBarItemsEndpoint = Constants.URLs.ServerBaseUrl + "/api/sidebar/sync/shared-bar-items";

        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
        private bool _syncing;

        /// <summary>对账并发锁（防止启动对账与 WS 触发的对账同时执行）</summary>
        private bool _reconciling;

        /// <summary>行级同步快照：记录每个模块上次同步时的列表数据 JSON（用于差异对比）。key=PanelItem.Id</summary>
        private readonly Dictionary<string, string> _rowSnapshots = new();

        /// <summary>行推送并发锁（防止防抖推送和定时同步同时执行）</summary>
        private bool _pushingRows;

        /// <summary>即时行推送防抖定时器（2秒内的多次编辑合并为一次推送）</summary>
        private DispatcherTimer? _rowPushDebounceTimer;

        /// <summary>同步状态变化通知（状态, 说明文本），供 UI 显示</summary>
        public event Action<CloudSyncState, string>? StatusChanged;

        /// <summary>由组合根构造（<see cref="Composition.AppBootstrap"/>）。</summary>

        internal CloudSyncService() { }

        /// <summary>开启云同步：执行一次启动对账（不再定时全量上传）。</summary>
        public void Start()
        {
            _ = ReconcileAsync(pushLocal: true);
        }

        /// <summary>停止云同步（已无定时任务，保留空实现兼容既有调用方）。</summary>
        public void Stop() { }

        /// <summary>
        /// 内存窗口配置与当前账号作用域是否已脱节（登录态已变更、但窗口尚未按新作用域重载）。
        /// 脱节时内存结构属于旧作用域 —— 典型是“登出重启后重新登录”：作用域已瞬间翻回 u:{密文}，
        /// 而内存里只剩启动时 EnsureAtLeastOneBar 兜底建出的一个空窗口。此时上传结构会让服务端 bar 级
        /// 对账把该账号全部窗口与模块软删（连带分享失效），推送行数据也会把旧作用域内容写到新账号名下，
        /// 因此推送阶段必须整体跳过（拉取同样无意义：合并进脱节内存后无法安全落盘）。
        /// </summary>
        private static bool IsManagerScopeStale(WindowConfigManager mgr)
        {
            var loaded = mgr.LoadedScope;
            return !string.IsNullOrEmpty(loaded) && loaded != LocalDbService.CurrentScope();
        }

        /// <summary>
        /// 结构上传是否必须拒绝。两种致命情形：
        /// 1) 内存作用域与当前作用域脱节（登录态已变更、窗口尚未重载）；
        /// 2) 已持有 Token（服务端按登录者归属数据）但内存数据仍属未归属的 local 作用域。
        ///    这是「登出重启后重新登录」的必经态：ApplyLoginSuccessCore 先存 Token 并立即启动对账，
        ///    而 AccountUserId 要等 /auth/userinfo 回来才写入，因此两边作用域都是 local、情形 1 的戳比对会放行。
        ///    此时上报的只有 local 作用域的兜底空窗口，服务端 bar 级对账会把该用户全部窗口与模块软删。
        /// 正确顺序是：先 AdoptScope 把 local 数据晋升到 u:{密文} 并重载窗口，再上报。
        /// </summary>
        private static bool MustRejectStructureUpload(WindowConfigManager mgr, Settings settings)
        {
            if (IsManagerScopeStale(mgr)) return true;
            return !string.IsNullOrEmpty(settings.AccountToken)
                && string.Equals(mgr.LoadedScope, "local", StringComparison.Ordinal);
        }

        /// <summary>
        /// 启动对账 / 结构刷新：
        /// 1) pushLocal=true 时先上传本地未同步的窗口/模块（离线变更）并回写 serverId；
        /// 2) 推送本地行级离线变更后，拉取服务端全量结构补齐本地缺失的窗口/模块；
        /// 3) 拉取行级数据与团队模块数据。
        /// 启动时与收到 structure_changed WS 通知（通知侧传 pushLocal=false）时调用。
        /// </summary>
        public async Task<bool> ReconcileAsync(bool pushLocal)
        {
            if (_reconciling) return false;

            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (string.IsNullOrEmpty(settings.AccountToken))
            {
                StatusChanged?.Invoke(CloudSyncState.NotLoggedIn, Framework.Lang.T("cloudDrive.cannotSyncNotLogged"));
                return false;
            }

            // 内存结构不属于当前账号作用域（或仍为未归属的 local）：上传即等于让服务端清空该账号全部窗口 —— 整次对账作废
            if (MustRejectStructureUpload(app.WindowConfigs, settings))
            {
                Framework.RuntimeLog.Debug("[CloudSync] reconcile skipped: structure upload unsafe (scope stale or still 'local' while authenticated)");
                return false;
            }

            _reconciling = true;
            StatusChanged?.Invoke(CloudSyncState.Syncing, Framework.Lang.T("cloudDrive.syncing"));
            try
            {
                // 1) 推送本地未同步的结构与行级离线变更（先推后拉，避免全量拉取覆盖本地新数据）
                if (pushLocal)
                {
                    await UploadStructureAsync(settings, app.WindowConfigs).ConfigureAwait(false);
                    await PushAllRowsAsync(app.WindowConfigs, settings).ConfigureAwait(false);
                }

                // 2) 拉取全量结构并合并，新建的模块需要全量拉取行数据（增量 since 拉不到旧行）
                var newPanels = new List<PanelItem>();
                var pulledItemServerIds = new HashSet<string>();
                bool structureChanged = await PullAndMergeStructureAsync(app.WindowConfigs, settings, newPanels, pulledItemServerIds).ConfigureAwait(false);
                foreach (var np in newPanels)
                {
                    if (RowChangeTracker.IsRowSyncable(np.Type) && !string.IsNullOrEmpty(np.ServerId))
                        await PullItemFullAsync(np).ConfigureAwait(false);
                }

                // 2.5) 清理已失效的共享组件（弥补离线时错过 WS 取消通知的场景）
                if (pushLocal)
                    structureChanged |= await CleanupRevokedSharesAsync(app.WindowConfigs, settings, pulledItemServerIds).ConfigureAwait(false);

                // 3) 拉取行级数据 + 团队模块数据
                await PullAllRowsAsync(app.WindowConfigs, settings).ConfigureAwait(false);
                await PullTeamItemsAsync(app.WindowConfigs).ConfigureAwait(false);

                settings.LastCloudSyncTime = DateTime.Now;
                settings.Save();

                if (structureChanged)
                {
                    // 合并进来的窗口可能不在 dock 中：dock 与窗口表是两份独立持久化，登录晋升会用
                    // local dock 覆盖账号 dock，而「窗口已存在→回填模块」分支不碰 dock → 该 bar
                    // 无标签、不渲染，只能等重启 Load() 的 RepairDockMembership 才可见。
                    // 故结构变更后先自愈 dock 成员（尊重 ShowInTabs），再落盘与刷新，免重启立即可见。
                    app.WindowConfigs.RepairDockMembership();
                    System.Windows.Application.Current?.Dispatcher?.Invoke(() => app.WindowConfigs.Save());
                    app.RefreshAllMainWindows();
                    // 结构变更可能增删数据看板项：重新登记轮询（否则新项要等重启才进入轮询/任务清单）
                    Composition.AppContainer.Resolve<DataPollingService>().SyncFromConfigs(app.WindowConfigs);
                    // 结构变更可能增删窗口，同步刷新所有窗口的顶部标签栏
                    app.RefreshAllWindowTabs();
                }

                StatusChanged?.Invoke(CloudSyncState.Success, Framework.Lang.TF("cloudDrive.synced", settings.LastCloudSyncTime));
                return true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] reconcile failed: {ex.Message}");
                StatusChanged?.Invoke(CloudSyncState.Failed, Framework.Lang.T("cloudDrive.syncFailed") + ex.Message);
                return false;
            }
            finally
            {
                _reconciling = false;
            }
        }

        /// <summary>立即执行一次全量同步（兑底路径：全量结构上传 + 行推送 + 行拉取）。退出前、分享导入后与手动同步使用。</summary>
        public async Task<bool> SyncNowAsync(bool silent = false)
        {
            if (_syncing) return false;

            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;

            if (string.IsNullOrEmpty(settings.AccountToken))
            {
                StatusChanged?.Invoke(CloudSyncState.NotLoggedIn, Framework.Lang.T("cloudDrive.cannotSyncNotLogged"));
                return false;
            }

            // 同 ReconcileAsync：严禁把旧作用域或仍未归属的 local 结构当作该账号的全量上报
            if (MustRejectStructureUpload(app.WindowConfigs, settings))
            {
                Framework.RuntimeLog.Debug("[CloudSync] sync skipped: structure upload unsafe (scope stale or still 'local' while authenticated)");
                return false;
            }

            _syncing = true;
            StatusChanged?.Invoke(CloudSyncState.Syncing, Framework.Lang.T("cloudDrive.syncing"));
            try
            {
                if (!await UploadStructureAsync(settings, app.WindowConfigs).ConfigureAwait(false))
                {
                    StatusChanged?.Invoke(CloudSyncState.Failed, Framework.Lang.T("cloudDrive.syncFailedUpload"));
                    return false;
                }

                settings.LastCloudSyncTime = DateTime.Now;
                settings.Save();

                // 行级数据同步：推送本地变更行 + 拉取服务端最新行
                await PushAllRowsAsync(app.WindowConfigs, settings).ConfigureAwait(false);
                await PullAllRowsAsync(app.WindowConfigs, settings).ConfigureAwait(false);

                StatusChanged?.Invoke(CloudSyncState.Success, Framework.Lang.TF("cloudDrive.synced", settings.LastCloudSyncTime));
                return true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] sync failed: {ex.Message}");
                StatusChanged?.Invoke(CloudSyncState.Failed, Framework.Lang.T("cloudDrive.syncFailed") + ex.Message);
                return false;
            }
            finally
            {
                _syncing = false;
            }
        }

        /// <summary>上传本地全量结构（bars/items），回写 localId -> serverId 映射并同步设置项。返回是否成功。</summary>
        private async Task<bool> UploadStructureAsync(Settings settings, WindowConfigManager mgr)
        {
            // 兜底守卫（Reconcile/SyncNow 入口已拦，此处防新增调用点遗漏，如 NotifyRowsChanged 的 needStructure 分支）：
            // 不安全的结构一旦上传，服务端 bar 级对账会软删该账号全部窗口，本地与云端同时不可自愈
            if (MustRejectStructureUpload(mgr, settings))
            {
                Framework.RuntimeLog.Debug("[CloudSync] structure upload rejected: scope stale or still 'local' while authenticated");
                return false;
            }
            // 折叠：本地无 serverId 的 bar 不得上传成新 bar —— 组件并入第一个已同步 bar 后删除该本地 bar
            if (FoldUnboundBarsIntoFirstBar(mgr))
            {
                // 被折叠删除的可能正是侧边栏正在显示的 bar：面板 _currentWindowConfig 与 dock 状态
                // 仍指向已删实例（且其 Panels 已被清空），仅重绘永远停在旧对象上 → 免重启重绑定：
                // 先自愈 dock 成员（确保并入后的目标 bar 在 dock 中），再重设 mgr + 重切活动窗口。
                mgr.RepairDockMembership();
                var appUi = System.Windows.Application.Current as App;
                appUi?.ReloadAllWindowsUiFromCurrentConfigs();
            }

            // 显式删除墓碑：本地库中 deleted_at 非空且尚未确认上报的窗口/模块。
            // 服务端的删除只认这份列表 —— 「内存里没有」不再被解读为「用户删了」
            var (deletedBars, deletedItems) = LocalDbService.LoadPendingDeleteTombstones();

            // 结构化载荷：使用内存中的实时窗口配置（bars/items）+ 删除墓碑
            string bundle = BuildSyncPayloadJson(mgr, deletedBars: deletedBars, deletedItems: deletedItems);
            // 打印上传载荷到调试日志（缩进格式，便于复制给接口实现方；Release 构建自动移除）
            Framework.RuntimeLog.Debug("[CloudSync] upload payload POST " + SyncEndpoint + ":\n" + BuildSyncPayloadJson(mgr, indented: true, deletedBars: deletedBars, deletedItems: deletedItems));
            using var content = new StringContent(bundle, Encoding.UTF8, "application/json");
            using var req = new HttpRequestMessage(HttpMethod.Post, SyncEndpoint) { Content = content };
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

            using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] structure upload failed HTTP {(int)resp.StatusCode}");
                return false;
            }

            // 读取服务器响应，保存 localId -> serverId 映射到本地
            string responseJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            // 打印服务器响应到调试日志（Release 构建自动移除）
            Framework.RuntimeLog.Debug("[CloudSync] server response: " + responseJson);
            ApplyServerIdMappings(responseJson, settings, mgr);

            // 墓碑已被服务端受理（HTTP 2xx 且返回了 serverId 映射）：只把本次上报过的那些标为已确认，
            // 保留到期后清理；上报失败或本次未涵盖的墓碑保持 deleted_synced=0，下次结构上传时重报
            LocalDbService.MarkTombstonesSynced(deletedBars, deletedItems);

            // 窗口同步成功后，追加设置项同步
            await SyncSettingsAsync(settings).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// 通知服务器删除指定的 bar 或 item（软删除）。
        /// type 为 "bar"（连带软删除其下所有 items）或 "item"（Group 类型连带软删除其子 items）。
        /// 仅在已登录且开启云同步、serverId 非空时发起请求。返回是否成功。
        /// </summary>
        public async Task<bool> DeleteOnServerAsync(string type, string serverId)
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            // 仅登录状态且开启了云同步，才将删除发送到服务器
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken) || string.IsNullOrEmpty(serverId)) return false;

            try
            {
                string payload = NJson.JsonConvert.SerializeObject(new { type, serverId });
                Framework.RuntimeLog.Debug($"[CloudSync] delete request POST {DeleteEndpoint}: {payload}");

                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var req = new HttpRequestMessage(HttpMethod.Post, DeleteEndpoint) { Content = content };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                string responseJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Framework.RuntimeLog.Debug($"[CloudSync] delete response: {responseJson}");
                return resp.IsSuccessStatusCode;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] delete failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>通知服务器删除 bar（连带软删除其下所有 items）。</summary>
        public Task<bool> DeleteBarOnServerAsync(string serverId) => DeleteOnServerAsync("bar", serverId);

        /// <summary>通知服务器删除 item（Group 类型连带软删除其子 items）。</summary>
        public Task<bool> DeleteItemOnServerAsync(string serverId) => DeleteOnServerAsync("item", serverId);

        /// <summary>
        /// 将单个新建窗口（含其模块）提交到服务器专用接口，不做全量同步。
        /// 仅在已登录且开启云同步时发起；成功后回写 localId -> serverId 映射。返回是否成功。
        /// </summary>
        public async Task<bool> CreateBarOnServerAsync(WindowConfig win)
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return false;

            try
            {
                var payload = new
                {
                    app = "SideDesk",
                    machine = Environment.MachineName,
                    corpId = settings.SelectedCorpId,
                    bar = BuildSyncBar(win)
                };
                string json = NJson.JsonConvert.SerializeObject(payload, NJson.Formatting.None, _syncPayloadSettings);
                Framework.RuntimeLog.Debug($"[CloudSync] create window request POST {CreateBarEndpoint}: {json}");

                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var req = new HttpRequestMessage(HttpMethod.Post, CreateBarEndpoint) { Content = content };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                string responseJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Framework.RuntimeLog.Debug($"[CloudSync] create window response: {responseJson}");
                if (!resp.IsSuccessStatusCode) return false;

                // 响应格式与全量同步一致，复用映射回写逻辑
                ApplyServerIdMappings(responseJson, settings, app.WindowConfigs);
                return true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] create window submit failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 实时推送模块归属变更到服务器（个人 ↔ 团队），同步更新服务端 corp_id。
        /// 链路兜底：窗口未同步→先建窗口；模块未同步→先建模块；均就绪后推归属。
        /// 返回：true=已同步成功；false=尝试过但失败（含后端拒绝，失败原因见 LastOwnershipError）；null=未尝试（未登录/未开云同步）。
        /// </summary>
        public string? LastOwnershipError { get; private set; }

        public async Task<bool?> UpdateItemOwnershipAsync(PanelItem item, WindowConfig? win = null)
        {
            LastOwnershipError = null;
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return null;

            // 窗口尚未同步：先把整个窗口（含模块）提交，corpId 随载荷一并落库
            if (win != null && string.IsNullOrEmpty(win.ServerId))
            {
                if (!await CreateBarOnServerAsync(win))
                {
                    LastOwnershipError = Framework.Lang.T("cloudDrive.syncWindowFailed");
                    return false;
                }
            }

            // 模块尚未同步到服务端：先创建（创建时已携带 corpId）；
            // 窗口不可用（如分组内子模块拿不到窗口）则留给全量同步处理
            if (string.IsNullOrEmpty(item.ServerId))
            {
                if (win == null || string.IsNullOrEmpty(win.ServerId)) return null;
                var sid = await EnsureItemServerIdAsync(item, win.ServerId!);
                if (string.IsNullOrEmpty(sid))
                {
                    LastOwnershipError = Framework.Lang.T("cloudDrive.syncModuleFailed");
                    return false;
                }
                return true;
            }

            try
            {
                // 团队 ID 为服务端加密串，直接透传，由后端解析
                string? corpId = null;
                if (item.OwnerType == "team" && !string.IsNullOrEmpty(item.TeamId))
                    corpId = item.TeamId;

                var payload = new { serverId = item.ServerId, corpId };
                string json = NJson.JsonConvert.SerializeObject(payload);
                Framework.RuntimeLog.Debug($"[CloudSync] module owner change POST {ItemOwnerEndpoint}: {json}");

                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var req = new HttpRequestMessage(HttpMethod.Post, ItemOwnerEndpoint) { Content = content };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                string responseJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Framework.RuntimeLog.Debug($"[CloudSync] module owner change response: {responseJson}");
                if (!resp.IsSuccessStatusCode)
                {
                    LastOwnershipError = Framework.Lang.TF("cloudDrive.serverRejected", (int)resp.StatusCode);
                    return false;
                }
                // HTTP 200 也可能业务失败（如后端返回“仅创建者可修改模块归属”），解析 code/msg
                try
                {
                    var root = JObject.Parse(responseJson);
                    if (root["code"]?.ToObject<int>() != 200)
                    {
                        var msg = root["msg"]?.ToString() ?? Framework.Lang.T("cloudDrive.serverProcessingFailed");
                        // 他人创建的模块：服务端归属保持原样（导入组件本就不应改归属），视为无需同步，不报错
                        if (msg.Contains("仅创建者")) return null;
                        LastOwnershipError = msg;
                        return false;
                    }
                }
                catch { /* 非 JSON 响应但 HTTP 成功，视为成功 */ }
                return true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] module owner change failed: {ex.Message}");
                LastOwnershipError = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 从服务器拉取团队组件库数据，并将本地团队模块的数据更新为服务端最新版本（数据共享互通）。
        /// 在同步成功后及应用启动时调用。
        /// </summary>
        public async Task PullTeamItemsAsync(WindowConfigManager mgr)
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (string.IsNullOrEmpty(settings.AccountToken)) return;
            // 仅当选中了某个团队时才拉取
            if (string.IsNullOrEmpty(settings.SelectedCorpId)) return;

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{TeamLibraryEndpoint}?corpId={Uri.EscapeDataString(settings.SelectedCorpId)}");
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return;

                string responseJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var root = JObject.Parse(responseJson);
                if (root["code"]?.Value<int>() != 200) return;
                if (root["data"] is not JArray dataArr) return;

                // 构建 serverId -> itemData 映射
                var serverDataMap = new Dictionary<string, JObject>();
                foreach (var entry in dataArr.OfType<JObject>())
                {
                    string? serverId = entry["itemServerId"]?.ToString();
                    string? itemDataStr = entry["itemData"]?.ToString();
                    if (string.IsNullOrEmpty(serverId) || string.IsNullOrEmpty(itemDataStr)) continue;
                    try { serverDataMap[serverId!] = JObject.Parse(itemDataStr!); }
                    catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"entry itemData parse failed (serverId={serverId}): {ex.Message}"); }
                }

                if (serverDataMap.Count == 0) return;

                // 遍历本地所有团队模块，匹配 serverId 后更新数据
                bool changed = false;
                foreach (var win in mgr.Windows.ToList()) // 快照：后台线程遍历期间 UI 线程可能增删 Windows
                {
                    foreach (var p in win.Panels)
                    {
                        if (ApplyTeamItemData(p, serverDataMap)) changed = true;
                    }
                }

                if (changed)
                {
                    System.Windows.Application.Current?.Dispatcher?.Invoke(() => mgr.Save());
                    Framework.RuntimeLog.Debug("[CloudSync] team module data updated to latest server version");
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] failed to pull team module data: {ex.Message}");
            }
        }

        /// <summary>递归匹配团队模块并应用服务端数据（含分组子模块）。</summary>
        private static bool ApplyTeamItemData(PanelItem p, Dictionary<string, JObject> serverDataMap)
        {
            bool changed = false;

            if (p.OwnerType == "team" && !string.IsNullOrEmpty(p.ServerId) && serverDataMap.TryGetValue(p.ServerId!, out var data))
            {
                // 用服务端数据覆盖本地数据字段（保留 Id/ServerId/Type/OwnerType/TeamId/TeamName 等元数据）
                try
                {
                    var id = p.Id;
                    var serverId = p.ServerId;
                    var type = p.Type;
                    var ownerType = p.OwnerType;
                    var teamId = p.TeamId;
                    var teamName = p.TeamName;

                    // 行级同步类型的列表/对象已改由行表读取，剔除服务端旧快照避免覆盖本地行数据
                    data.Remove("StickyNotes");
                    data.Remove("DeskNotes");
                    data.Remove("TodoItems");
                    data.Remove("TimerItems");
                    data.Remove("CountdownItems");
                    data.Remove("SignalLights");
                    data.Remove("ClipboardItems");
                    data.Remove("FileItems");
                    data.Remove("Pomodoro");
                    data.Remove("DashboardItems");
                    data.Remove("DigitalEmployeeIds");
                    data.Remove("FriendUserIds");
                    data.Remove("QuickItems");
                    NJson.JsonConvert.PopulateObject(data.ToString(), p);

                    p.Id = id;
                    p.ServerId = serverId;
                    p.Type = type;
                    p.OwnerType = ownerType;
                    p.TeamId = teamId;
                    p.TeamName = teamName;
                    changed = true;
                }
                catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"item team-name patch failed (serverId={p.ServerId}): {ex.Message}"); }
            }

            if (p.ChildPanels != null)
            {
                foreach (var c in p.ChildPanels)
                    if (ApplyTeamItemData(c, serverDataMap)) changed = true;
            }

            return changed;
        }

        /// <summary>
        /// 上传前折叠：本地无 serverId 的 personal bar 不上传为新 bar —— 把它的全部组件并入本地第一个
        /// 已同步（有 serverId）的 personal bar 末尾，然后删除该本地 bar（用户规则：不随便新增 bar）。
        /// 语义：无 serverId 的 bar 是兜底/晋升残留的「错误容器」，内容有价值、容器无价值；
        /// 并入的组件随本次上传作为第一个 bar 的新 items 上报，服务端不会多出 bar。
        /// 本地没有任何已同步 bar 时不折叠（内容无处可去，保留原样由上传新建第一个 bar）。
        /// 组件无论是否已同步都移走：bar 删除不打墓碑（server_id 空）服务端无感知，
        /// 但已同步组件若留在被删 bar 下会随本地结构消失而失去归属。
        /// 返回是否真正发生了折叠（调用方据此触发 dock 自愈与 UI 重绑定）。
        /// </summary>
        private static bool FoldUnboundBarsIntoFirstBar(WindowConfigManager mgr)
        {
            try
            {
                WindowConfig? target = null;
                foreach (var w in mgr.Windows.ToList()) // 快照：后台线程遍历期间 UI 线程可能增删 Windows
                    if (!string.IsNullOrEmpty(w.ServerId) && w.OwnerType == "personal") { target = w; break; }
                if (target == null) return false;

                var unbound = new List<WindowConfig>();
                foreach (var w in mgr.Windows.ToList()) // 快照：同上
                    if (w.ServerId == null && w.OwnerType == "personal" && w.ShareMode == null)
                        unbound.Add(w);
                if (unbound.Count == 0) return false;

                foreach (var bar in unbound)
                {
                    if (bar.Panels != null && bar.Panels.Count > 0)
                    {
                        target.Panels.AddRange(bar.Panels);
                        bar.Panels = new List<PanelItem>();
                    }
                    // Windows + 两侧 dock 移除并落库；无 serverId 不打墓碑，服务端无感知
                    mgr.Remove(bar.Id);
                    Framework.RuntimeLog.Debug($"[CloudSync] folded unsynced bar into first bar: {bar.Name} -> {target.Name}");
                }
                return true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] fold unbound bars failed: {ex.Message}");
                return false;
            }
        }

    }
}
