using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>云空间域（默认实现转发三个静态管理器；单测注入替身，避免碰 SQLite 与 DPAPI）</summary>
public interface ICloudSpaceStore
{
    IReadOnlyList<CloudSpace> Spaces { get; }

    string DisplayName(CloudSpace space);
    string DisplayUrl(CloudSpace space);
    void AddSpace(CloudSpace space);
    void UpdateSpace(CloudSpace space);
    void DeleteSpace(string id);

    WebDavSource? FindWebDav(string id);
    void AddWebDav(WebDavSource source);
    void UpdateWebDav(WebDavSource source);
    void DeleteWebDav(string id);
    string EncryptWebDavPassword(string plain);

    S3Source? FindS3(string id);
    void AddS3(S3Source source);
    void UpdateS3(S3Source source);
    void DeleteS3(string id);
    string EncryptS3Secret(string plain);
}

/// <summary>seam 的真实实现：转发 <see cref="Services.CloudSpaceService"/> 与两个存储源管理器。</summary>
internal sealed class CloudSpaceStore : ICloudSpaceStore
{
    public IReadOnlyList<CloudSpace> Spaces => Composition.AppContainer.Resolve<CloudSpaceService>().GetAll();

    public string DisplayName(CloudSpace space) => Composition.AppContainer.Resolve<CloudSpaceService>().GetDisplayName(space);

    public string DisplayUrl(CloudSpace space) => Composition.AppContainer.Resolve<CloudSpaceService>().GetDisplayUrl(space);

    public void AddSpace(CloudSpace space) => Composition.AppContainer.Resolve<CloudSpaceService>().Add(space);

    public void UpdateSpace(CloudSpace space) => Composition.AppContainer.Resolve<CloudSpaceService>().Update(space);

    public void DeleteSpace(string id) => Composition.AppContainer.Resolve<CloudSpaceService>().Delete(id);

    public WebDavSource? FindWebDav(string id) => Composition.AppContainer.Resolve<WebDavSourceService>().Find(id);

    public void AddWebDav(WebDavSource source) => Composition.AppContainer.Resolve<WebDavSourceService>().Add(source);

    public void UpdateWebDav(WebDavSource source) => Composition.AppContainer.Resolve<WebDavSourceService>().Update(source);

    public void DeleteWebDav(string id) => Composition.AppContainer.Resolve<WebDavSourceService>().Delete(id);

    public string EncryptWebDavPassword(string plain) => WebDavSourceService.Encrypt(plain);

    public S3Source? FindS3(string id) => Composition.AppContainer.Resolve<S3SourceService>().Find(id);

    public void AddS3(S3Source source) => Composition.AppContainer.Resolve<S3SourceService>().Add(source);

    public void UpdateS3(S3Source source) => Composition.AppContainer.Resolve<S3SourceService>().Update(source);

    public void DeleteS3(string id) => Composition.AppContainer.Resolve<S3SourceService>().Delete(id);

    public string EncryptS3Secret(string plain) => S3SourceService.Encrypt(plain);
}

/// <summary>
/// 设置-云空间页（[UI-2] #72 Stage 4d 第七批）：云空间列表 + 打开 / 编辑 / 删除。
/// <para>
/// 整改前这一页是 <c>SettingsWindow.xaml.cs</c> 的 <c>RefreshCloudSpaceList()</c>（214 行命令式行构建：
/// 内置 / S3 / WebDAV / 纯网址四种分支各建一套按钮、删除确认直接调 <c>MessageBox.Show</c>）
/// 加 <c>AddCloudSpace_Click</c>（弹「WebDAV / Amazon S3」右键菜单）。
/// 现在：列表与命令在本类，域经 <see cref="ICloudSpaceStore"/> 注入替身，
/// 打开各类窗口 / 外部链接 / 删除确认全部经钩子注入，可脱离 WPF 与真实存储单测。
/// 两个编辑器窗口（WebDAV / S3）由页面的 code-behind 打开，字段与保存流程在
/// <see cref="CloudSpaceEditViewModel"/> 与 <see cref="S3SourceEditViewModel"/>。
/// </para>
/// </summary>
public sealed class CloudSpaceSettingsViewModel : ViewModelBase
{
    private static App? Host => System.Windows.Application.Current as App;

    private readonly ICloudSpaceStore _store;
    private readonly Func<(string? Id, string? Name)> _currentCorp;

    public CloudSpaceSettingsViewModel(
        ICloudSpaceStore? store = null,
        Func<(string? Id, string? Name)>? currentCorp = null)
    {
        _store = store ?? new CloudSpaceStore();
        _currentCorp = currentCorp ?? (() => (Host?.AppSettings.SelectedCorpId, Host?.AppSettings.SelectedCorpName));

        AddWebDavSpaceCommand = new RelayCommand(() => OpenWebDavEditor?.Invoke(null));
        AddS3SpaceCommand = new RelayCommand(() => OpenS3Editor?.Invoke(null));
        OpenSpaceCommand = new RelayCommand(p =>
        {
            if (p is CloudSpaceRowViewModel row) OpenSpace(row);
        });
        EditSpaceCommand = new RelayCommand(p =>
        {
            if (p is CloudSpaceRowViewModel row) EditSpace(row);
        });
        DeleteSpaceCommand = new RelayCommand(p =>
        {
            if (p is CloudSpaceRowViewModel row) DeleteSpace(row);
        });

        ReloadSpaces();
    }

    // ==================== 注入的窗口能力（由页面 code-behind 接线） ====================

    /// <summary>删除确认（页面注入 ThemedMessageBox.Confirm 并补 owner）</summary>
    public Func<string, string, bool>? Confirm { get; set; }

    /// <summary>用系统浏览器打开纯网址云空间</summary>
    public Action<string>? OpenExternalUrl { get; set; }

    /// <summary>打开内置百度网盘窗口</summary>
    public Action? OpenBaiduPan { get; set; }

    /// <summary>打开默认云盘窗口（内置「云盘」项）</summary>
    public Action? OpenCloudDrive { get; set; }

    /// <summary>打开直连 S3 的云盘窗口</summary>
    public Action<S3Source>? OpenCloudDriveForS3 { get; set; }

    /// <summary>打开直连 WebDAV 的云盘窗口</summary>
    public Action<WebDavSource>? OpenCloudDriveForWebDav { get; set; }

    /// <summary>打开 WebDAV 编辑器（null 表示新建；纯网址条目也会走这里改成存储源）</summary>
    public Action<CloudSpace?>? OpenWebDavEditor { get; set; }

    /// <summary>打开 S3 编辑器（null 表示新建）</summary>
    public Action<S3Source?>? OpenS3Editor { get; set; }

    // ==================== 列表 ====================

    /// <summary>云空间列表（内置在前，其后是用户添加的顺序）</summary>
    public ObservableCollection<CloudSpaceRowViewModel> Spaces { get; } = new();

    private bool _hasNoSpaces;
    /// <summary>一个都没有（XAML 据此显示空态；内置预设在首次运行时会自动填充，正常不会为空）</summary>
    public bool HasNoSpaces
    {
        get => _hasNoSpaces;
        private set => SetProperty(ref _hasNoSpaces, value);
    }

    // ==================== 命令 ====================

    /// <summary>新增 WebDAV 云盘</summary>
    public RelayCommand AddWebDavSpaceCommand { get; }

    /// <summary>新增 Amazon S3 云盘</summary>
    public RelayCommand AddS3SpaceCommand { get; }

    /// <summary>打开</summary>
    public RelayCommand OpenSpaceCommand { get; }

    /// <summary>编辑（内置项不参与；纯网址条目会转为 WebDAV 存储源）</summary>
    public RelayCommand EditSpaceCommand { get; }

    /// <summary>删除（内置项不参与；S3 / WebDAV 连源配置一起删）</summary>
    public RelayCommand DeleteSpaceCommand { get; }

    // ==================== 生命周期 ====================

    /// <summary>切换到本页时调用</summary>
    public void OnPageShown() => ReloadSpaces();

    /// <summary>重读云空间列表（整改前 RefreshCloudSpaceList 的等价实现）</summary>
    public void ReloadSpaces()
    {
        Spaces.Clear();
        foreach (var space in _store.Spaces)
        {
            // 关联存储源（S3 / WebDAV）：用于团队徽章与「直连打开」
            S3Source? linkedS3 = null;
            WebDavSource? linkedDav = null;
            if (!space.IsBuiltin && !string.IsNullOrEmpty(space.RefId))
            {
                if (space.RefType == "webdav") linkedDav = _store.FindWebDav(space.RefId);
                else linkedS3 = _store.FindS3(space.RefId);
            }

            string? linkedCorpId = linkedS3?.CorpId ?? linkedDav?.CorpId;
            string? linkedCorpName = linkedS3?.CorpName ?? linkedDav?.CorpName;

            Spaces.Add(new CloudSpaceRowViewModel(
                id: space.Id,
                icon: string.IsNullOrEmpty(space.Icon) ? "☁️" : space.Icon,
                name: _store.DisplayName(space),
                url: _store.DisplayUrl(space),
                isBuiltin: space.IsBuiltin,
                rawName: space.Name,
                refType: linkedS3 != null ? "s3" : linkedDav != null ? "webdav" : null,
                refId: space.RefId,
                urlForBrowser: space.Url,
                teamBadge: string.IsNullOrEmpty(linkedCorpId)
                    ? null
                    : Lang.TF("settings.cloudDriveTeam", CorpDisplay(linkedCorpId, linkedCorpName))));
        }
        HasNoSpaces = Spaces.Count == 0;
    }

    // ==================== 行动作 ====================

    /// <summary>打开：内置走对应云盘窗口、S3/WebDAV 直连、纯网址走系统浏览器</summary>
    public void OpenSpace(CloudSpaceRowViewModel row)
    {
        if (row.RefType == "s3")
        {
            if (_store.FindS3(row.RefId ?? "") is { } s3) OpenCloudDriveForS3?.Invoke(s3);
            return;
        }
        if (row.RefType == "webdav")
        {
            if (_store.FindWebDav(row.RefId ?? "") is { } dav) OpenCloudDriveForWebDav?.Invoke(dav);
            return;
        }
        if (row.IsBuiltin)
        {
            // 内置云空间：百度网盘有专门窗口，其余进默认云盘
            if (row.RawName == "百度网盘") OpenBaiduPan?.Invoke();
            else OpenCloudDrive?.Invoke();
            return;
        }
        if (!string.IsNullOrEmpty(row.UrlForBrowser)) OpenExternalUrl?.Invoke(row.UrlForBrowser);
    }

    /// <summary>编辑：S3 走 S3 编辑器，其余（含纯网址条目）走 WebDAV 编辑器</summary>
    public void EditSpace(CloudSpaceRowViewModel row)
    {
        if (row.IsBuiltin) return;

        if (row.RefType == "s3")
        {
            OpenS3Editor?.Invoke(string.IsNullOrEmpty(row.RefId) ? null : _store.FindS3(row.RefId));
            return;
        }
        OpenWebDavEditor?.Invoke(FindSpace(row.Id));
    }

    /// <summary>删除：S3 / WebDAV 连源配置一起删；纯网址条目只删条目</summary>
    public void DeleteSpace(CloudSpaceRowViewModel row)
    {
        if (row.IsBuiltin) return;

        string title = Lang.T("cloudDrive.confirmDeletion");
        if (Confirm is { } confirm && !confirm(Lang.TF("settings.deleteCloudSpace", row.Name), title)) return;

        if (row.RefType == "s3" && !string.IsNullOrEmpty(row.RefId))
        {
            _store.DeleteS3(row.RefId);
            _store.DeleteSpace(row.Id);
        }
        else if (row.RefType == "webdav" && !string.IsNullOrEmpty(row.RefId))
        {
            _store.DeleteWebDav(row.RefId);
            _store.DeleteSpace(row.Id);
        }
        else
        {
            _store.DeleteSpace(row.Id);
        }
        ReloadSpaces();
    }

    /// <summary>按 Id 取回云空间（编辑器要原始对象而不是行模型）</summary>
    private CloudSpace? FindSpace(string id)
    {
        foreach (var space in _store.Spaces)
            if (space.Id == id) return space;
        return null;
    }

    /// <summary>当前选中的团队（新建存储源时快照进源配置）</summary>
    public (string? Id, string? Name) CurrentCorp() => _currentCorp();

    /// <summary>云盘归属团队显示名：未指定/空显示为「个人」（与整改前 CorpDisplay 同款）</summary>
    public static string CorpDisplay(string? corpId, string? corpName) =>
        string.IsNullOrEmpty(corpId)
            ? Lang.T("common.personal")
            : string.IsNullOrEmpty(corpName) ? corpId! : corpName!;
}

/// <summary>一行云空间：图标 + 名称（含内置 / 团队徽章）+ 地址 + 打开/编辑/删除</summary>
public sealed class CloudSpaceRowViewModel
{
    public CloudSpaceRowViewModel(
        string id,
        string icon,
        string name,
        string url,
        bool isBuiltin,
        string rawName,
        string? refType,
        string? refId,
        string urlForBrowser,
        string? teamBadge)
    {
        Id = id;
        Icon = icon;
        Name = name;
        Url = url;
        IsBuiltin = isBuiltin;
        RawName = rawName;
        RefType = refType;
        RefId = refId;
        UrlForBrowser = urlForBrowser;
        TeamBadge = teamBadge;
    }

    public string Id { get; }

    /// <summary>图标（用户数据里的 emoji 或图标路径，原样展示）</summary>
    public string Icon { get; }

    /// <summary>显示名（内置源会走各自规则）</summary>
    public string Name { get; }

    /// <summary>显示地址</summary>
    public string Url { get; }

    /// <summary>是否为系统内置预设（只有「打开」，不可编辑删除）</summary>
    public bool IsBuiltin { get; }

    /// <summary>原始名称（内置判断「百度网盘」用）</summary>
    public string RawName { get; }

    /// <summary>关联存储源类型：s3 / webdav / null（纯网址或内置）</summary>
    public string? RefType { get; }

    /// <summary>关联存储源 Id</summary>
    public string? RefId { get; }

    /// <summary>纯网址条目打开时给系统浏览器的地址</summary>
    public string UrlForBrowser { get; }

    /// <summary>团队徽章文案（形如「团队：某某」；无归属时为 null）</summary>
    public string? TeamBadge { get; }

    /// <summary>有团队徽章</summary>
    public bool HasTeamBadge => !string.IsNullOrEmpty(TeamBadge);

    /// <summary>非内置项才有编辑 / 删除按钮</summary>
    public bool CanEditOrDelete => !IsBuiltin;
}
