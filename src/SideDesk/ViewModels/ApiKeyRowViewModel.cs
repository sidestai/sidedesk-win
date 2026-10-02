using System.Collections.Generic;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 开发者页密钥列表里的一行（#72 Stage 4d）。
/// <para>
/// 整改前这行由 <c>BuildApiKeyRow</c> 命令式拼装（TextBlock/Button/DockPanel 手搭，
/// 附 4 处 <c>FindResource</c> 与字面字号）；现在它是纯数据 + 一个复制态标志，
/// 外观由 <c>Views/DeveloperSettingsPage.xaml</c> 的 DataTemplate 决定。
/// </para>
/// </summary>
public sealed class ApiKeyRowViewModel : ViewModelBase
{
    private bool _isCorpCodeCopied;

    public ApiKeyRowViewModel(ApiKeyInfo key)
    {
        Id = key.Id;
        Title = $"{key.Name}  {key.Prefix}••••••••";
        CorpCode = key.CorpCode ?? "";
        Subtitle = BuildSubtitle(key);
    }

    /// <summary>密钥 ID（删除时回传后端）</summary>
    public int Id { get; }

    /// <summary>主行：备注名 + 密钥前缀（完整密钥后端只存哈希，列表拿不到）</summary>
    public string Title { get; }

    /// <summary>副行：归属 / 作用范围 / 有效期 / 最近使用</summary>
    public string Subtitle { get; }

    /// <summary>团队 ID 密文（外部程序调接口时传此值）；个人密钥为空</summary>
    public string CorpCode { get; }

    /// <summary>是否有团队密文行（决定该行显示与否）</summary>
    public bool HasCorpCode => !string.IsNullOrEmpty(CorpCode);

    /// <summary>刚复制过密文：XAML 据此把文案切成「已复制」，1.2 秒后复位</summary>
    public bool IsCorpCodeCopied
    {
        get => _isCorpCodeCopied;
        set => SetProperty(ref _isCorpCodeCopied, value);
    }

    /// <summary>副行文案：团队名由后端 list 接口直接带出（客户端侧团队 ID 是密文，本地无法反解）</summary>
    private static string BuildSubtitle(ApiKeyInfo key)
    {
        var parts = new List<string>
        {
            key.CorpId != null
                ? (!string.IsNullOrEmpty(key.CorpName)
                    ? Lang.T("common.team") + "：" + key.CorpName
                    : Lang.T("common.team") + " #" + key.CorpId)
                : Lang.T("common.personal"),
        };
        if (!string.IsNullOrEmpty(key.Scope)) parts.Add(key.Scope);
        parts.Add(key.ExpiresAt != null
            ? $"{Lang.T("settings.apiKey.expires")} {key.ExpiresAt:yyyy-MM-dd}"
            : Lang.T("settings.apiKey.neverExpires"));
        parts.Add(key.LastUsedAt != null
            ? $"{Lang.T("settings.apiKey.lastUsed")} {key.LastUsedAt:yyyy-MM-dd HH:mm}"
            : Lang.T("settings.apiKey.neverUsed"));
        return string.Join(" · ", parts);
    }
}
