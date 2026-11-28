using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.Services;

/// <summary>
/// 内置「微屏云盘」文件的空间归属判定（#790）。
///
/// <para><b>为什么单独成类</b>：<c>NativeModePanel</c> 是 ADR-0011 冻结的巨型类，只减不增——
/// 判定逻辑（含失配兜底、文案提示）留在那里会把行数和 MessageBox 计数一起顶上去。</para>
///
/// <para><b>为什么需要兜底</b>：旧版本的内置空间 Id 是运行时 <c>Guid.NewGuid()</c>，迁移/重装后
/// 会变；文件区里早先导入的云文件存着旧 Id，精确匹配必然失败，于是点击落进静默分支、毫无反应。
/// 判定因此分两步：先按 Id 精确匹配，失配再按「名称是内置微屏云盘」认一次。</para>
/// </summary>
internal static class CloudFileResolver
{
    /// <summary>内置微屏云盘的显示名（与 <see cref="CloudSpaceService"/> 的预设一致）。</summary>
    private const string BuiltinSpaceName = "微屏云盘";

    /// <summary>该文件是否属于内置微屏云盘（即：可用预签名直链下载并打开）。</summary>
    internal static bool IsBuiltinCloudFile(FileAreaItem item)
        => IsBuiltinCloudFile(item, CloudSpaceServiceInstance());

    /// <summary>纯函数版本（便于单测注入空间列表）。</summary>
    internal static bool IsBuiltinCloudFile(FileAreaItem item, IReadOnlyList<CloudSpace> spaces)
    {
        if (item == null || string.IsNullOrEmpty(item.CloudFileId)) return false;
        var space = string.IsNullOrEmpty(item.CloudSpaceId)
            ? null
            : FindById(spaces, item.CloudSpaceId);
        space ??= item.CloudSpaceName == BuiltinSpaceName ? FindBuiltin(spaces) : null;
        return space is { IsBuiltin: true };
    }

    private static CloudSpace? FindById(IReadOnlyList<CloudSpace> spaces, string id)
    {
        foreach (var s in spaces) if (s.Id == id) return s;
        return null;
    }

    private static CloudSpace? FindBuiltin(IReadOnlyList<CloudSpace> spaces)
    {
        foreach (var s in spaces) if (s.IsBuiltin) return s;
        return null;
    }

    private static IReadOnlyList<CloudSpace> CloudSpaceServiceInstance()
        => Composition.AppContainer.Resolve<CloudSpaceService>().GetAll();

    /// <summary>
    /// 「复制链接」的实际取值（#790）：云文件的 <c>Path</c> 是内部对象键
    /// （如 <c>cloud-drive/123/xxx.png</c>），既打不开也泄露内部结构，**不能**当链接复制。
    /// 只有 http(s) 真链才复制；其余返回 null，由调用方给「没有可复制链接」的提示。
    /// </summary>
    internal static string? ShareableLinkOrNull(FileAreaItem item)
    {
        if (item == null) return null;
        var url = item.CloudUrl;
        if (string.IsNullOrEmpty(url)) return null;
        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? url
            : null;
    }

    /// <summary>
    /// 复制「云空间链接」到剪贴板（#790）：云文件的 <c>Path</c> 是内部对象键，不能当链接复制。
    /// 只有 http(s) 真链才复制；否则给出「没有可复制链接」的明确提示，而不是静默复制一个裸键。
    /// </summary>
    internal static void CopyLinkOrNotify(FileAreaItem item)
    {
        var link = ShareableLinkOrNull(item);
        if (link != null)
        {
            try { System.Windows.Clipboard.SetText(link); }
            catch (Exception) { }   // 静默: 剪贴板被其他进程占用——复制失败不阻断菜单操作
            return;
        }
        System.Windows.MessageBox.Show(
            SideDesk.Framework.Lang.T("nativePanel.copyLinkUnavailable"),
            SideDesk.Framework.Lang.T("common.notice"),
            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }
}
