using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.Services.Modules;
using SideDesk.Services.Plugins;

namespace SideDesk.ViewModels;

/// <summary>
/// 插件页数据行（[UI-2] #72 Stage 4d 第二批）。
/// <para>
/// 整改前这张卡片由 <c>RefreshPluginList</c> 命令式拼装（Border/DockPanel/CheckBox 手搭，
/// 附 4 处 <c>FindResource</c> 与字面字号、两个 lambda 闭包挂事件）；现在它是纯数据 +
/// 一个启用态属性，外观由 <c>Views/PluginsSettingsPage.xaml</c> 的 DataTemplate 决定。
/// </para>
/// </summary>
public sealed class PluginRowViewModel : ViewModelBase
{
    private bool _isEnabled;

    public PluginRowViewModel(PluginConfig config, bool isEnabled, bool hasSettingsPage)
    {
        Config = config;
        Id = config.Id;
        // 存量插件允许 emoji 图标（红线 #10：不新增 emoji 图标，存量按数据渲染）；空图标只显示名称
        IconLine = string.IsNullOrEmpty(config.Icon)
            ? config.DisplayName
            : config.Icon + " " + config.DisplayName;
        Meta = "v" + config.Version + "  |  " + config.Id + "  |  "
            + (string.IsNullOrEmpty(config.Author) ? Lang.T("settings.unknownAuthor") : config.Author);
        Description = config.DisplayDescription;
        HasSettingsPage = hasSettingsPage;
        var perms = config.Permissions ?? new List<string>();
        HasPermissions = perms.Count > 0;
        PermissionsLine = HasPermissions ? Lang.TF("settings.pluginPermissions", string.Join("、", perms)) : "";
        _isEnabled = isEnabled;
    }

    /// <summary>插件配置原件（删除、打开设置页时回传给宿主）</summary>
    public PluginConfig Config { get; }

    /// <summary>插件唯一标识（写禁用表用）</summary>
    public string Id { get; }

    /// <summary>主行：图标 + 显示名</summary>
    public string IconLine { get; }

    /// <summary>副行：版本 | 标识 | 作者</summary>
    public string Meta { get; }

    /// <summary>插件自述文案（可为空）</summary>
    public string Description { get; }

    /// <summary>是否有自述（决定自述行显示与否）</summary>
    public bool HasDescription => !string.IsNullOrEmpty(Description);

    /// <summary>是否提供 HTML 设置页（决定「设置」按钮显示与否）</summary>
    public bool HasSettingsPage { get; }

    /// <summary>是否声明了权限（决定权限徽标显示与否，#438）</summary>
    public bool HasPermissions { get; }

    /// <summary>权限徽标文案（已声明权限清单；空则整行不显示）</summary>
    public string PermissionsLine { get; }

    /// <summary>
    /// 启用状态：用户拨动开关时立刻写回禁用表并热重载插件（原 <c>PluginToggle_Changed</c> 的语义）。
    /// 加载列表时由构造参数赋值，不触发回调——否则每次进页面都会重载一遍插件。
    /// </summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (!SetProperty(ref _isEnabled, value)) return;
            EnabledChanged?.Invoke(this, value);
        }
    }

    /// <summary>开关变化回调，由页面 ViewModel 注入（不直接碰服务，保持本类可单测）</summary>
    internal Action<PluginRowViewModel, bool>? EnabledChanged { get; set; }
}

/// <summary>
/// 插件域接缝（[UI-2] #72 Stage 4d 第二批）：页面 ViewModel 不直接摸
/// <c>Composition.AppContainer.Resolve<PluginLoaderService>()</c> / <c>AppSettings</c> / <c>PluginMarketBridge</c>，
/// 单测替换成替身即可验证启停、删除、导入的分支；真实实现见 <see cref="PluginAdminSeam"/>。
/// </summary>
public interface IPluginAdminSeam
{
    /// <summary>扫描插件目录，列出全部插件配置</summary>
    List<PluginConfig> ScanAll();

    /// <summary>当前被禁用的插件 ID 集合</summary>
    HashSet<string> DisabledIds();

    /// <summary>改禁用表并热重载：卸载全部 + 按新禁用表重新加载</summary>
    void SetEnabled(string id, bool enabled);

    /// <summary>卸载单个插件实例（释放 DLL 文件锁）</summary>
    void Unload(string id);

    /// <summary>从禁用表移除（删除插件时顺带清理）</summary>
    void ForgetDisabled(string id);

    /// <summary>
    /// 删除插件全部数据（ADR-0032 卸载删文件语义）：per-plugin .db + 旧 JSON 数据文件。
    /// 只在「删除插件」时调用——重装同 ID（PluginInstallPipeline）保留数据是 feature。
    /// </summary>
    void DeletePluginData(string id);

    /// <summary>删除插件目录；失败时返回错误消息供提示</summary>
    (bool Ok, string? Error) DeleteFolder(string directory);

    /// <summary>导入本地 zip 插件包（解压校验/部署/热加载由桥服务异步完成）</summary>
    void InstallFromZip(string path);

    /// <summary>该插件是否提供有效的 HTML 设置页（决定卡片上的「设置」入口）</summary>
    bool HasSettingsPage(PluginConfig config);

    /// <summary>窥探本地 zip 声明的权限（#438：导入前确认用；无法读取返回空集）</summary>
    List<string> PeekZipPermissions(string path);
}

/// <summary>
/// 插件域接缝的真实实现：<see cref="PluginLoaderService"/> + <c>AppSettings.DisabledPlugins</c>
/// 的薄封装，行为与整改前的 <c>SettingsWindow</c> 分片完全一致。
/// </summary>
public sealed class PluginAdminSeam : IPluginAdminSeam
{
    // #334：构造注入 Settings，替代 App 壳静态定位.AppSettings 静态定位
    private readonly Settings _settings;
    public PluginAdminSeam(Settings settings) => _settings = settings;
    private Settings AppSettings => _settings;

    public List<PluginConfig> ScanAll() => Composition.AppContainer.Resolve<PluginLoaderService>().ScanAllPluginConfigs();

    public HashSet<string> DisabledIds() => AppSettings.DisabledPlugins;

    public void SetEnabled(string id, bool enabled)
    {
        var disabled = AppSettings.DisabledPlugins;
        if (enabled) disabled.Remove(id);
        else disabled.Add(id);
        AppSettings.Save();

        Composition.AppContainer.Resolve<PluginLoaderService>().UnloadAll();
        Composition.AppContainer.Resolve<PluginLoaderService>().LoadAllPlugins(disabled);
    }

    public void Unload(string id)
    {
        try { Composition.AppContainer.Resolve<PluginLoaderService>().UnloadPlugin(id); } catch { }
    }

    public void ForgetDisabled(string id)
    {
        if (!AppSettings.DisabledPlugins.Remove(id)) return;
        AppSettings.Save();
    }

    public void DeletePluginData(string id)
    {
        PluginDatabaseService.DeleteDatabase(id);
        HtmlPluginDataStore.DeleteFile(id);
    }

    public (bool Ok, string? Error) DeleteFolder(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public void InstallFromZip(string path) => PluginMarketBridge.InstallFromLocalZip(path);

    public bool HasSettingsPage(PluginConfig config)
        => string.Equals(config.Mode, "html", StringComparison.OrdinalIgnoreCase)
           && !string.IsNullOrEmpty(config.SettingsHtml)
           && !string.IsNullOrEmpty(config.SourceDirectory)
           && File.Exists(Path.Combine(config.SourceDirectory, config.SettingsHtml));

    public List<string> PeekZipPermissions(string path) => PluginInstallPipeline.PeekPermissions(path);
}

/// <summary>
/// 模块页数据行（#657 批 1）：一个已装第三方模块的展示面。
/// 与 <see cref="PluginRowViewModel"/> 同形——纯数据，外观由 DataTemplate 决定。
/// </summary>
public sealed class ModuleRowViewModel
{
    public ModuleRowViewModel(ModuleManifest manifest, string authStatus)
    {
        Manifest = manifest;
        Id = manifest.Id;
        Name = manifest.DisplayName;
        Meta = "v" + manifest.Version + "  |  " + manifest.Id + "  |  "
            + (string.IsNullOrEmpty(manifest.Author) ? Lang.T("settings.unknownAuthor") : manifest.Author);
        Description = manifest.DisplayDescription;
        HasDescription = !string.IsNullOrEmpty(Description);
        var caps = manifest.Capabilities ?? new List<string>();
        HasCapabilities = caps.Count > 0;
        CapabilitiesLine = HasCapabilities ? Lang.TF("settings.moduleCapabilities", string.Join("、", caps)) : "";
        AuthLine = Lang.TF("settings.moduleAuthPrefix", AuthText(authStatus));
        // 挂载形态行（#708）：安装期声明的呈现形态（卡片/后台/工具/悬浮）；
        // 未声明任何形态也如实展示「按需调用」而不是藏起来——插件页是用户核对装了什么的地方
        var kinds = manifest.MountKinds;
        HasMountsLine = true;
        MountsLine = kinds.Count == 0
            ? Lang.T("settings.moduleMountsOnDemand")
            : Lang.TF("settings.moduleMountsPrefix", string.Join("、", kinds.Select(ModuleMounts.DisplayName)));
    }

    /// <summary>模块清单原件（卸载时回传给宿主）</summary>
    public ModuleManifest Manifest { get; }

    /// <summary>模块 id</summary>
    public string Id { get; }

    /// <summary>显示名（按宿主语言解析）</summary>
    public string Name { get; }

    /// <summary>副行：版本 | 标识 | 作者</summary>
    public string Meta { get; }

    /// <summary>模块自述（可为空）</summary>
    public string Description { get; }

    /// <summary>是否有自述</summary>
    public bool HasDescription { get; }

    /// <summary>是否声明了能力族</summary>
    public bool HasCapabilities { get; }

    /// <summary>能力声明行</summary>
    public string CapabilitiesLine { get; }

    /// <summary>授权状态行（已授权 / 已拒绝 / 未决）</summary>
    public string AuthLine { get; }

    /// <summary>挂载形态行（#708；恒有值——未声明形态时展示「按需调用」）</summary>
    public string MountsLine { get; }

    /// <summary>是否展示挂载形态行（恒 true，留绑定点便于后续改为可隐藏）</summary>
    public bool HasMountsLine { get; }

    private static string AuthText(string status) => status switch
    {
        ModuleAuthorizationStore.ModuleGrant.Granted => Lang.T("settings.moduleAuthGranted"),
        ModuleAuthorizationStore.ModuleGrant.Denied => Lang.T("settings.moduleAuthDenied"),
        _ => Lang.T("settings.moduleAuthUndecided"),
    };
}

/// <summary>
/// 第三方模块域接缝（#657 批 1）：页面 ViewModel 不直接摸 <see cref="ModuleCatalog"/> /
/// <see cref="ModuleInstallService"/>，单测替换成替身即可验证导入/卸载分支。
/// </summary>
public interface IModuleAdminSeam
{
    /// <summary>扫描已装第三方模块</summary>
    IReadOnlyList<ModuleManifest> Scan();

    /// <summary>模块授权状态名（granted / denied / undecided）</summary>
    string AuthStatus(string moduleId);

    /// <summary>从本地 zip 导入（Ok=false 时 ErrorKey 为 i18n 键）</summary>
    (bool Ok, string ErrorKey, string? Detail) Import(string zipPath);

    /// <summary>卸载（删目录 + 抹除授权记账）</summary>
    bool Uninstall(string moduleId);
}

/// <summary>接缝的真实实现：<see cref="ModuleCatalog"/> + <see cref="ModuleInstallService"/> + <see cref="ModuleAuthorizationStore"/>。</summary>
public sealed class ModuleAdminSeam : IModuleAdminSeam
{
    private readonly ModuleCatalog _catalog = new();
    private readonly ModuleInstallService _install = new();

    public IReadOnlyList<ModuleManifest> Scan() => _catalog.Scan();

    public string AuthStatus(string moduleId) => ModuleAuthorizationStore.StatusOf(moduleId);

    public (bool Ok, string ErrorKey, string? Detail) Import(string zipPath)
    {
        var r = _install.Import(zipPath);
        return (r.Ok, r.ErrorKey, r.Detail);
    }

    public bool Uninstall(string moduleId) => _install.Uninstall(moduleId);
}

/// <summary>
/// 设置-插件页 ViewModel（[UI-2] #72 Stage 4d 第二批）：插件列表 + 启停 + 删除 + 本地导入 +
/// 插件市场/模块授权入口。/// <para>
/// 整改前这一页由 <c>SettingsWindow.xaml</c> 的 <c>pagePlugins</c> 段 + 插件管理 region
/// （~205 行命令式代码）实现，零测试覆盖；现在列表与流程在此，外观在
/// <c>Views/PluginsSettingsPage.xaml</c>，需要 owner 窗口或宿主窗口的四件事
/// （确认框、提示框、选文件、刷新主窗口面板）由 code-behind 注入。
/// </para>
/// </summary>
public sealed class PluginSettingsViewModel : ViewModelBase
{
    private readonly IPluginAdminSeam _seam;
    private readonly IModuleAdminSeam _moduleSeam;
    private string _emptyText = "";
    private string _moduleEmptyText = "";

    public PluginSettingsViewModel(IPluginAdminSeam? seam = null, IModuleAdminSeam? moduleSeam = null)
    {
        _seam = seam ?? new PluginAdminSeam(Composition.AppContainer.Resolve<Settings>());
        _moduleSeam = moduleSeam ?? new ModuleAdminSeam();

        Plugins = new();
        Modules = new();
        RefreshCommand = new RelayCommand(Load);
        ImportCommand = new RelayCommand(Import);
        ImportModuleCommand = new RelayCommand(ImportModule);
        UninstallModuleCommand = new RelayCommand(
            p => UninstallModule(p as ModuleRowViewModel),
            p => p is ModuleRowViewModel);
        OpenMarketCommand = new RelayCommand(() => OpenMarket?.Invoke());
        OpenModuleAuthCommand = new RelayCommand(() => OpenModuleAuth?.Invoke());
        DeleteCommand = new RelayCommand(
            p => Delete(p as PluginRowViewModel),
            p => p is PluginRowViewModel);
        OpenPluginSettingsCommand = new RelayCommand(
            p => { if (p is PluginRowViewModel row) OpenPluginSettings?.Invoke(row.Config); },
            p => p is PluginRowViewModel { HasSettingsPage: true });
    }

    /// <summary>插件行列表</summary>
    public System.Collections.ObjectModel.ObservableCollection<PluginRowViewModel> Plugins { get; }

    /// <summary>已装第三方模块行列表（#657 批 1）</summary>
    public System.Collections.ObjectModel.ObservableCollection<ModuleRowViewModel> Modules { get; }

    /// <summary>「暂无第三方模块」提示文案</summary>
    public string ModuleEmptyText
    {
        get => _moduleEmptyText;
        private set
        {
            if (SetProperty(ref _moduleEmptyText, value)) OnPropertyChanged(nameof(HasModuleEmptyText));
        }
    }

    /// <summary>是否有模块空态提示</summary>
    public bool HasModuleEmptyText => !string.IsNullOrEmpty(ModuleEmptyText);

    /// <summary>导入本地 zip 模块包</summary>
    public RelayCommand ImportModuleCommand { get; }

    /// <summary>卸载某行第三方模块（参数为 <see cref="ModuleRowViewModel"/>）</summary>
    public RelayCommand UninstallModuleCommand { get; }

    /// <summary>「插件目录为空」提示文案</summary>
    public string EmptyText
    {
        get => _emptyText;
        private set
        {
            if (SetProperty(ref _emptyText, value)) OnPropertyChanged(nameof(HasEmptyText));
        }
    }

    /// <summary>是否有空态提示</summary>
    public bool HasEmptyText => !string.IsNullOrEmpty(EmptyText);

    /// <summary>刷新列表</summary>
    public RelayCommand RefreshCommand { get; }

    /// <summary>导入本地 zip 插件包</summary>
    public RelayCommand ImportCommand { get; }

    /// <summary>打开插件市场</summary>
    public RelayCommand OpenMarketCommand { get; }

    /// <summary>打开模块授权窗口（#214 / ADR-0019）</summary>
    public RelayCommand OpenModuleAuthCommand { get; }

    /// <summary>删除某行插件（参数为 <see cref="PluginRowViewModel"/>）</summary>
    public RelayCommand DeleteCommand { get; }

    /// <summary>打开某行插件的 HTML 设置页（仅 <see cref="PluginRowViewModel.HasSettingsPage"/> 时可用）</summary>
    public RelayCommand OpenPluginSettingsCommand { get; }

    /// <summary>删除确认框；未注入时视为已确认</summary>
    public Func<string, string, bool>? ConfirmDelete { get; set; }

    /// <summary>导入权限确认框（#438）；未注入时视为已确认（与 <see cref="ConfirmDelete"/> 同口径）</summary>
    public Func<string, string, bool>? ConfirmImport { get; set; }

    /// <summary>提示框（注入 <c>(title, message)</c>）</summary>
    public Action<string, string>? ShowMessage { get; set; }

    /// <summary>选本地插件包；返回 null 表示用户取消</summary>
    public Func<string?>? PickZipFile { get; set; }

    /// <summary>打开插件市场（宿主窗口无 owner 要求，故为普通动作）</summary>
    public Action? OpenMarket { get; set; }

    /// <summary>打开模块授权窗口</summary>
    public Action? OpenModuleAuth { get; set; }

    /// <summary>打开插件设置窗口（参数为插件配置）</summary>
    public Action<PluginConfig>? OpenPluginSettings { get; set; }

    /// <summary>插件启停/删除后重渲染所有主窗口的原生面板</summary>
    public Action? RefreshHostPanels { get; set; }

    /// <summary>导航到本页时调用（读列表 + 建行）</summary>
    public void OnPageShown() => Load();

    /// <summary>读插件目录 + 禁用表，重建列表；无插件时给出空态提示</summary>
    public void Load()
    {
        var configs = _seam.ScanAll();
        var disabled = _seam.DisabledIds();

        Plugins.Clear();
        foreach (var cfg in configs)
        {
            var row = new PluginRowViewModel(cfg, !disabled.Contains(cfg.Id), _seam.HasSettingsPage(cfg));
            row.EnabledChanged = OnRowEnabledChanged;
            Plugins.Add(row);
        }

        EmptyText = Plugins.Count == 0 ? Lang.T("settings.pluginDirEmpty") : "";
        LoadModules();
    }

    /// <summary>读已装第三方模块目录，重建列表；无模块时给出空态提示。</summary>
    public void LoadModules()
    {
        Modules.Clear();
        foreach (var m in _moduleSeam.Scan())
            Modules.Add(new ModuleRowViewModel(m, _moduleSeam.AuthStatus(m.Id)));
        ModuleEmptyText = Modules.Count == 0 ? Lang.T("settings.moduleDirEmpty") : "";
    }

    /// <summary>导入本地 zip 模块包：选文件 → 导入 → 提示结果（失败按 i18n 键 + 详情）→ 重读列表。</summary>
    public void ImportModule()
    {
        var path = PickZipFile?.Invoke();
        if (string.IsNullOrEmpty(path)) return;

        var (ok, errorKey, detail) = _moduleSeam.Import(path);
        if (ok)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"),
                Lang.TF("settings.moduleImportOk", Path.GetFileNameWithoutExtension(path)));
        }
        else
        {
            var detailText = string.IsNullOrEmpty(detail) ? "" : $"（{detail}）";
            ShowMessage?.Invoke(Lang.T("common.notice"),
                Lang.TF("settings.moduleImportFailed", Lang.T(errorKey) + detailText));
        }
        LoadModules();
    }

    /// <summary>卸载模块：确认 → 删目录 + 抹授权 → 提示 → 重读列表。</summary>
    public void UninstallModule(ModuleRowViewModel? row)
    {
        if (row == null) return;

        var message = Lang.TF("settings.moduleUninstallConfirm", row.Name);
        if (ConfirmDelete is { } confirm && !confirm(message, Lang.T("settings.moduleUninstallHint"))) return;

        if (!_moduleSeam.Uninstall(row.Id))
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("common.deletionFailed"));
            return;
        }
        ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.moduleUninstalled"));
        LoadModules();
    }

    /// <summary>导入本地 zip：选文件 → 窥探声明权限并确认（#438，与市场安装同口径）→ 安装</summary>
    public void Import()
    {
        var path = PickZipFile?.Invoke();
        if (string.IsNullOrEmpty(path)) return;

        // #438：本地导入此前无权限确认——先读 zip 的 plugin.json 权限，非空则与市场安装同一套确认文案
        var perms = _seam.PeekZipPermissions(path);
        if (perms.Count > 0)
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            var msg = Lang.TF("market.permissionsConfirmBody", name, string.Join("、", perms));
            if (ConfirmImport?.Invoke(msg, Lang.T("market.permissionsConfirmTitle")) != true) return;
        }
        _seam.InstallFromZip(path);
    }

    /// <summary>删除插件：确认 → 卸载实例 → 清禁用表 → 删目录失败即提示 → 重读列表</summary>
    public void Delete(PluginRowViewModel? row)
    {
        if (row == null) return;

        var message = Lang.TF("settings.deletePluginConfirm", row.Config.Name);
        var title = Lang.T("settings.deletePlugin");
        if (ConfirmDelete is { } confirm && !confirm(message, title)) return;

        _seam.Unload(row.Id);
        _seam.ForgetDisabled(row.Id);
        // ADR-0032：卸载删文件——数据随插件目录一起消失（此前只删目录，数据残留）
        _seam.DeletePluginData(row.Id);

        var directory = row.Config.SourceDirectory;
        if (!string.IsNullOrEmpty(directory))
        {
            var (ok, error) = _seam.DeleteFolder(directory);
            if (!ok)
            {
                ShowMessage?.Invoke(
                    Lang.T("common.deletionFailed"),
                    Lang.TF("settings.deletePluginFolderFailed", error ?? ""));
            }
        }

        Load();
        RefreshHostPanels?.Invoke();
    }

    /// <summary>开关变化：写回禁用表并热重载插件，然后重渲染所有主窗口面板</summary>
    private void OnRowEnabledChanged(PluginRowViewModel row, bool enabled)
    {
        _seam.SetEnabled(row.Id, enabled);
        RefreshHostPanels?.Invoke();
    }
}
