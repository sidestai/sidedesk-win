namespace SideDesk.ViewModels;

/// <summary>
/// 设置-数据看板页的浏览器段（#439 补 UI）：自动拉起隐藏浏览器开关。
/// 巨类冻结（ADR-0011 只减不增）——新能力进 partial 分片，不回胀主文件。
/// </summary>
public sealed partial class ModulesSettingsViewModel
{

    private bool _autoLaunchHiddenBrowser;
    /// <summary>自动拉起隐藏浏览器（找不到匹配 tab 时；此前有运行时效果但无 UI，#439 补齐）</summary>
    public bool AutoLaunchHiddenBrowser
    {
        get => _autoLaunchHiddenBrowser;
        set
        {
            if (!SetProperty(ref _autoLaunchHiddenBrowser, value) || _suppress) return;
            _seam.EnableAutoLaunchHiddenBrowser = value;
            _seam.Save();
        }
    }
}
