using System;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// WebDAV 云盘编辑器（[UI-2] #72 Stage 4d 第七批）：整改前是
/// <c>SettingsWindow.xaml.cs</c> 里的 <c>ShowCloudSpaceEditDialog</c>（142 行命令式建窗）。
/// 现在字段与保存 / 测试连接流程在本类，窗口见 <c>Views/CloudSpaceEditWindow.xaml</c>。
/// <para>
/// 语义与整改前一致：编辑既有 WebDAV 条目时回填源配置；旧版纯网址条目编辑后转为 WebDAV 存储源；
/// 密码留空表示保持原密码不变；保存时把当前选中的团队快照进源配置。
/// </para>
/// </summary>
public sealed class CloudSpaceEditViewModel : ViewModelBase
{
    private readonly ICloudSpaceStore _store;
    private readonly CloudSpace _editing;
    private readonly WebDavSource? _source;
    private readonly bool _isNew;
    private readonly (string? Id, string? Name) _corp;
    private readonly Func<WebDavSource, Task<(bool ok, string error)>> _testConnection;

    public CloudSpaceEditViewModel(
        ICloudSpaceStore store,
        CloudSpace? space,
        Func<(string? Id, string? Name)> currentCorp,
        Func<WebDavSource, Task<(bool ok, string error)>>? testConnection = null)
    {
        _store = store;
        _editing = space ?? new CloudSpace();
        _isNew = space == null;
        _corp = currentCorp();

        // 编辑既有 WebDAV 条目时回填源配置（纯网址条目没有源，保持原名称/地址）
        if (!_isNew && _editing.RefType == "webdav" && !string.IsNullOrEmpty(_editing.RefId))
            _source = _store.FindWebDav(_editing.RefId!);

        _name = _source?.Name ?? _editing.Name;
        _url = _source?.Url ?? _editing.Url;
        _username = _source?.Username ?? "";
        _password = _source?.Password ?? "";
        _teamText = Lang.TF(
            "settings.cloudDriveTeam",
            _source != null
                ? CloudSpaceSettingsViewModel.CorpDisplay(_source.CorpId, _source.CorpName)
                : CloudSpaceSettingsViewModel.CorpDisplay(_corp.Id, _corp.Name));
        _testButtonText = Lang.T("settings.testConnection");

        _testConnection = testConnection
            ?? (source => Task.Run(() => new WebDavStorageService(source).TestConnectionAsync()));
        TestCommand = new AsyncRelayCommand(TestAsync);
    }

    /// <summary>标题：新建为「添加云空间」，编辑为「编辑云空间」</summary>
    public string Title => Lang.T(_isNew ? "cloudDrive.addCloudSpace" : "settings.editCloudSpace");

    /// <summary>提示框（标题, 正文）</summary>
    public Action<string, string>? ShowMessage { get; set; }

    private string _name;
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    private string _url;
    public string Url
    {
        get => _url;
        set => SetProperty(ref _url, value);
    }

    private string _username;
    public string Username
    {
        get => _username;
        set => SetProperty(ref _username, value);
    }

    private string _password;
    /// <summary>密码：留空表示匿名（新建）或保持原密码（编辑）</summary>
    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value);
    }

    private string _teamText = "";
    /// <summary>归属团队提示行（编辑时显示源上记录的团队，新建时显示当前选中的团队）</summary>
    public string TeamText
    {
        get => _teamText;
        private set => SetProperty(ref _teamText, value);
    }

    private string _testButtonText = "";
    /// <summary>测试按钮文案（测试中变为「测试中…」）</summary>
    public string TestButtonText
    {
        get => _testButtonText;
        private set => SetProperty(ref _testButtonText, value);
    }

    /// <summary>测试连接</summary>
    public AsyncRelayCommand TestCommand { get; }

    /// <summary>校验并构建待保存的源对象；校验失败会提示并返回 false</summary>
    internal bool TryBuild(out WebDavSource built)
    {
        built = new WebDavSource();
        string name = Name.Trim();
        string url = Url.Trim();
        if (string.IsNullOrEmpty(name))
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.pleaseEnterAName"));
            return false;
        }
        if (string.IsNullOrEmpty(url))
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.webdavFillRequired"));
            return false;
        }
        if (!url.StartsWith("http://") && !url.StartsWith("https://")) url = "https://" + url;

        var src = _source ?? new WebDavSource();
        src.Name = name;
        src.Url = url;
        src.Username = Username.Trim();
        string password = Password;
        if (!string.IsNullOrEmpty(password)) src.PasswordEncrypted = _store.EncryptWebDavPassword(password);
        built = src;
        return true;
    }

    /// <summary>保存：写源配置（新建时快照团队）并同步关联的云空间条目；成功返回 true（窗口据此关闭）</summary>
    public bool Save()
    {
        if (!TryBuild(out var built)) return false;

        if (_source == null)
        {
            built.CorpId = _corp.Id;
            built.CorpName = _corp.Name;
            _store.AddWebDav(built);
        }
        else
        {
            _store.UpdateWebDav(built);
        }

        _editing.RefType = "webdav";
        _editing.RefId = built.Id;
        _editing.Name = built.Name;
        _editing.Url = built.Url;
        _editing.Icon = "🌐";
        _editing.Note = "WebDAV";

        if (_isNew) _store.AddSpace(_editing);
        else _store.UpdateSpace(_editing);
        return true;
    }

    /// <summary>测试连接（先校验表单，再走 WebDAV 服务的探活）</summary>
    public async Task TestAsync()
    {
        if (!TryBuild(out var built)) return;

        TestButtonText = Lang.T("settings.s3Testing");
        try
        {
            var (ok, error) = await _testConnection(built);
            if (ok)
                ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.s3ConnectionOk"));
            else
                ShowMessage?.Invoke(Lang.T("common.operationFailed"), Lang.TF("settings.s3ConnectionFailed", error));
        }
        finally
        {
            TestButtonText = Lang.T("settings.testConnection");
        }
    }
}

/// <summary>
/// Amazon S3 存储源编辑器（[UI-2] #72 Stage 4d 第七批）：整改前是
/// <c>SettingsWindow.xaml.cs</c> 里的 <c>ShowS3SourceEditDialog</c>（200 行命令式建窗）。
/// <para>
/// 语义与整改前一致：保存后同步维护一条关联的云空间条目（存在则更新，否则新建）；
/// 未填名称时用「S3 · 桶名」兜底；AK/SK 与可选会话令牌经 DPAPI 加密后再落库。
/// </para>
/// </summary>
public sealed class S3SourceEditViewModel : ViewModelBase
{
    /// <summary>AWS 控制台凭证页（「获取密钥」按钮打开）</summary>
    private const string AwsCredentialsUrl = "https://console.aws.amazon.com/iam/home#/security_credentials";

    private readonly ICloudSpaceStore _store;
    private readonly S3Source _editing;
    private readonly bool _isNew;
    private readonly (string? Id, string? Name) _corp;
    private readonly Func<S3Source, Task<(bool ok, string error)>> _testConnection;

    public S3SourceEditViewModel(
        ICloudSpaceStore store,
        S3Source? source,
        Func<(string? Id, string? Name)> currentCorp,
        Func<S3Source, Task<(bool ok, string error)>>? testConnection = null)
    {
        _store = store;
        _editing = source ?? new S3Source();
        _isNew = source == null;
        _corp = currentCorp();

        _name = _editing.Name;
        _bucket = _editing.Bucket;
        _region = _editing.Region;
        _endpoint = _editing.Endpoint;
        _accessKeyId = _editing.AccessKeyId;
        _secretKey = _editing.SecretAccessKey;
        _sessionToken = _editing.SessionToken ?? "";
        _prefix = _editing.Prefix;
        _usePathStyle = _editing.UsePathStyle;
        _teamText = Lang.TF(
            "settings.cloudDriveTeam",
            _isNew
                ? CloudSpaceSettingsViewModel.CorpDisplay(_corp.Id, _corp.Name)
                : CloudSpaceSettingsViewModel.CorpDisplay(_editing.CorpId, _editing.CorpName));
        _testButtonText = Lang.T("settings.testConnection");

        _testConnection = testConnection
            ?? (source2 => Task.Run(() => new S3StorageService(source2).TestConnectionAsync()));
        TestCommand = new AsyncRelayCommand(TestAsync);
        OpenWebGuideCommand = new RelayCommand(OpenWebGuide);
    }

    /// <summary>标题：新建为「Amazon S3」，编辑为「编辑 S3 存储源」</summary>
    public string Title => Lang.T(_isNew ? "settings.amazonS3" : "settings.s3Edit");

    /// <summary>提示框（标题, 正文）</summary>
    public Action<string, string>? ShowMessage { get; set; }

    /// <summary>用系统浏览器打开外部链接（AWS 凭证页）</summary>
    public Action<string>? OpenExternalUrl { get; set; }

    private string _name;
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    private string _bucket;
    public string Bucket
    {
        get => _bucket;
        set => SetProperty(ref _bucket, value);
    }

    private string _region;
    public string Region
    {
        get => _region;
        set => SetProperty(ref _region, value);
    }

    private string _endpoint;
    public string Endpoint
    {
        get => _endpoint;
        set => SetProperty(ref _endpoint, value);
    }

    private string _accessKeyId;
    public string AccessKeyId
    {
        get => _accessKeyId;
        set => SetProperty(ref _accessKeyId, value);
    }

    private string _secretKey;
    /// <summary>SecretAccessKey（界面为密码框；落库前 DPAPI 加密）</summary>
    public string SecretKey
    {
        get => _secretKey;
        set => SetProperty(ref _secretKey, value);
    }

    private string _sessionToken;
    /// <summary>可选 STS 会话令牌</summary>
    public string SessionToken
    {
        get => _sessionToken;
        set => SetProperty(ref _sessionToken, value);
    }

    private string _prefix;
    /// <summary>存储根前缀（可选）</summary>
    public string Prefix
    {
        get => _prefix;
        set => SetProperty(ref _prefix, value);
    }

    private bool _usePathStyle;
    /// <summary>路径风格寻址（部分自建端点需要）</summary>
    public bool UsePathStyle
    {
        get => _usePathStyle;
        set => SetProperty(ref _usePathStyle, value);
    }

    private string _teamText = "";
    /// <summary>归属团队提示行</summary>
    public string TeamText
    {
        get => _teamText;
        private set => SetProperty(ref _teamText, value);
    }

    private string _testButtonText = "";
    /// <summary>测试按钮文案（测试中变为「测试中…」）</summary>
    public string TestButtonText
    {
        get => _testButtonText;
        private set => SetProperty(ref _testButtonText, value);
    }

    /// <summary>测试连接</summary>
    public AsyncRelayCommand TestCommand { get; }

    /// <summary>「获取密钥」：提示说明并打开 AWS 凭证页</summary>
    public RelayCommand OpenWebGuideCommand { get; }

    /// <summary>校验并就地填充源对象；四个必填项缺一即提示并返回 false</summary>
    internal bool TryBuild(out S3Source built)
    {
        string bucket = Bucket.Trim();
        string region = Region.Trim();
        string accessKey = AccessKeyId.Trim();
        string secretKey = SecretKey;
        if (string.IsNullOrEmpty(bucket) || string.IsNullOrEmpty(region)
            || string.IsNullOrEmpty(accessKey) || string.IsNullOrEmpty(secretKey))
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.s3FillRequired"));
            built = _editing;
            return false;
        }

        _editing.Name = Name.Trim();
        if (string.IsNullOrEmpty(_editing.Name)) _editing.Name = $"S3 · {bucket}";
        _editing.Bucket = bucket;
        _editing.Region = region;
        _editing.Endpoint = Endpoint.Trim();
        _editing.AccessKeyId = accessKey;
        _editing.SecretKeyEncrypted = _store.EncryptS3Secret(secretKey);
        _editing.SessionTokenEncrypted = string.IsNullOrEmpty(SessionToken) ? null : _store.EncryptS3Secret(SessionToken);
        _editing.Prefix = Prefix.Trim();
        _editing.UsePathStyle = UsePathStyle;
        built = _editing;
        return true;
    }

    /// <summary>保存：写源配置（新建时快照团队）并同步关联的云空间条目；成功返回 true（窗口据此关闭）</summary>
    public bool Save()
    {
        if (!TryBuild(out var built)) return false;

        if (_isNew)
        {
            built.CorpId = _corp.Id;
            built.CorpName = _corp.Name;
            _store.AddS3(built);
        }
        else
        {
            _store.UpdateS3(built);
        }

        // 同步维护关联的云空间条目（列表中可打开使用）
        string displayUrl = $"S3://{built.Bucket} · {built.Region}";
        CloudSpace? existing = null;
        foreach (var space in _store.Spaces)
        {
            if (space.RefId == built.Id)
            {
                existing = space;
                break;
            }
        }

        if (existing != null)
        {
            existing.Name = built.Name;
            existing.Url = displayUrl;
            existing.Icon = "🪣";
            _store.UpdateSpace(existing);
        }
        else
        {
            _store.AddSpace(new CloudSpace
            {
                Name = built.Name,
                Url = displayUrl,
                Icon = "🪣",
                RefId = built.Id,
                RefType = "s3",
                Note = "Amazon S3",
            });
        }
        return true;
    }

    /// <summary>测试连接（先校验表单，再走 S3 服务的探活）</summary>
    public async Task TestAsync()
    {
        if (!TryBuild(out var built)) return;

        TestButtonText = Lang.T("settings.s3Testing");
        try
        {
            var (ok, error) = await _testConnection(built);
            if (ok)
                ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.s3ConnectionOk"));
            else
                ShowMessage?.Invoke(Lang.T("common.operationFailed"), Lang.TF("settings.s3ConnectionFailed", error));
        }
        finally
        {
            TestButtonText = Lang.T("settings.testConnection");
        }
    }

    /// <summary>提示去哪拿密钥，再打开 AWS 凭证页</summary>
    public void OpenWebGuide()
    {
        ShowMessage?.Invoke(Lang.T("settings.s3WebGuide"), Lang.T("settings.s3WebGuideMsg"));
        OpenExternalUrl?.Invoke(AwsCredentialsUrl);
    }
}
