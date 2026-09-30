using System.Diagnostics;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 插件宿主环境查询门面（DLL 插件的静态查询入口）。
/// <para>
/// 插件工程以 ProjectReference（Private=false + ExcludeAssets=runtime）引用宿主程序集，
/// 因此可直接 <c>using SideDesk.Services.Plugins;</c> 后静态访问本类：
/// 读取当前界面语言、主题、宿主版本等配置，并订阅 <see cref="Changed"/> 在语言/主题切换时重建 UI 或切换自带词典。
/// </para>
/// <para>
/// 典型用法（插件自带多语言词典时）：
/// <code>
/// var text = MyDict.TryGetValue(PluginHostInfo.Language, out var s) ? s : MyDict["en"];
/// PluginHostInfo.Changed += () => Dispatcher.BeginInvoke(RebuildUI); // 事件可能在非 UI 线程触发
/// </code>
/// </para>
/// <para>
/// 与 HTML 插件的对等能力：HTML 侧经模块页 <c>?theme=</c> / <c>?lang=</c> 参数与
/// <c>themeChanged</c> / <c>languageChanged</c> 事件下发（见 docs/html-plugin-spec.md 第 7 节），
/// 本门面是 DLL 插件侧的统一口径。
/// </para>
/// </summary>
public static class PluginHostInfo
{
    private static readonly string _hostVersion = ResolveHostVersion();

    /// <summary>
    /// 静态构造：挂接语言/主题两条变更链，统一经 <see cref="Changed"/> 对外广播（全进程仅订阅一次）。
    /// </summary>
    static PluginHostInfo()
    {
        Framework.Lang.Changed += () => Changed?.Invoke();
        App.ThemeChanged += () => Changed?.Invoke();
    }

    /// <summary>
    /// 当前生效的界面语言代码（zh-CN / en / zh-TW / ja / ko / de / es / fr / it / pl / ru / pt-BR / tr）。
    /// 设置项为「跟随系统」时返回按系统区域解析后的具体语言，插件可据此选择自带词典。
    /// </summary>
    public static string Language => Framework.Lang.Current;

    /// <summary>宿主已提供词典的语言代码列表（插件内置多语言时可用于交集判断/回落选择）</summary>
    public static IReadOnlyList<string> SupportedLanguages => Framework.Lang.SupportedLanguages;

    /// <summary>当前主题标识（"dark" / "light"，与 HTML 插件 ?theme= 参数、themeChanged 事件同源）</summary>
    public static string Theme => App.FrontendThemeParam;

    /// <summary>当前是否为浅色主题（等价于 Theme == "light"，含 System 模式与 JSON 自定义主题的解析结果）</summary>
    public static bool IsLightTheme => App.FrontendThemeParam == "light";

    /// <summary>宿主版本号（产品版本，如 1.5.2；取不到时回落程序集版本）</summary>
    public static string HostVersion => _hostVersion;

    /// <summary>
    /// 宿主配置变更事件（语言或主题切换时触发）。
    /// 可能在非 UI 线程触发：订阅方触碰 WPF UI 前须自行 Dispatcher 调度（与 Lang.Changed 约定一致）。
    /// </summary>
    public static event Action? Changed;

    /// <summary>宿主版本解析：优先文件产品版本（与设置页「关于」同源），失败回落程序集版本</summary>
    private static string ResolveHostVersion()
    {
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(Environment.ProcessPath ?? "");
            var productVersion = (fvi.ProductVersion ?? "").Split('+')[0];
            if (!string.IsNullOrEmpty(productVersion)) return productVersion;
            if (!string.IsNullOrEmpty(fvi.FileVersion)) return fvi.FileVersion;
        }
        catch { }
        return typeof(PluginHostInfo).Assembly.GetName().Version?.ToString() ?? "0.0.0";
    }
}
