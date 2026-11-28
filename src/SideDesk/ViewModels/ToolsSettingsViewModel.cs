using System;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 工具页的宿主能力（默认实现读写 AppSettings 并联动各自服务；单测注入替身）。
/// 收敛成一个接口而不是十几个零散委托：这一页的每个开关都同时涉及「落盘 + 通知服务」两件事。
/// </summary>
public interface IToolsSettingsSeam
{
    /// <summary>任务栏标题锁定（含「用户主动退出」标记与重扫定时器启停）</summary>
    bool TitleLockEnabled { get; set; }

    /// <summary>MCP 服务器（切换即启停服务）</summary>
    bool McpServerEnabled { get; set; }

    /// <summary>HTTP 服务器（切换即启停；端口变化时先停后启）</summary>
    bool HttpServerEnabled { get; set; }

    /// <summary>HTTP 服务端口（赋值即校验落盘并在运行中重启）</summary>
    int HttpServerPort { get; set; }

    /// <summary>窗口使用时长统计</summary>
    bool UsageStatsEnabled { get; set; }

    /// <summary>开机自启动</summary>
    bool AutoStartEnabled { get; set; }

    /// <summary>HTTP 服务当前状态：(是否启用, 是否运行中, 当前端口)</summary>
    (bool Enabled, bool Running, int Port) HttpServerStatus { get; }

    /// <summary>诊断区当前状态：(日志级别, 是否记录键盘事件)</summary>
    (string Level, bool KeyboardLog, bool HttpLog) Diagnostics { get; }

    /// <summary>落盘日志级别并立即生效（环境变量优先），返回「实际生效级别」</summary>
    string ApplyLogLevel(string level);

    /// <summary>键盘事件日志开关（只写设置，由 KeyboardHookService 落盘前读取）</summary>
    void SetKeyboardLog(bool enabled);

    /// <summary>网络请求日志开关（http.log 总开关，默认开）</summary>
    void SetHttpLog(bool enabled);

    /// <summary>打开日志目录</summary>
    void OpenLogFolder();

    /// <summary>导出诊断包（阻塞式；调用方负责放到后台线程）</summary>
    string ExportBundle();
}

/// <summary>seam 的真实实现：读写 <see cref="AppSettings"/> 并联动各服务（与整改前的处理器逐行等价）。</summary>
internal sealed class ToolsSettingsSeam : IToolsSettingsSeam
{
    private static App? Host => System.Windows.Application.Current as App;

    private static SideDesk.Settings Settings => Host!.AppSettings;

    public bool TitleLockEnabled
    {
        get => Settings.EnableTitleLock;
        set
        {
            Settings.EnableTitleLock = value;
            // 记录用户主动选择：关闭=主动退出（启动时即使有规则也不再自动开启），开启=取消退出
            Settings.TitleLockUserOptOut = !value;
            Settings.Save();
            try
            {
                if (value)
                {
                    TaskbarOverlayManager.EnsureRescanStarted();
                    // 重扫定时器首次触发要等一个间隔（默认 15 秒），开启时立即应用一轮，让开关当场生效
                    TaskbarOverlayManager.ApplyRulesNow();
                }
                else
                {
                    TaskbarOverlayManager.StopRescan();
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Debug($"[TitleLock] failed to toggle enabled state: {ex.Message}");
            }
        }
    }

    public bool McpServerEnabled
    {
        get => Settings.EnableMcpServer;
        set
        {
            Settings.EnableMcpServer = value;
            Settings.Save();
            try
            {
                if (value) Composition.AppContainer.Resolve<McpServerService>().Start();
                else Composition.AppContainer.Resolve<McpServerService>().Stop();
            }
            catch (Exception ex)
            {
                RuntimeLog.Debug($"[Settings] MCP Server toggle error: {ex.Message}");
            }
        }
    }

    public bool HttpServerEnabled
    {
        get => Settings.EnableHttpServer;
        set
        {
            Settings.EnableHttpServer = value;
            Settings.Save();
            try
            {
                if (value) Composition.AppContainer.Resolve<HttpServerService>().Start(Settings.HttpServerPort);
                else Composition.AppContainer.Resolve<HttpServerService>().Stop();
            }
            catch (Exception ex)
            {
                RuntimeLog.Debug($"[Settings] HTTP Server toggle error: {ex.Message}");
            }
        }
    }

    public int HttpServerPort
    {
        get => Settings.HttpServerPort;
        set
        {
            if (Settings.HttpServerPort == value) return;
            Settings.HttpServerPort = value;
            Settings.Save();
            try
            {
                // 端口变化时先停后启（运行中才需要）
                if (Settings.EnableHttpServer) Composition.AppContainer.Resolve<HttpServerService>().Start(value);
            }
            catch (Exception ex)
            {
                RuntimeLog.Debug($"[Settings] HTTP Server port change error: {ex.Message}");
            }
        }
    }

    public bool UsageStatsEnabled
    {
        get => Framework.AppSettings.Instance.ShowUsageStats;
        set
        {
            Framework.AppSettings.Instance.ShowUsageStats = value;
            AppSettings.Instance.Save();
            try
            {
                Composition.AppContainer.Resolve<WindowUsageService>().ApplyEnabled(value);
            }
            catch (Exception ex)
            {
                RuntimeLog.Debug($"[Settings] window usage collection toggle error: {ex.Message}");
            }
        }
    }

    public bool AutoStartEnabled
    {
        get => Framework.AppSettings.Instance.RunAtStartup;
        set
        {
            Framework.AppSettings.Instance.RunAtStartup = value;
            AppSettings.Instance.Save();
            AutoStartService.Apply(value);
        }
    }

    public (bool Enabled, bool Running, int Port) HttpServerStatus
    {
        get
        {
            var svc = Composition.AppContainer.Resolve<HttpServerService>();
            return (Settings.EnableHttpServer, svc.IsRunning, svc.CurrentPort);
        }
    }

    public (string Level, bool KeyboardLog, bool HttpLog) Diagnostics
        => (RuntimeLog.ParseLevel(Settings.LogLevel).ToString(), Settings.KeyboardLogEnabled, Settings.HttpLogEnabled);

    public void SetHttpLog(bool enabled)
    {
        if (Settings.HttpLogEnabled == enabled) return;
        Settings.HttpLogEnabled = enabled;
        Settings.Save();
        Services.HttpLog.Enabled = Framework.RuntimeMode.IsDev || enabled;   // 与启动装配同式：开发模式强制开（App.xaml.cs）
        RuntimeLog.Info("Diagnostics", $"网络请求日志（http.log）已{(enabled ? "开启" : "关闭")}");
    }

    public string ApplyLogLevel(string level)
    {
        string tag = string.IsNullOrEmpty(level) ? "Info" : level;
        if (!string.Equals(Settings.LogLevel, tag, StringComparison.Ordinal))
        {
            Settings.LogLevel = tag;
            Settings.Save();
        }
        // 环境变量优先；这里只负责把「实际生效级别」如实告知用户
        RuntimeLog.ApplyConfig(tag);
        return RuntimeLog.MinLevel.ToString();
    }

    public void SetKeyboardLog(bool enabled)
    {
        if (Settings.KeyboardLogEnabled == enabled) return;
        Settings.KeyboardLogEnabled = enabled;
        Settings.Save();
        RuntimeLog.Info("Diagnostics", $"键盘事件日志（keyboard.log）已{(enabled ? "开启" : "关闭")}");
    }

    public void OpenLogFolder() => DiagnosticsService.OpenLogDirectory();

    public string ExportBundle() => DiagnosticsService.CreateBundle();
}

/// <summary>
/// 设置-工具页（[UI-2] #72 Stage 4d 第九批）：任务栏标题锁定 / MCP 服务器 / HTTP 服务器 /
/// 窗口使用时长统计 / 开机自启动 + 诊断区（日志级别、键盘事件日志、日志出口）。
/// <para>
/// 整改前这些控件的事件处理器散在 <c>SettingsWindow.xaml.cs</c>「工具 - 任务栏标题锁定」region
/// （该 region 里还混着通用页 / 快捷键页 / 左侧面板的处理器）与 <c>SettingsWindow.Diagnostics.cs</c> 分片里，
/// 初值写在跨全页的 <c>LoadCurrentSettings()</c> 中，零测试覆盖。
/// 现在：宿主能力经 <see cref="IToolsSettingsSeam"/> 注入替身（开关落盘 + 服务启停 + 状态查询 + 诊断导出），
/// 只保留「打开标题锁定挑选窗口」一个窗口钩子，可脱离 WPF、磁盘与服务单测。
/// </para>
/// </summary>
public sealed class ToolsSettingsViewModel : ViewModelBase
{
    private readonly IToolsSettingsSeam _seam;

    public ToolsSettingsViewModel(IToolsSettingsSeam? seam = null)
    {
        _seam = seam ?? new ToolsSettingsSeam();
        ApplyHttpPortCommand = new RelayCommand(ApplyHttpPort);
        ExportDiagnosticsCommand = new AsyncRelayCommand(ExportDiagnosticsAsync);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        OpenWsClientsCommand = new RelayCommand(() => OpenWsClientsRequested?.Invoke());
        OpenTitleLockPickerCommand = new RelayCommand(() => OpenTitleLockPicker?.Invoke());

        Load();
    }

    // ==================== 注入的窗口能力（由页面 code-behind 接线） ====================

    /// <summary>打开「任务栏标题锁定」规则挑选窗口</summary>
    public Action? OpenTitleLockPicker { get; set; }

    /// <summary>工具页「模块工具与悬浮窗」区（#708）：独立段 VM 持有跨领域引用，
    /// 本类仅组合（同 UI 领域，扇出零增长）；页面 code-behind 在段上接开窗钩子。</summary>
    public ModuleToolsSectionViewModel ModuleTools { get; } = new();

    // ==================== 五个开关 ====================

    private bool _titleLockEnabled;
    /// <summary>任务栏标题锁定</summary>
    public bool TitleLockEnabled
    {
        get => _titleLockEnabled;
        set
        {
            if (!SetProperty(ref _titleLockEnabled, value) || _suppress) return;
            _seam.TitleLockEnabled = value;
        }
    }

    private bool _mcpServerEnabled;
    /// <summary>MCP 服务器</summary>
    public bool McpServerEnabled
    {
        get => _mcpServerEnabled;
        set
        {
            if (!SetProperty(ref _mcpServerEnabled, value) || _suppress) return;
            _seam.McpServerEnabled = value;
        }
    }

    private bool _httpServerEnabled;
    /// <summary>HTTP 服务器</summary>
    public bool HttpServerEnabled
    {
        get => _httpServerEnabled;
        set
        {
            if (!SetProperty(ref _httpServerEnabled, value) || _suppress) return;
            _seam.HttpServerEnabled = value;
            RefreshHttpStatus();
        }
    }

    private bool _usageStatsEnabled;
    /// <summary>窗口使用时长统计</summary>
    public bool UsageStatsEnabled
    {
        get => _usageStatsEnabled;
        set
        {
            if (!SetProperty(ref _usageStatsEnabled, value) || _suppress) return;
            _seam.UsageStatsEnabled = value;
        }
    }

    private bool _autoStartEnabled;
    /// <summary>开机自启动</summary>
    public bool AutoStartEnabled
    {
        get => _autoStartEnabled;
        set
        {
            if (!SetProperty(ref _autoStartEnabled, value) || _suppress) return;
            _seam.AutoStartEnabled = value;
        }
    }

    // ==================== HTTP 服务端口与状态 ====================

    private string _httpPortText = "";
    /// <summary>端口输入框文本（提交时校验，非法值回退当前设置）</summary>
    public string HttpPortText
    {
        get => _httpPortText;
        set => SetProperty(ref _httpPortText, value);
    }

    private string _httpStatusText = "";
    /// <summary>HTTP 服务状态行</summary>
    public string HttpStatusText
    {
        get => _httpStatusText;
        private set => SetProperty(ref _httpStatusText, value);
    }

    /// <summary>提交端口输入：合法且变化则落盘（运行中会重启服务），非法则回退显示</summary>
    public void ApplyHttpPort()
    {
        if (_suppress) return;
        if (int.TryParse((HttpPortText ?? "").Trim(), out int port) && port > 0 && port <= 65535)
        {
            _seam.HttpServerPort = port;
            HttpPortText = _seam.HttpServerPort.ToString();
        }
        else
        {
            HttpPortText = _seam.HttpServerPort.ToString();
        }
        RefreshHttpStatus();
    }

    /// <summary>按当前设置与服务运行状态刷新状态行</summary>
    public void RefreshHttpStatus()
    {
        var (enabled, running, port) = _seam.HttpServerStatus;
        HttpStatusText = enabled
            ? running ? Lang.TF("settings.httpServerRunning", port) : Lang.T("settings.httpServerNotRunning")
            : Lang.T("common.stopped");
    }

    // ==================== 诊断区 ====================

    private string _logLevel = "Info";
    /// <summary>日志级别（Debug/Info/Warn/Error；选项用英文级别名，与 app.log 里的 [LEVEL] 标记一一对应）</summary>
    public string LogLevel
    {
        get => _logLevel;
        set
        {
            if (!SetProperty(ref _logLevel, value) || _suppress) return;
            string effective = _seam.ApplyLogLevel(value);
            DiagnosticsStatusText = Lang.TF("settings.diagnosticsLogLevelApplied", effective);
        }
    }

    private bool _keyboardLogEnabled;
    /// <summary>键盘事件日志（只记 VK 键名，不记输入内容）</summary>
    public bool KeyboardLogEnabled
    {
        get => _keyboardLogEnabled;
        set
        {
            if (!SetProperty(ref _keyboardLogEnabled, value) || _suppress) return;
            _seam.SetKeyboardLog(value);
        }
    }

    private bool _httpLogEnabled;
    /// <summary>网络请求日志（http.log；此前默认开启但无 UI 可关，#439 补齐）</summary>
    public bool HttpLogEnabled
    {
        get => _httpLogEnabled;
        set
        {
            if (!SetProperty(ref _httpLogEnabled, value) || _suppress) return;
            _seam.SetHttpLog(value);
        }
    }

    private string _diagnosticsStatusText = "";
    /// <summary>诊断区状态行（导出结果 / 失败原因 / 日志级别已生效）</summary>
    public string DiagnosticsStatusText
    {
        get => _diagnosticsStatusText;
        private set => SetProperty(ref _diagnosticsStatusText, value);
    }

    // ==================== 命令 ====================

    /// <summary>应用端口输入</summary>
    public RelayCommand ApplyHttpPortCommand { get; }

    /// <summary>打开「任务栏标题锁定」规则挑选窗口</summary>
    public RelayCommand OpenTitleLockPickerCommand { get; }

    /// <summary>导出诊断包（IO 在后台线程，期间命令自禁用防重复导出）</summary>
    public AsyncRelayCommand ExportDiagnosticsCommand { get; }

    /// <summary>打开日志目录</summary>
    public RelayCommand OpenLogFolderCommand { get; }

    /// <summary>打开 WebSocket 客户端查看窗（接线在 ToolsSettingsPage 代码后置，#440）</summary>
    public RelayCommand OpenWsClientsCommand { get; }

    public Action? OpenWsClientsRequested;

    /// <summary>打开日志目录（目录不存在则先建，避免点了没反应）</summary>
    public void OpenLogFolder()
    {
        try
        {
            _seam.OpenLogFolder();
        }
        catch (Exception ex)
        {
            SetDiagnosticsError(ex);
        }
    }

    /// <summary>导出诊断包</summary>
    public async Task ExportDiagnosticsAsync()
    {
        DiagnosticsStatusText = "";
        try
        {
            var path = await Task.Run(() => _seam.ExportBundle());
            DiagnosticsStatusText = Lang.TF("settings.diagnosticsExported", path);
        }
        catch (Exception ex)
        {
            SetDiagnosticsError(ex);
        }
    }

    private void SetDiagnosticsError(Exception ex)
    {
        RuntimeLog.Error("Diagnostics", ex);
        DiagnosticsStatusText = Lang.TF("settings.diagnosticsExportFailed", ex.Message);
    }

    // ==================== 加载 ====================

    private bool _suppress;

    /// <summary>切换到本页时调用：按当前设置与服务状态重读各控件</summary>
    public void OnPageShown() => Load();

    /// <summary>读取设置与服务状态（等价于整改前 LoadCurrentSettings 里属于本页的 8 行）</summary>
    public void Load()
    {
        _suppress = true;
        try
        {
            TitleLockEnabled = _seam.TitleLockEnabled;
            McpServerEnabled = _seam.McpServerEnabled;
            HttpServerEnabled = _seam.HttpServerEnabled;
            HttpPortText = _seam.HttpServerPort.ToString();
            UsageStatsEnabled = _seam.UsageStatsEnabled;
            AutoStartEnabled = _seam.AutoStartEnabled;

            var (level, keyboardLog, httpLog) = _seam.Diagnostics;
            LogLevel = NormalizeLevel(level);
            KeyboardLogEnabled = keyboardLog;
            HttpLogEnabled = httpLog;
        }
        finally
        {
            _suppress = false;
        }
        RefreshHttpStatus();
    }

    /// <summary>级别名规范化：不在四个已知级别里就回落 Info（与整改前 ParseLevel 同口径）</summary>
    private static string NormalizeLevel(string? level)
    {
        foreach (var candidate in new[] { "Debug", "Info", "Warn", "Error" })
        {
            if (string.Equals(candidate, level, StringComparison.OrdinalIgnoreCase)) return candidate;
        }
        return "Info";
    }
}
