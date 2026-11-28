// ============================================================================
// StartupServiceBootstrapper.cs — 启动期服务装配/订阅/单点初始化（自 App.OnStartup 迁出，#749）
// 迁出原因：#749 要求把 App.OnStartup 的圈复杂度（60）拆到 ≤ 阈值；而 ADR-0011 / check-ui-decoupling
// 明确「拆成 partial 不算拆：同一类内搬移不减小类聚合行数、只加方法包装开销」。故此处是**真拆职责**——
// 把与 App 壳无强耦合的启动动作收敛到一个可独立单测的 Services 类，App 仅保留状态/事件订阅归属它的部分。
// 迁移纪律（红线 8 + 重构模板）：执行顺序 / 时机 / 错误处理语义与重构前完全一致，只换宿主。
// ============================================================================
using System;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk;
using SideDesk;

namespace SideDesk.Composition;

/// <summary>
/// 启动期服务装配：把 App.OnStartup 中「开服务 / 订事件」这类与壳解耦的动作收敛在此，
/// 使 App 只保留状态与 UI 归属它的启动步骤（校验、布局、托盘、更新）。事件处理器仍是 App 的，
/// 由 App 通过委托注入，本类不持有 App 引用（保持单向依赖：Services → Framework/Models，不反赖壳）。
/// </summary>
public sealed class StartupServiceBootstrapper
{
    private readonly Settings _settings;
    private readonly Action<Guid, string> _onWebSocketMessage;
    private readonly Action<string> _onBackendWsMessage;
    private readonly Action _onBackendWsConnected;
    private readonly Action<NotificationPayload> _onNotificationReady;
    private readonly Action<NotificationPayload> _onNotificationUpdated;

    public StartupServiceBootstrapper(
        Settings settings,
        Action<Guid, string> onWebSocketMessage,
        Action<string> onBackendWsMessage,
        Action onBackendWsConnected,
        Action<NotificationPayload> onNotificationReady,
        Action<NotificationPayload> onNotificationUpdated)
    {
        _settings = settings;
        _onWebSocketMessage = onWebSocketMessage;
        _onBackendWsMessage = onBackendWsMessage;
        _onBackendWsConnected = onBackendWsConnected;
        _onNotificationReady = onNotificationReady;
        _onNotificationUpdated = onNotificationUpdated;
    }

    /// <summary>按启动序装配全部服务（顺序与原 OnStartup 完全一致）</summary>
    public void StartServices()
    {
        StartWebSocketServer();
        SubscribeBackendWebSocket();
        SubscribeNotificationService();
        StartMcpServer();
        StartMcpToolRegistrySync();
        StartHttpServer();
        InstallGlobalHotkey();
        StartWindowUsageService();
        AutoEnableTitleLockIfConfigured();
        RestoreTitleLockRules();
        StartCloudSync();
    }

    /// <summary>启动本地 WebSocket 服务端（127.0.0.1:19191），无条件启动：除浏览器插件外，插件市场/插件编辑器也依赖此桥</summary>
    private void StartWebSocketServer()
    {
        try
        {
            Composition.AppContainer.Resolve<WebSocketServerService>().MessageReceived += _onWebSocketMessage;
            Composition.AppContainer.Resolve<WebSocketServerService>().Start();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[WebSocketServer] start error: {ex.Message}");
        }
    }

    /// <summary>订阅后端 WebSocket 消息（好友请求等通知），无论哪条登录路径都生效</summary>
    private void SubscribeBackendWebSocket()
    {
        try
        {
            Composition.AppContainer.Resolve<BackendWebSocketService>().MessageReceived -= _onBackendWsMessage;
            Composition.AppContainer.Resolve<BackendWebSocketService>().MessageReceived += _onBackendWsMessage;
            // 连接建立（登录 / 断线重连）后补拉待处理的团队申请与邀请，离线期间错过的也能进通知中心
            Composition.AppContainer.Resolve<BackendWebSocketService>().Connected -= _onBackendWsConnected;
            Composition.AppContainer.Resolve<BackendWebSocketService>().Connected += _onBackendWsConnected;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[BackendWS] message subscription error: {ex.Message}");
        }
    }

    /// <summary>订阅通知服务事件：队列就绪的通知转发到所有已加载的主窗口渲染</summary>
    private void SubscribeNotificationService()
    {
        try
        {
            Composition.AppContainer.Resolve<NotificationService>().NotificationReady -= _onNotificationReady;
            Composition.AppContainer.Resolve<NotificationService>().NotificationReady += _onNotificationReady;
            Composition.AppContainer.Resolve<NotificationService>().NotificationUpdated -= _onNotificationUpdated;
            Composition.AppContainer.Resolve<NotificationService>().NotificationUpdated += _onNotificationUpdated;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[Notification] notification service subscription error: {ex.Message}");
        }
    }

    /// <summary>启动 MCP Server（127.0.0.1:19192），仅在开启时；test-mode 跳过（E2E 不覆盖 MCP）</summary>
    private void StartMcpServer()
    {
        try
        {
            if (_settings.EnableMcpServer && !Framework.RuntimeMode.IsTestMode)
                Composition.AppContainer.Resolve<McpServerService>().Start();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[McpServer] start error: {ex.Message}");
        }
    }

    /// <summary>同步服务端 MCP 工具注册表（登录态生效；未登录自动回退内置工具；test-mode 跳过）</summary>
    private void StartMcpToolRegistrySync()
    {
        if (!Framework.RuntimeMode.IsTestMode)
        {
            try { _ = Composition.AppContainer.Resolve<McpToolRegistryService>().SyncAsync(); }
            catch { } // 静默: 注册表同步失败不影响启动，联网诊断在设置页可见
        }
    }

    /// <summary>启动内置 HTTP Server（127.0.0.1:HttpServerPort），默认开启；SIDESK_HTTP_PORT 环境变量优先</summary>
    private void StartHttpServer()
    {
        try
        {
            if (_settings.EnableHttpServer)
            {
                // SIDESK_HTTP_PORT 环境变量优先于 Settings（#707 多会话 E2E 端口隔离 / 运维端口冲突自救）
                int httpPort = _settings.HttpServerPort;
                if (int.TryParse(Environment.GetEnvironmentVariable("SIDESK_HTTP_PORT"), out var envPort) && envPort > 0)
                    httpPort = envPort;
                Composition.AppContainer.Resolve<HttpServerService>().Start(httpPort);
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[HttpServer] start error: {ex.Message}");
        }
    }

    /// <summary>启动全局热键钩子（窗口切换热键 / 语音输入热键，任一开启即安装；test-mode 跳过——不装键盘钩子）</summary>
    private void InstallGlobalHotkey()
    {
        try
        {
            if (!Framework.RuntimeMode.IsTestMode)
                GlobalHotkeyService.RefreshState();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[GlobalHotkey] start error: {ex.Message}");
        }
    }

    /// <summary>启动窗口使用时长采集（仅在开启“使用时长分析”时；test-mode 跳过——不监控真实窗口）</summary>
    private void StartWindowUsageService()
    {
        try
        {
            if (SideDesk.Framework.AppSettings.Instance.ShowUsageStats && !Framework.RuntimeMode.IsTestMode)
                Composition.AppContainer.Resolve<WindowUsageService>().Start();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[WindowUsage] start error: {ex.Message}");
        }
    }

    /// <summary>已配置标题锁定规则、但总开关还是旧默认值关闭、且用户从未主动关过 → 自动开启（尊重主动关闭；test-mode 跳过）</summary>
    private void AutoEnableTitleLockIfConfigured()
    {
        try
        {
            if (!_settings.EnableTitleLock && !_settings.TitleLockUserOptOut && !Framework.RuntimeMode.IsTestMode
                && TitleLockRuleManager.GetAll()?.Count > 0)
            {
                _settings.EnableTitleLock = true;
                _settings.Save();
                Framework.RuntimeLog.Info("TitleLock", "auto-enabled on startup: rules configured and user never opted out");
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("TitleLock", $"auto-enable check error: {ex.Message}");
        }
    }

    /// <summary>启动时恢复上次保存的标题锁定规则（仅在功能开启时；test-mode 跳过——不碰外部窗口）</summary>
    private void RestoreTitleLockRules()
    {
        try
        {
            if (_settings.EnableTitleLock && !Framework.RuntimeMode.IsTestMode)
            {
                int restored = TaskbarOverlayManager.RestoreLocksFromRules();
                Framework.RuntimeLog.Debug($"[TitleLock] restored lock rules on startup, matched {restored} windows");
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[TitleLock] failed to restore lock rules on startup: {ex.Message}");
        }
    }

    /// <summary>启动云同步（仅在已登录且已开启时；未开启时不做任何行级/结构同步；test-mode 跳过——不发网络请求）</summary>
    private void StartCloudSync()
    {
        try
        {
            if (_settings.EnableCloudSync && !string.IsNullOrEmpty(_settings.AccountToken) && !Framework.RuntimeMode.IsTestMode)
                Composition.AppContainer.Resolve<CloudSyncService>().Start();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[CloudSync] start error: {ex.Message}");
        }
    }
}