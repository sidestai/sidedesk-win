using System;

namespace SideDesk.Services;

/// <summary>
/// 便签超链接的「打开方式」元数据：用哪个浏览器 / 哪个 Profile 打开（issue #456）。
/// 承载在 Markdown 链接标题里（<c>[文字](url "sdlink=&lt;browserId&gt;|&lt;profileId&gt;")</c>）——
/// 存储仍是纯 Markdown，默认浏览器（两者皆空）时不写标题，与存量普通链接完全向后兼容。
/// Id 取自 <see cref="Models.ProgramRegistryManager"/>（GUID "N" 格式，无空白/引号等特殊字符，免转义）。
/// </summary>
internal sealed record StickyLinkMeta(string? BrowserId, string? ProfileId)
{
    /// <summary>链接标题前缀；仅本仓库便签超链接使用，普通链接标题不会命中此前缀。</summary>
    public const string TitlePrefix = "sdlink=";

    /// <summary>两者皆空 → 走系统默认浏览器，不写标题。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(BrowserId) && string.IsNullOrEmpty(ProfileId);

    /// <summary>从链接标题解析：非本前缀 / null / 解析后为空 → 返回 null（视作普通链接）。</summary>
    public static StickyLinkMeta? FromTitle(string? title)
    {
        if (string.IsNullOrEmpty(title) || !title.StartsWith(TitlePrefix, StringComparison.Ordinal)) return null;
        var rest = title.Substring(TitlePrefix.Length);
        var sep = rest.IndexOf('|');
        var browser = sep < 0 ? rest : rest.Substring(0, sep);
        var profile = sep < 0 ? string.Empty : rest.Substring(sep + 1);
        var meta = new StickyLinkMeta(EmptyToNull(browser), EmptyToNull(profile));
        return meta.IsEmpty ? null : meta;
    }

    /// <summary>写回链接标题；<see cref="IsEmpty"/> 时返回 null，调用方据此省略整段标题。</summary>
    public string? ToTitle() => IsEmpty ? null : TitlePrefix + (BrowserId ?? string.Empty) + "|" + (ProfileId ?? string.Empty);

    private static string? EmptyToNull(string s) => string.IsNullOrEmpty(s) ? null : s;
}
