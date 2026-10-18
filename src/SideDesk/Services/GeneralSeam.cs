using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;

namespace SideDesk.Services;

/// <summary>一个显示器的停靠配置快照（只读值，供 VM 渲染停靠卡片）</summary>
public sealed record MonitorDockState(
    int Index,
    bool IsPrimary,
    int PixelWidth,
    int PixelHeight,
    string Layout,
    int LeftWidth,
    int RightWidth,
    int LeftHoverWidth,
    int RightHoverWidth,
    bool LeftHoverEnabled,
    bool RightHoverEnabled);

/// <summary>虚拟桌面的下拉项（Id + 显示名）</summary>
public sealed record DesktopOption(Guid Id, string Name);

/// <summary>
/// 通用页（设置-通用）的宿主能力（默认实现走 AppSettings / App / Settings；单测注入替身）。
/// <para>
/// 整改前这些调用直接写在 <c>SettingsWindow.xaml.cs</c> 里：虚拟桌面与停靠配置读写 <c>App</c> 与
/// <c>Settings</c>（每显示器一张卡片靠命令式搭建）、语言切换调 <c>Lang.Apply</c> 并联动外观页、
/// MCP 配置状态与下载走 <c>McpToolRegistryService</c>、悬浮提示开关要通知所有主窗口。
/// </para>
/// </summary>
public interface IGeneralSeam
{
    // ---------- 通用设置 ----------

    /// <summary>启用「每个虚拟桌面独立配置」</summary>
    bool EnablePerVirtualDesktop { get; set; }

    /// <summary>软件渲染模式（禁用 GPU 加速，重启后生效）</summary>
    bool ForceSoftwareRendering { get; set; }

    /// <summary>AI 对话模式："web" / "client" / "auto"</summary>
    string AiChatMode { get; set; }

    /// <summary>Agent 模式默认引擎 id（#363；空 = 未选择，AI 对话框首次选择后记住）</summary>
    string AgentEngine { get; set; }

    /// <summary>界面语言（"auto" 或 zh-CN / en …）</summary>
    string Language { get; set; }

    /// <summary>显示 AI 推荐提示窗（全局根级项）</summary>
    bool FloatingContextEnabled { get; set; }

    /// <summary>落盘当前设置</summary>
    void Save();

    // ---------- 虚拟桌面 ----------

    /// <summary>虚拟桌面 API 是否可用</summary>
    bool IsVirtualDesktopAvailable { get; }

    /// <summary>当前所处虚拟桌面 Id</summary>
    Guid CurrentDesktopId { get; }

    /// <summary>全部虚拟桌面（Id + 显示名，按系统顺序）</summary>
    IReadOnlyList<DesktopOption> Desktops { get; }

    // ---------- 停靠配置（每显示器一张卡片） ----------

    /// <summary>读取全部显示器的停靠配置（含兜底：枚举不到显示器时给一张主屏）</summary>
    IReadOnlyList<MonitorDockState> LoadMonitors();

    /// <summary>切换某显示器的停靠布局（"none" / "left" / "right" / "both"），会清临时覆盖并立即应用布局</summary>
    void ApplyLayout(int monitorIndex, string layout);

    /// <summary>提交某显示器左侧栏宽度</summary>
    void ApplyPanelWidth(int monitorIndex, bool left, int width);

    /// <summary>切换某显示器侧栏的浮动展开开关</summary>
    void ApplyHoverEnabled(int monitorIndex, bool left, bool enabled);

    /// <summary>提交某显示器侧栏的浮动展开宽度</summary>
    void ApplyHoverWidth(int monitorIndex, bool left, int width);

    // ---------- MCP 工具配置 ----------

    /// <summary>生成 MCP 配置状态文本（下载时间 / 版本 / 来源 / 登录态后缀）</summary>
    string McpStatusText();

    /// <summary>从服务端下载 MCP 工具配置更新</summary>
    Task<(bool ok, string msg)> DownloadMcpPresetAsync();

    // ---------- 宿主动作 ----------

    /// <summary>应用界面语言（<c>Lang.Apply</c>）</summary>
    void ApplyLanguage(string tag);

    /// <summary>通知所有主窗口即时应用「AI 推荐提示窗」开关</summary>
    void NotifyFloatingContextChanged(bool enabled);
}

/// <summary>seam 的真实实现：AppSettings / App / Settings / McpToolRegistryService 直通。</summary>
internal sealed class GeneralSeam : IGeneralSeam
{
    private static App? Host => System.Windows.Application.Current as App;

    private static SideDesk.Settings S => Host!.AppSettings;

    public bool EnablePerVirtualDesktop
    {
        get => S.EnablePerVirtualDesktop;
        set => S.EnablePerVirtualDesktop = value;
    }

    public bool ForceSoftwareRendering
    {
        get => S.ForceSoftwareRendering;
        set => S.ForceSoftwareRendering = value;
    }

    public string AiChatMode
    {
        get => S.AIChatMode ?? "auto";
        set => S.AIChatMode = value;
    }

    public string AgentEngine
    {
        get => S.AgentEngine ?? "";
        set => S.AgentEngine = value;
    }

    public string Language
    {
        get => string.IsNullOrEmpty(S.Language) ? "auto" : S.Language;
        set => S.Language = value;
    }

    public bool FloatingContextEnabled
    {
        get => AppSettings.Instance.FloatingContextEnabled;
        set => AppSettings.Instance.FloatingContextEnabled = value;
    }

    public void Save()
    {
        S.Save();
        AppSettings.Instance.Save();
    }

    public bool IsVirtualDesktopAvailable => Host?.VirtualDesktop is { IsAvailable: true };

    public Guid CurrentDesktopId => Host?.GetCurrentDesktopId() ?? Guid.Empty;

    public IReadOnlyList<DesktopOption> Desktops
    {
        get
        {
            var list = new List<DesktopOption>();
            var vd = Host?.VirtualDesktop;
            if (vd == null || !vd.IsAvailable) return list;
            var ids = vd.GetAllDesktopIds();
            for (int i = 0; i < ids.Count; i++)
            {
                var id = ids[i];
                // 尝试从 profile 获取自定义名称，否则使用默认名称
                var profile = S.GetDesktopProfile(id, createIfMissing: false);
                string name = !string.IsNullOrEmpty(profile.DesktopName)
                    ? profile.DesktopName
                    : Lang.TF("settings.desktopLabel", i + 1);
                list.Add(new DesktopOption(id, name));
            }
            return list;
        }
    }

    public IReadOnlyList<MonitorDockState> LoadMonitors()
    {
        var monitors = MonitorEnumerator.GetMonitorsPrimaryFirst();
        if (monitors.Count == 0)
            monitors.Add(new MonitorDisplayInfo { IsPrimary = true, PixelWidth = 0, PixelHeight = 0 });

        var list = new List<MonitorDockState>(monitors.Count);
        for (int i = 0; i < monitors.Count; i++)
        {
            var mon = monitors[i];
            var cfg = ResolveMonitorConfig(i);
            list.Add(new MonitorDockState(
                i, mon.IsPrimary, mon.PixelWidth, mon.PixelHeight,
                cfg.Layout switch
                {
                    LayoutMode.Left => "left",
                    LayoutMode.Right => "right",
                    LayoutMode.Both => "both",
                    _ => "none",
                },
                cfg.LeftPanelWidth, cfg.RightPanelWidth,
                cfg.LeftHoverWidth, cfg.RightHoverWidth,
                cfg.LeftHoverEnabled, cfg.RightHoverEnabled));
        }
        return list;
    }

    /// <summary>根据当前编辑上下文取某显示器的停靠配置（与整改前 <c>ResolveMonitorConfig</c> 同口径）</summary>
    private static MonitorDockSettings ResolveMonitorConfig(int monitorIndex)
    {
        var app = Host;
        if (app == null) return S.GetMonitor(monitorIndex);
        if (app.AppSettings.EnablePerVirtualDesktop && _selectedDesktopId != Guid.Empty)
            return app.AppSettings.GetMonitorForDesktop(_selectedDesktopId, monitorIndex);
        return app.AppSettings.GetMonitor(monitorIndex);
    }

    /// <summary>当前编辑的虚拟桌面（由页面在切换桌面下拉时写入）</summary>
    private static Guid _selectedDesktopId = Guid.Empty;

    /// <summary>设置当前编辑的虚拟桌面（页面进入 / 切换桌面下拉时调用）</summary>
    public static void SetSelectedDesktop(Guid id) => _selectedDesktopId = id;

    public void ApplyLayout(int monitorIndex, string layout)
    {
        var app = Host;
        if (app == null) return;
        var mode = layout switch
        {
            "left" => LayoutMode.Left,
            "right" => LayoutMode.Right,
            "both" => LayoutMode.Both,
            _ => LayoutMode.None,
        };
        var cfg = ResolveMonitorConfig(monitorIndex);
        if (mode == cfg.Layout) return;

        // 用户显式调整停靠：清除临时显示配置；选「不停靠」时抑制后续自动临时显示，
        // 避免刚关掉临时侧边栏又被重算逻辑重新弹出
        app.ClearTemporaryMonitorOverride(suppress: mode == LayoutMode.None);
        cfg.Layout = mode;
        app.AppSettings.Save();
        app.ApplyLayout(save: true);
    }

    public void ApplyPanelWidth(int monitorIndex, bool left, int width)
    {
        var cfg = ResolveMonitorConfig(monitorIndex);
        if (left) cfg.LeftPanelWidth = width;
        else cfg.RightPanelWidth = width;
        S.Save();
        Host?.ApplyPanelWidths();
    }

    public void ApplyHoverEnabled(int monitorIndex, bool left, bool enabled)
    {
        var cfg = ResolveMonitorConfig(monitorIndex);
        if (left) cfg.LeftHoverEnabled = enabled;
        else cfg.RightHoverEnabled = enabled;
        S.Save();
        Host?.ReloadHoverSettings();
    }

    public void ApplyHoverWidth(int monitorIndex, bool left, int width)
    {
        var cfg = ResolveMonitorConfig(monitorIndex);
        if (left) cfg.LeftHoverWidth = width;
        else cfg.RightHoverWidth = width;
        S.Save();
        Host?.ReloadHoverSettings();
    }

    public string McpStatusText()
    {
        var reg = Composition.AppContainer.Resolve<Services.McpToolRegistryService>();
        var fileTime = Services.McpToolRegistryService.GetLocalPresetFileTime();
        if (!fileTime.HasValue)
            return Lang.T("settings.mcpToolNotDownloadedHint");

        // 注册表尚未加载过时（刚启动）直接从文件读版本
        int version = reg.PresetVersion;
        string updatedAt = reg.PresetUpdatedAt;
        if (version == 0)
        {
            try
            {
                var root = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(
                    System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "SideDesk", "mcp-tools-preset.json")));
                version = root.Value<int?>("version") ?? 0;
                updatedAt = root.Value<string>("updatedAt") ?? "";
            }
            catch
            {
                // 本地文件损坏时保持 0（与整改前一致）
            }
        }

        string status = Lang.TF("settings.downloadedVConfigUpdated", version, updatedAt, fileTime);
        status += string.IsNullOrEmpty(S.AccountToken)
            ? Lang.T("settings.mcpLoggedOutStatusSuffix")
            : Lang.T("settings.mcpLoggedInStatusSuffix");
        return status;
    }

    public Task<(bool ok, string msg)> DownloadMcpPresetAsync()
        => Composition.AppContainer.Resolve<Services.McpToolRegistryService>().DownloadPresetAsync();

    public void ApplyLanguage(string tag) => Lang.Apply(tag);

    public void NotifyFloatingContextChanged(bool enabled)
    {
        try
        {
            // 通知所有主窗口即时生效（双侧布局下可能存在多个实例）
            foreach (System.Windows.Window w in System.Windows.Application.Current.Windows)
                if (w is SideDesk.MainWindow mw) mw.ApplyFloatingContextEnabled(enabled);
        }
        catch (Exception ex)
        {
            RuntimeLog.Debug($"[Settings] floating context window toggle error: {ex.Message}");
        }
    }
}
