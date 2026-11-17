using System;
using System.Threading.Tasks;
using System.Windows;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.Services.UI;
using SideDesk.Services.Modules;
using SideDesk.Services.Plugins;

namespace SideDesk.Composition;

/// <summary>
/// 启动期服务登记（ADR-0025）：组合根的**唯一装配入口**，由 <c>App.OnStartup</c> 调用一次。
///
/// <para><b>为什么单独成文件</b>：<c>App.xaml.cs</c> 是巨类冻结文件（只减不增），而随着迁移推进
/// 登记项只会越来越多 —— 把清单放在这里，App 侧永远只有一行调用。这也符合 ADR-0025 的第 3 条纪律
/// 「登记只发生在一处」。</para>
///
/// <para><b>实例还是工厂</b>：无状态服务（构造无副作用）注册实例；有状态服务（构造就起定时器、
/// 建连接）注册**工厂**，把副作用推迟到真正被取用时 —— 与 ADR-0025「迁移顺序：无状态 → 有状态」
/// 对应，取用点也因此在启动路径上不再承担额外代价。</para>
/// </summary>
public static class AppBootstrap
{
    /// <summary>登记全部启动期服务（重复调用幂等：同类型后者覆盖前者）</summary>
    public static void RegisterDefaults()
    {
        // ---- 无状态服务：构造无副作用，直接给实例 ----
        AppContainer.Register(new DialogService());
        // CommandBus：统一命令总线（ADR-0031，#384）——注册中心本身，构造无副作用；
        // PluginLoaderService / （后续 P2 的 HtmlPluginHost 与 ModuleRuntimePool）经它接线
        AppContainer.Register(new Services.Commands.CommandBus());

        // ---- 有状态服务：注册工厂，延迟到首次取用才构造 ----
        // SystemMetricsService：构造即起 2 秒采样的定时器（进程级，随进程退出结束）
        AppContainer.Register(() => new SystemMetricsService());
        // AgentWatchService：外部 AI 编程工具会话监视（#877，按需轮询——首个订阅者才起定时器），按延迟构造登记
        AppContainer.Register(() => new AgentWatchService());
        // ApiKeyService：无字段状态，但持有 static HttpClient，仍按延迟构造登记
        AppContainer.Register(() => new ApiKeyService(AppContainer.Resolve<Settings>()));
        // CdpBrowserService：持实例池与缓存的 CDP 连接（IDisposable），按延迟构造登记
        AppContainer.Register(() => new CdpBrowserService());
        // WindowUsageService / ScreenTimeHourlyService：采集与落库互相联动（见 WindowUsageService.Start/Stop），
        // 构造不启副作用（采集器与定时器由 Start() 起），按延迟构造登记
        AppContainer.Register(() => new WindowUsageService());
        AppContainer.Register(() => new ScreenTimeHourlyService());
        // NotificationService：持通知队列/历史/稍后提醒定时器（有状态），按延迟构造登记
        AppContainer.Register(() => new NotificationService());
        // DataPollingService：构造即订阅后端变量变更推送（有副作用），按延迟构造登记
        // （#334：构造注入 Settings + ProgramRegistryManager，替代 App 壳静态定位 静态定位）
        AppContainer.Register(() => new DataPollingService(AppContainer.Resolve<Settings>(), AppContainer.Resolve<ProgramRegistryManager>()));
        // CloudSyncService：云同步对账（构造本身为空，登记方式与行为无关）
        AppContainer.Register(() => new CloudSyncService());
        // WebSocketServerService：本地 127.0.0.1:19191 服务端（浏览器插件 / 插件市场 / 编辑器共用此桥）
        AppContainer.Register(() => new WebSocketServerService());
        // TeamService：团队/协作后端接口
        AppContainer.Register(() => new TeamService());
        // PluginLoaderService：构造探测插件目录并订阅宿主配置变更（有副作用），按延迟构造登记
        // （#384：构造注入 CommandBus——native 插件 ICommandProvider 的注册/注销接线）
        AppContainer.Register(() => new PluginLoaderService(AppContainer.Resolve<Services.Commands.CommandBus>()));
        // BackendWebSocketService：后端 WS 长连接（登录态 / 访客态各自 Start，自动重连 + 心跳）；
        // 构造本身不建连接，按延迟构造登记 —— 与既有 12 个服务同形
        AppContainer.Register(() => new BackendWebSocketService());
        // TeamNotificationService / PluginBuildService / FocusWatchService / DataVariableService：
        // 团队通知 / 插件编译 / 焦点监视 / 数据变量（构造无副作用者按延迟构造登记）
        AppContainer.Register(() => new TeamNotificationService());
        AppContainer.Register(() => new PluginBuildService());
        AppContainer.Register(() => new FocusWatchService());
        AppContainer.Register(() => new DataVariableService());
        // MobileVoiceService / HttpServerService / BrowserExtensionService：手机语音中继 / 内置 HTTP 服务 / 浏览器扩展
        // （MobileVoiceService 构造即订阅后端 WS，故与既有服务同形按延迟构造登记）
        AppContainer.Register(() => new MobileVoiceService());
        AppContainer.Register(() => new HttpServerService());
        // BrowserExtensionService：#334 构造注入 ProgramRegistryManager
        AppContainer.Register(() => new BrowserExtensionService(AppContainer.Resolve<ProgramRegistryManager>()));
        // VariableSetService / CloudDriveService：面板变量集与云盘（构造无副作用，按延迟构造登记）
        AppContainer.Register(() => new VariableSetService());
        AppContainer.Register(() => new CloudDriveService());
        // NotificationSyncService / McpToolRegistryService / DailyActivityService：通知服务端同步 /
        // MCP 工具注册表 / 每日活跃（三者构造无副作用，按延迟构造登记）
        AppContainer.Register(() => new NotificationSyncService());
        // McpToolRegistryService：#334 构造注入 Settings
        AppContainer.Register(() => new McpToolRegistryService(AppContainer.Resolve<Settings>()));
        AppContainer.Register(() => new DailyActivityService());
        // FriendService / ClipboardService / McpServerService / GlobalHotkeyService：
        // 好友域 / 剪贴板历史 / 内置 MCP 服务端 / 全局热键（构造无副作用者按延迟构造登记）
        AppContainer.Register(() => new FriendService());
        AppContainer.Register(() => new ClipboardService());
        AppContainer.Register(() => new McpServerService());
        AppContainer.Register(() => new GlobalHotkeyService());
        // BaiduPanService / VelopackUpdateService / DigitalEmployeeApiService：
        // 百度网盘 / 自动更新 / 数字员工接口（构造无副作用者按延迟构造登记）
        // （#334：BaiduPanService 构造注入 Settings）
        AppContainer.Register(() => new BaiduPanService(AppContainer.Resolve<Settings>()));
        AppContainer.Register(() => new VelopackUpdateService());
        AppContainer.Register(() => new DigitalEmployeeApiService());
        // PluginMarketService：插件市场目录/安装服务（构造无副作用，按延迟构造登记）
        AppContainer.Register(() => new Services.Plugins.PluginMarketService());
        // ModelMarketService：模型市场目录服务（四层加载链：缓存→远程→旧缓存→随包）
        AppContainer.Register(() => new Services.Market.ModelMarketService());
        // AgentToolMarketService：Agent 工具市场目录服务（同构四层加载链；探测/安装为静态方法不经容器）
        AppContainer.Register(() => new Services.Market.AgentToolMarketService());
        // ModuleRuntimePool：模块运行时池（ADR-0027）—— 可信 Sidecar 与不可信 WASM 的**唯一**在飞记账处
        // （配额 + 审计 + 统一释放）。进程级独占资源，与 ModuleApiBus.Default 同性质；未登记时
        // 消费方回落 ModuleRuntimePool.Active（测试宿主不装配容器）。
        // （#389：构造注入 ModuleCommandRouter —— 模块 commands.declare → CommandBus 的接线/摘除随池走）
        AppContainer.Register(() => new ModuleRuntimePool
        {
            CommandRouter = new ModuleCommandRouter(AppContainer.Resolve<Services.Commands.CommandBus>()),
        });
        // QuickGroupService：快捷分组门面（#335 Models 去 ActiveRecord）—— 原 QuickGroupManager
        // 静态门面改为实例服务；WindowConfigManager 为可变引用，经 Init 注入
        AppContainer.Register(() => new QuickGroupService());
        // BrowserProfileService：浏览器配置文件管理（#335）—— 原 BrowserProfileManager 静态门面
        AppContainer.Register(() => new BrowserProfileService());
        // #339 Models 去 ActiveRecord 第二批：五个 Models 静态门面改为实例服务
        AppContainer.Register(() => new CloudSpaceService());
        AppContainer.Register(() => new StickyNoteService());
        AppContainer.Register(() => new S3SourceService());
        AppContainer.Register(() => new WebDavSourceService());
        // #443：DeskNoteService 已删除（孤岛存储：其镜像清单无人读取，Save 整表重插与
        // PanelItem.DeskNotes 真相源双写）；记事持久化走 ConfigManager.Save → SaveItemRows 单一路径。
        // AIConfigService：AI 配置/模型目录/Key（#339）—— 原 AIConfigManager 静态门面
        AppContainer.Register(() => new AIConfigService());

        // CommandBusHttpService：命令总线 HTTP 端点（ADR-0031 P3，#399）——CLI/脚本的查询面。
        // 无消费方 Resolve（服务面朝进程外），构造后立即拉起常驻；启动失败内部记日志不阻断宿主。
        var commandBusHttp = new Services.Commands.CommandBusHttpService(
            AppContainer.Resolve<Services.Commands.CommandBus>());
        AppContainer.Register(commandBusHttp);
        commandBusHttp.Start(Framework.RuntimeConfig.GetInt("bus.port", Framework.RuntimeConfig.BusPortDefault));

        // ModuleInvocationRouter：模块外部调用桥（#742）—— 外部词法 module::<id>::<method> 的唯一映射处。
        // 无状态（每实例只持回调出口），注册实例；宿主命令 host.module-invoke 与 AI 按钮接管共用同一份。
        var moduleRouter = new Services.Modules.ModuleInvocationRouter();
        AppContainer.Register(moduleRouter);
        Services.Modules.ModuleInvocationHostCommand.Register(
            AppContainer.Resolve<Services.Commands.CommandBus>(), moduleRouter);

        // 后台模块（#708，mounts 含 background 的第三方模块）：同款"无消费方 Resolve、装配后即拉"——
        // fire-and-forget，test-mode 守卫在服务自身（集成测试宿主也调本方法）。
        // 拉起点排在调用桥之后：后台模块活着即可能被外部词法调用，路由先就位再拉起。
        Services.Modules.ModuleBackgroundStarter.StartAll();

        // 输入/菜单探针（#693）：排查「悬停正常但点不动」的输入断链，启用策略见 InputProbe
        Services.InputProbe.InstallFromEnvironment();

        WireUiCallbacks();
    }

    /// <summary>
    /// 登记运行时实例（<see cref="Settings"/> / <see cref="Models.ProgramRegistryManager"/>）——生产
    /// <c>App.OnStartup</c> 与集成测试宿主 <c>TestCompositionInit</c> 共调的**单一出处**（#618）：两者登记的
    /// 必须是同一份清单，否则组合根新增运行时登记时测试宿主会静默脱队，直到某次信号恢复才成片翻红（#285/#618 同形态）。
    /// 取实例入参而非自 Load：生产给磁盘加载实例，测试宿主给内存实例（测试进程不读写真实用户目录）。
    /// 约束：须在 <c>DataPollingService</c> 首次 Resolve 前调用（其构造注入这两项；RegisterDefaults 的工厂是延迟构造，登记只认顺序）。
    /// </summary>
    public static void RegisterRuntimeInstances(Settings settings, ProgramRegistryManager programRegistry)
    {
        AppContainer.Register(settings);
        AppContainer.Register(programRegistry);
        // 服务层的静态接缝（#670）：宿主手里那份设置注入一次。
        // 静态方法链（GetToken → CreateRequest）要读设置，改成构造注入会级联几十处调用者；
        // 而"服务层要、宿主才知道"的依赖，仓内既有做法就是启动注入（见 WireUiCallbacks）。
        ServiceSeam.Settings = settings;
        ServiceSeam.ProgramRegistry = programRegistry;
        // 编组接缝的真实现：有 Dispatcher 就走它，没有就**沿用既有语义**（`?.` 短路 = 什么都不做）
        ServiceSeam.UiInvoke = action => System.Windows.Application.Current?.Dispatcher.Invoke(action);
        ServiceSeam.UiPost = action => System.Windows.Application.Current?.Dispatcher.BeginInvoke(action);
    }

    /// <summary>
    /// 注入 UI 侧回调（通知弹窗 / 插件编辑器 / 设置页刷新 / 登录态读取 / 通知动作对话框 / 高级动作 UI / 数据模板市场），
    /// 让 Service 层不静态依赖 WPF <c>Application.Current</c> 与具体窗口类型（Service→UI 反向依赖解耦）。
    /// </summary>
    private static void WireUiCallbacks()
    {
        // 模块窗口系统（#774）：ui.open / ui.close 帧的处理权交 UI 层单实例宿主。
        // 服务层不引用 Windows/，故经 ModuleSurfaceBridge 接缝注入（与下面几个回调同一套做法）。
        Windows.ModuleSurfaceHost.Register();

        PluginInstallPipeline.UiDispatcher = action =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            return dispatcher != null ? dispatcher.InvokeAsync(action).Task : Task.Run(action);
        };

        PluginMarketBridge.ShowNotification = (success, message, title) =>
        {
            // 失败信息带 ❌ 前缀区分，ThemedMessageBox 无图标参数（此处保持与旧行为一致）
            ThemedMessageBox.Show(Application.Current?.MainWindow, message, title);
        };

        PluginMarketBridge.OpenPluginEditor = () =>
        {
            var window = new Windows.PluginEditorWindow();
            window.Show();
        };

        PluginMarketBridge.RefreshSettingsPluginList = () =>
        {
            foreach (Window w in Application.Current.Windows)
                if (w is SettingsWindow sw) sw.RefreshPluginList();
        };

        PluginMarketBridge.GetAccountToken = () =>
            (Application.Current as App)?.AppSettings.AccountToken ?? "";

        // ---- NotificationActionService UI 回调 ----
        NotificationActionService.ShowWebView = (url, title) =>
            new Windows.WebViewWindow(url, title).Show();
        NotificationActionService.ShowMessage = (message, title) =>
            ThemedMessageBox.Show(null, message, title);
        NotificationActionService.ShowCustomMessage = (title, message, buttons, context, executeAsync) =>
            Views.ServiceDialogs.ShowCustomMessage(title, message, buttons, context, executeAsync);
        NotificationActionService.ShowInputReplyDialog = (contextTitle, placeholder, onSend) =>
            Views.ServiceDialogs.ShowInputReplyDialog(contextTitle, placeholder, onSend);
        NotificationActionService.CancelJob = jobId =>
            SideDesk.Services.AgentGateway.AgentGatewayClient.CancelAsync(jobId);   // #435：取消一次性任务（跨域经接缝，不直呼）

        // ---- AdvancedActionService UI 回调 ----
        AdvancedActionService.ShowSearchInput = () => Views.ServiceDialogs.ShowSearchInputDialog();
        AdvancedActionService.ShowBubble = text =>
        {
            try { (Application.Current.MainWindow as MainWindow)?.ShowBubbleNotification(text); } catch { }
        };

        // ---- DataTemplateMarketBridge UI 回调 ----
        DataTemplateMarketBridge.ShowMarketTemplateDialog = tpl =>
            Controls.NativeModePanel.Instance?.ShowMarketTemplateDialog(tpl);
        DataTemplateMarketBridge.AddDataTemplateFromMarket = tpl =>
            Controls.NativeModePanel.Instance?.AddDataTemplateFromMarket(tpl);


        // ---- ModuleInvocationRouter 进程级 UI 出口（#742）----
        // 未装/产物缺失/起不来时的引导与提示，收口在组合根一处接线（实例属性优先，回落静态——
        // 入口不止一处：宿主按钮、命令总线 host.module-invoke、将来的自定义 scheme）。
        ModuleInvocationRouter.ShowInstallGuideGlobal = moduleId =>
            Application.Current?.Dispatcher.Invoke(() =>
            {
                // 未装 → 切到设置页「模块」区（第三方模块的安装/市场落点）
                foreach (Window w in Application.Current.Windows)
                    if (w is SettingsWindow sw) { sw.NavigateToPage("modules"); sw.Activate(); break; }
            });
        ModuleInvocationRouter.ShowNoticeGlobal = (message, title) =>
            ThemedMessageBox.Show(Application.Current?.MainWindow, message, title);

        // ---- 服务层接缝的宿主实现（#670）----
        // 计时器：宿主在有 UI 线程时仍走 DispatcherTimer（**与既有行为一致**：Tick 在 UI 线程上）；
        // 缺省是线程池实现，单测里不需要 UI 线程。
        ServiceSeam.TimerFactory = DispatcherServiceTimer.Create;
        ServiceSeam.HasUiThread = () => System.Windows.Application.Current?.Dispatcher != null;
        // 窗口配置与两个 UI 刷新动作：都**现取** App，不捕获实例（WindowConfigs 加载期会被整体替换）
        ServiceSeam.WindowConfigs = () => (Application.Current as App)?.WindowConfigs;
        ServiceSeam.RefreshAllWindows = () => (Application.Current as App)?.RefreshAllMainWindows();
        ServiceSeam.ReloadWindowsUiFromConfigs =
            () => (Application.Current as App)?.ReloadAllWindowsUiFromCurrentConfigs();
        ServiceSeam.RefreshAllWindowTabs = () => (Application.Current as App)?.RefreshAllWindowTabs();
        ServiceSeam.RemoveSharedWindowsByIds =
            ids => (Application.Current as App)?.RemoveSharedWindowsByIds(ids);
    }
}
