using System;
using System.Threading.Tasks;
using SideDesk.Framework;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-账户页（[UI-2] #72 Stage 4d 第十一批）：登录状态 / 个人资料（昵称 + 头像）/
/// 云同步（开关 / 加密 / 立即同步 / 云端恢复）/ 本地备份（备份 / 恢复 / 导出）。
/// <para>
/// 整改前这些控件的处理器与状态判定散在 <c>SettingsWindow.xaml.cs</c> 的账户区（约 600 行），
/// 初值由 <c>LoadCurrentSettings()</c> 触发 <c>RefreshAccountUI()</c>，宿主还直接订阅了
/// <c>CloudSyncService.StatusChanged</c> 更新页内提示文本，零测试覆盖。
/// 现在：账号与云同步读写经 <see cref="Services.IAccountSeam"/> 注入替身；确认框 / 提示框 / 选文件 /
/// 密码输入 / UI 线程投递 / 头像解码经属性注入（页面 code-behind 接线），VM 不碰 WPF 与磁盘。
/// </para>
/// <para>
/// 有意差异：① 昵称悬停高亮由 XAML 触发器实现（整改前是 MouseEnter/MouseLeave 改画刷）；
/// ② 提示框统一走 ThemedMessageBox，不再区分信息/警告图标；③ 登录成功后只整体重读一遍状态
/// （整改前是单独再刷一次个人资料区），效果等价。
/// </para>
/// </summary>
public sealed class AccountSettingsViewModel : ViewModelBase
{
    private readonly Services.IAccountSeam _seam;

    public AccountSettingsViewModel(Services.IAccountSeam? seam = null)
    {
        _seam = seam ?? new Services.AccountSeam();

        AccountActionCommand = new AsyncRelayCommand(AccountActionAsync);
        SyncNowCommand = new AsyncRelayCommand(SyncNowAsync);
        RestoreSettingsCommand = new AsyncRelayCommand(RestoreSettingsAsync);
        BackupCommand = new RelayCommand(Backup);
        RestoreLastBackupCommand = new RelayCommand(RestoreLastBackup);
        RestoreFromFileCommand = new RelayCommand(RestoreFromFile);
        ExportConfigCommand = new RelayCommand(ExportConfig);
        PickAvatarCommand = new RelayCommand(PickAvatar);
        BeginEditNicknameCommand = new RelayCommand(BeginEditNickname);
        SaveNicknameCommand = new RelayCommand(SaveNickname);
        CancelNicknameCommand = new RelayCommand(() => IsEditingNickname = false);
        OpenUserConsoleCommand = new AsyncRelayCommand(() => _seam.OpenUserConsoleAsync());

        Refresh();
    }

    // ==================== 注入的宿主能力（由页面 code-behind 接线） ====================

    /// <summary>确认框：返回 true 表示用户确认</summary>
    public Func<string, string, bool> Confirm { get; set; } = (msg, title) => true;

    /// <summary>提示框（第三参为 true 时语义上是警告，页面实现可忽略图标差异）</summary>
    public Action<string, string, bool> Alert { get; set; } = (msg, title, warn) => { };

    /// <summary>选择头像图片文件（用户取消返回 null）</summary>
    public Func<string?> PickAvatarFile { get; set; } = () => null;

    /// <summary>选择备份文件（用户取消返回 null）</summary>
    public Func<string?> PickBackupFile { get; set; } = () => null;

    /// <summary>选择导出目标路径（用户取消返回 null）</summary>
    public Func<string?> PickExportPath { get; set; } = () => null;

    /// <summary>请求同步加密密码（用户取消返回 null）</summary>
    public Func<string?> RequestSyncPassword { get; set; } = () => null;

    /// <summary>把动作投递到 UI 线程（云同步状态回调来自线程池）</summary>
    public Action<Action> InvokeOnUi { get; set; } = action => action();

    /// <summary>刷新宿主的团队切换下拉（昵称 / 登录态变化后调用）</summary>
    public Action? RefreshCorpSelector { get; set; }

    /// <summary>把头像 base64 解码为图像（失败返回 null；页面用 BitmapImage 实现）</summary>
    public Func<string, object?> DecodeAvatar { get; set; } = _ => null;

    /// <summary>本地备份目录（供页面的「选择备份文件」对话框定位）</summary>
    public string LocalBackupDir => _seam.LocalBackupDir;

    // ==================== 登录状态 ====================

    private bool _isLoggedIn;
    /// <summary>已登录（持有 Token + 不离线 + 本次会话经接口确认）</summary>
    public bool IsLoggedIn
    {
        get => _isLoggedIn;
        private set => SetProperty(ref _isLoggedIn, value);
    }

    private string _statusText = "";
    /// <summary>状态标题（已登录 / 未登录）</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private string _subText = "";
    /// <summary>状态副文本（登录时间 / 校验中 / 离线 / Token 过期 / 引导）</summary>
    public string SubText
    {
        get => _subText;
        private set => SetProperty(ref _subText, value);
    }

    private string _actionButtonText = "";
    /// <summary>主按钮文本（登录 / 退出登录）</summary>
    public string ActionButtonText
    {
        get => _actionButtonText;
        private set => SetProperty(ref _actionButtonText, value);
    }

    private bool _actionEnabled = true;
    /// <summary>主按钮可用（重新校验 Token 期间禁用，防重复点击）</summary>
    public bool ActionEnabled
    {
        get => _actionEnabled;
        private set => SetProperty(ref _actionEnabled, value);
    }

    // ==================== 个人资料 ====================

    private bool _profileVisible;
    /// <summary>个人资料区可见（仅登录后显示）</summary>
    public bool ProfileVisible
    {
        get => _profileVisible;
        private set => SetProperty(ref _profileVisible, value);
    }

    private string _nicknameDisplay = "-";
    /// <summary>展示态昵称（未设置时显示占位提示）</summary>
    public string NicknameDisplay
    {
        get => _nicknameDisplay;
        private set => SetProperty(ref _nicknameDisplay, value);
    }

    private bool _nicknameIsSet;
    /// <summary>昵称是否已设置（决定展示态文字颜色）</summary>
    public bool NicknameIsSet
    {
        get => _nicknameIsSet;
        private set => SetProperty(ref _nicknameIsSet, value);
    }

    private string _avatarFallbackText = "?";
    /// <summary>无头像时的兜底文字（昵称首字符）</summary>
    public string AvatarFallbackText
    {
        get => _avatarFallbackText;
        private set => SetProperty(ref _avatarFallbackText, value);
    }

    private object? _avatarImage;
    /// <summary>头像图像（页面解码后的 ImageSource；无头像为 null）</summary>
    public object? AvatarImage
    {
        get => _avatarImage;
        private set => SetProperty(ref _avatarImage, value);
    }

    private bool _avatarHasImage;
    /// <summary>是否有头像图（决定显示图片还是兜底文字）</summary>
    public bool AvatarHasImage
    {
        get => _avatarHasImage;
        private set => SetProperty(ref _avatarHasImage, value);
    }

    private bool _isEditingNickname;
    /// <summary>昵称编辑态（false = 展示态，true = 输入框 + 保存/取消）</summary>
    public bool IsEditingNickname
    {
        get => _isEditingNickname;
        private set => SetProperty(ref _isEditingNickname, value);
    }

    private string _nicknameBoxText = "";
    /// <summary>昵称输入框文本</summary>
    public string NicknameBoxText
    {
        get => _nicknameBoxText;
        set => SetProperty(ref _nicknameBoxText, value);
    }

    // ==================== 云同步 ====================

    private bool _cloudSyncOn;
    /// <summary>云同步开关（仅登录后可用；无 Token 时开启会被拦回）</summary>
    public bool CloudSyncOn
    {
        get => _cloudSyncOn;
        set
        {
            if (!SetProperty(ref _cloudSyncOn, value) || _suppress) return;
            if (value && string.IsNullOrEmpty(_seam.Read().Token))
            {
                Alert(Lang.T("settings.loginRequiredCloudSync"), Lang.T("common.notice"), false);
                _suppress = true;
                CloudSyncOn = false;
                _suppress = false;
                return;
            }
            _seam.SetCloudSync(value, !value);   // 关闭 = 主动退出（后续登录不再自动开启），开启 = 取消退出
            _seam.Save();
            if (value) _seam.StartCloudSync();
            else _seam.StopCloudSync();
            Refresh();
        }
    }

    private bool _cloudSyncSwitchEnabled;
    /// <summary>云同步开关可用（仅登录后）</summary>
    public bool CloudSyncSwitchEnabled
    {
        get => _cloudSyncSwitchEnabled;
        private set => SetProperty(ref _cloudSyncSwitchEnabled, value);
    }

    private bool _syncNowEnabled;
    /// <summary>「立即同步」可用</summary>
    public bool SyncNowEnabled
    {
        get => _syncNowEnabled;
        private set => SetProperty(ref _syncNowEnabled, value);
    }

    private bool _encryptSyncOn;
    /// <summary>加密同步开关（首次开启需要设置同步密码）</summary>
    public bool EncryptSyncOn
    {
        get => _encryptSyncOn;
        set
        {
            if (!SetProperty(ref _encryptSyncOn, value) || _suppress) return;
            if (value)
            {
                var state = _seam.Read();
                if (!state.HasDerivedKey)
                {
                    if (string.IsNullOrEmpty(state.UserId))
                    {
                        Alert(Lang.T("settings.userIdUnavailable"), Lang.T("common.notice"), false);
                        RevertEncryptSwitch();
                        return;
                    }
                    string? password = RequestSyncPassword();
                    if (password == null)
                    {
                        RevertEncryptSwitch();
                        return;
                    }
                    // 派生密钥并用 DPAPI 保护后存本地
                    _seam.SetDerivedKey(_seam.ProtectKey(_seam.DeriveKey(password, state.UserId!)));
                }
                _seam.SetSyncEncrypt(true);
            }
            else
            {
                _seam.SetSyncEncrypt(false);
            }
            _seam.Save();
        }
    }

    private void RevertEncryptSwitch()
    {
        _suppress = true;
        EncryptSyncOn = false;
        _suppress = false;
    }

    private bool _encryptSyncEnabled;
    /// <summary>加密同步开关可用（登录 + 已开启云同步）</summary>
    public bool EncryptSyncEnabled
    {
        get => _encryptSyncEnabled;
        private set => SetProperty(ref _encryptSyncEnabled, value);
    }

    private bool _restoreSettingsEnabled;
    /// <summary>「从云端恢复设置」可用（仅登录后）</summary>
    public bool RestoreSettingsEnabled
    {
        get => _restoreSettingsEnabled;
        private set => SetProperty(ref _restoreSettingsEnabled, value);
    }

    private string _cloudSyncStatusText = "";
    /// <summary>同步状态文本（最近同步时间 / 未同步 / 登录后可同步）</summary>
    public string CloudSyncStatusText
    {
        get => _cloudSyncStatusText;
        private set => SetProperty(ref _cloudSyncStatusText, value);
    }

    // ==================== 本地备份 ====================

    private string _backupStatusText = "";
    /// <summary>备份状态文本（最近备份时间 / 尚无备份）</summary>
    public string BackupStatusText
    {
        get => _backupStatusText;
        private set => SetProperty(ref _backupStatusText, value);
    }

    private bool _restoreLastBackupEnabled;
    /// <summary>「恢复最近备份」菜单项可用</summary>
    public bool RestoreLastBackupEnabled
    {
        get => _restoreLastBackupEnabled;
        private set => SetProperty(ref _restoreLastBackupEnabled, value);
    }

    // ==================== 命令 ====================

    /// <summary>登录 / 退出登录 / 重新校验 Token</summary>
    public AsyncRelayCommand AccountActionCommand { get; }

    /// <summary>立即同步一次</summary>
    public AsyncRelayCommand SyncNowCommand { get; }

    /// <summary>从云端恢复设置</summary>
    public AsyncRelayCommand RestoreSettingsCommand { get; }

    /// <summary>创建本地备份</summary>
    public RelayCommand BackupCommand { get; }

    /// <summary>从最近一次本地备份恢复</summary>
    public RelayCommand RestoreLastBackupCommand { get; }

    /// <summary>从选择的备份文件恢复</summary>
    public RelayCommand RestoreFromFileCommand { get; }

    /// <summary>导出全部配置与数据</summary>
    public RelayCommand ExportConfigCommand { get; }

    /// <summary>更换头像</summary>
    public RelayCommand PickAvatarCommand { get; }

    /// <summary>进入昵称编辑态</summary>
    public RelayCommand BeginEditNicknameCommand { get; }

    /// <summary>保存昵称</summary>
    public RelayCommand SaveNicknameCommand { get; }

    /// <summary>取消编辑昵称</summary>
    public RelayCommand CancelNicknameCommand { get; }

    /// <summary>进入个人后台（系统浏览器打开 web 控制台「我的」页）</summary>
    public AsyncRelayCommand OpenUserConsoleCommand { get; }

    // ==================== 加载与刷新 ====================

    private bool _suppress;

    /// <summary>切换到本页时调用：按当前状态重读各控件</summary>
    public void OnPageShown() => Refresh();

    /// <summary>云同步状态变化（页面把服务的回调文本投递进来）</summary>
    public void OnCloudSyncStatus(string message) => InvokeOnUi(() => CloudSyncStatusText = message);

    /// <summary>读取账号与云同步状态并刷新整页（等价于整改前的 RefreshAccountUI + UpdateAccountProfileUI + RefreshBackupUI）</summary>
    public void Refresh()
    {
        var s = _seam.Read();

        IsLoggedIn = s.IsLoggedIn;
        if (s.IsLoggedIn)
        {
            StatusText = Lang.T("common.loggedIn") + (string.IsNullOrEmpty(s.Name) ? "" : "：" + s.Name);
            SubText = s.LoginTime.HasValue
                ? Lang.TF("settings.loggedInTime", s.LoginTime)
                : Lang.T("common.loggedIn");
            ActionButtonText = Lang.T("common.logOut");
        }
        else
        {
            StatusText = Lang.T("common.notLoggedIn");
            // 启动后接口校验尚未完成→校验中；离线→离线提示；Token 过期→过期提示；否则默认引导文本
            if (!string.IsNullOrEmpty(s.Token) && !s.Offline)
                SubText = Lang.T("settings.verifyingLoginStatus");
            else if (s.Offline)
                SubText = Lang.T("settings.offlineServerUnreachable");
            else if (!string.IsNullOrEmpty(s.TokenExpiredMessage))
                SubText = s.TokenExpiredMessage;
            else
                SubText = Lang.T("settings.logInToEnable");
            ActionButtonText = Lang.T("common.logIn");
        }

        _suppress = true;
        CloudSyncOn = s.EnableCloudSync && s.IsLoggedIn;
        EncryptSyncOn = s.SyncEncryptEnabled && s.IsLoggedIn;
        _suppress = false;

        CloudSyncSwitchEnabled = s.IsLoggedIn;
        SyncNowEnabled = s.IsLoggedIn;
        EncryptSyncEnabled = s.IsLoggedIn && s.EnableCloudSync;
        RestoreSettingsEnabled = s.IsLoggedIn;
        ProfileVisible = s.IsLoggedIn;

        CloudSyncStatusText = s.LastSyncTime.HasValue
            ? Lang.TF("settings.lastSync", s.LastSyncTime)
            : s.IsLoggedIn ? Lang.T("common.notSyncedYet") : Lang.T("settings.logInToSync");

        RefreshProfile();
        RefreshBackup();
    }

    /// <summary>刷新个人资料区（昵称 + 头像预览）</summary>
    private void RefreshProfile()
    {
        var s = _seam.Read();

        NicknameDisplay = string.IsNullOrWhiteSpace(s.Name) ? Lang.T("common.notSet") : s.Name!;
        NicknameIsSet = !string.IsNullOrWhiteSpace(s.Name);
        AvatarFallbackText = string.IsNullOrWhiteSpace(s.Name)
            ? "?"
            : s.Name!.Trim().Substring(0, 1).ToUpper();

        object? image = string.IsNullOrWhiteSpace(s.Avatar) ? null : DecodeAvatar(s.Avatar!);
        AvatarImage = image;
        AvatarHasImage = image != null;
    }

    /// <summary>刷新本地备份状态</summary>
    public void RefreshBackup()
    {
        DateTime? t = _seam.LocalBackupTime();
        if (t.HasValue)
        {
            BackupStatusText = Lang.TF("settings.latestBackup", t);
            RestoreLastBackupEnabled = true;
        }
        else
        {
            BackupStatusText = Lang.T("settings.noLocalBackupYet");
            RestoreLastBackupEnabled = false;
        }
        // 「恢复」按钮始终可用：即使没有本地备份，仍可从外部备份文件恢复
    }

    // ==================== 登录 / 注销 ====================

    public async Task AccountActionAsync()
    {
        var s = _seam.Read();

        if (s.IsLoggedIn)
        {
            if (!Confirm(Lang.T("settings.logoutConfirm"), Lang.T("common.logOut"))) return;
            _seam.Logout();
            Refresh();
            RefreshCorpSelector?.Invoke();
            return;
        }

        if (!string.IsNullOrEmpty(s.Token))
        {
            // 离线或启动校验未完成但本地 Token 仍在：点击「登录」= 重新验证现有 Token，接口确认通过后自动回到已登录态
            ActionEnabled = false;
            try
            {
                await _seam.ValidateTokenAsync();
                var after = _seam.Read();
                if (after.Offline && !string.IsNullOrEmpty(after.Token))
                    Alert(Lang.T("settings.serverStillUnreachable"), Lang.T("common.logIn"), true);
            }
            finally
            {
                ActionEnabled = true;
            }
            Refresh();
            RefreshCorpSelector?.Invoke();
            return;
        }

        // 登录：统一入口（优先系统浏览器 OAuth2 授权码 + PKCE，失败/超时降级 WebView2 内嵌登录窗）
        await _seam.StartLoginAsync(OnLoginSuccess);
    }

    /// <summary>登录成功后的处理：核心持久化交给 App（含默认开启云同步），本页只重读状态并拉取用户详情</summary>
    private void OnLoginSuccess()
    {
        _seam.ApplyLoginSuccessCore(); // 幂等：保存 token、默认开启云同步、启动长连接与同步对账
        var s = _seam.Read();
        if (string.IsNullOrEmpty(s.Token)) return;

        Refresh();
        RefreshCorpSelector?.Invoke();
        _ = FetchProfileAsync(s.Token!);
    }

    /// <summary>拉取用户详情（昵称、头像）后重读个人资料区</summary>
    private async Task FetchProfileAsync(string token)
    {
        await _seam.FetchUserInfoAsync(token);
        InvokeOnUi(Refresh);
    }

    // ==================== 昵称 / 头像 ====================

    /// <summary>进入昵称编辑态</summary>
    private void BeginEditNickname()
    {
        NicknameBoxText = _seam.Read().Name ?? "";
        IsEditingNickname = true;
    }

    /// <summary>保存昵称（空 = 清除），并同步到后端</summary>
    private void SaveNickname()
    {
        string name = (NicknameBoxText ?? "").Trim();
        _seam.SetAccountName(string.IsNullOrEmpty(name) ? null : name);
        _seam.Save();
        IsEditingNickname = false;
        Refresh();
        RefreshCorpSelector?.Invoke();

        // 同步昵称到后端（后端随后 WS 通知全部好友）；失败不阻断本地保存
        var s = _seam.Read();
        if (!string.IsNullOrEmpty(s.Token) && s.Name != null)
            _ = _seam.SyncProfileAsync(s.Name, null);
    }

    /// <summary>更换头像：选图 → 压缩为 base64 落盘 → 直传 OSS 并同步后端</summary>
    private void PickAvatar()
    {
        string? path = PickAvatarFile();
        if (path == null) return;
        try
        {
            string avatar = _seam.PrepareAvatarBase64(path);
            _seam.SetAvatar(avatar);
            _seam.Save();
            Refresh();
            // 头像直传 OSS 缓存区并同步后端（后端随后 WS 通知全部好友）；失败不阻断本地保存
            _ = _seam.UploadAvatarAsync(avatar);
        }
        catch (Exception ex)
        {
            Alert(Lang.T("settings.failedToLoadAvatar") + ex.Message, Lang.T("common.avatar"), true);
        }
    }

    // ==================== 云同步 ====================

    /// <summary>立即同步一次</summary>
    public async Task SyncNowAsync()
    {
        SyncNowEnabled = false;
        await _seam.SyncNowAsync();
        SyncNowEnabled = !string.IsNullOrEmpty(_seam.Read().Token);
        Refresh();
    }

    /// <summary>从云端恢复设置</summary>
    public async Task RestoreSettingsAsync()
    {
        if (!Confirm(Lang.T("settings.pullSettingsConfirm"), Lang.T("settings.restoreSettings"))) return;

        RestoreSettingsEnabled = false;
        int count = await _seam.RestoreSettingsAsync();
        RestoreSettingsEnabled = true;

        if (count > 0)
            Alert(Lang.TF("settings.restoredSettings", count), Lang.T("common.done"), false);
        else if (count == 0)
            Alert(Lang.T("settings.noSyncedSettingsFound"), Lang.T("common.notice"), false);
        else
            Alert(Lang.T("settings.restoreFailedPleaseCheck"), Lang.T("common.failed"), true);
    }

    // ==================== 本地备份 / 导出 ====================

    /// <summary>创建本地备份（覆盖最后一个）</summary>
    private void Backup()
    {
        bool ok = _seam.CreateLocalBackup();
        Alert(ok ? Lang.T("settings.localBackupCreated") : Lang.T("settings.backupFailedPleaseRetry"),
            Lang.T("common.backup"), !ok);
        RefreshBackup();
    }

    /// <summary>从最近一次本地备份恢复</summary>
    private void RestoreLastBackup()
    {
        if (!_seam.HasLocalBackup())
        {
            Alert(Lang.T("settings.noLocalBackupsAvailable"), Lang.T("common.restore"), false);
            return;
        }
        if (!Confirm(Lang.T("settings.restoreBackupConfirm"), Lang.T("settings.restoreBackup"))) return;

        ShowRestoreResult(_seam.RestoreLocalBackup());
    }

    /// <summary>选择一个备份文件（.zip 备份包或 .json 配置包）恢复</summary>
    private void RestoreFromFile()
    {
        string? path = PickBackupFile();
        if (path == null) return;
        if (!Confirm(Lang.T("settings.restoreFromFileConfirm"), Lang.T("settings.restoreBackup"))) return;

        ShowRestoreResult(_seam.RestoreFromBackupFile(path));
    }

    /// <summary>统一提示恢复结果（n>=0 为成功恢复的文件数，-1 为失败）</summary>
    private void ShowRestoreResult(int n)
    {
        if (n >= 0)
            Alert(Lang.TF("settings.restoreConfigFilesDone", n), Lang.T("common.restore"), false);
        else
            Alert(Lang.T("settings.restoreFailedPleaseRetry"), Lang.T("common.restore"), true);
    }

    /// <summary>导出全部配置与数据为压缩包（.zip：config-bundle.json + sidedesk.db）</summary>
    private void ExportConfig()
    {
        string? path = PickExportPath();
        if (path == null) return;
        try
        {
            _seam.ExportBackupZip(path);
            Alert(Lang.T("settings.configurationExported"), Lang.T("common.export"), false);
        }
        catch (Exception ex)
        {
            Alert(Lang.T("settings.exportFailed") + ex.Message, Lang.T("common.export"), true);
        }
    }
}
