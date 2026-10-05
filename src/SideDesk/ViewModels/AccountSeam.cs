using System;
using System.Threading.Tasks;
using SideDesk.Framework;

namespace SideDesk.ViewModels;

/// <summary>账户页读取到的一份账号/云同步状态快照（只读值，供 VM 渲染）</summary>
public sealed record AccountState(
    string? Token,
    string? UserId,
    string? Name,
    string? Avatar,
    DateTime? LoginTime,
    bool Offline,
    bool Verified,
    string? TokenExpiredMessage,
    bool EnableCloudSync,
    bool SyncEncryptEnabled,
    bool HasDerivedKey,
    DateTime? LastSyncTime)
{
    /// <summary>已登录 = 持有 Token + 不离线 + 本次会话经接口确认（与整改前 <c>RefreshAccountUI</c> 的判定一致）</summary>
    public bool IsLoggedIn => !string.IsNullOrEmpty(Token) && !Offline && Verified;
}

/// <summary>
/// 账户页的宿主能力（默认实现走 App / 各服务单例；单测注入替身）。
/// <para>
/// 整改前这些调用直接写在 <c>SettingsWindow.xaml.cs</c> 的账户区里：登录走 <c>App.StartLoginAsync</c>、
/// 登出走「清 Token + 停同步 + 访客长连接 + 注册表回退 + 作用域重载」五连、备份恢复走
/// <c>CloudSyncService</c> 的静态方法、头像走 <c>FriendService</c> 直传 OSS。
/// </para>
/// </summary>
public interface IAccountSeam
{
    /// <summary>读取当前账号与云同步状态</summary>
    AccountState Read();

    /// <summary>写昵称（null / 空 = 清除）</summary>
    void SetAccountName(string? name);

    /// <summary>写头像 base64（null / 空 = 清除）</summary>
    void SetAvatar(string? avatar);

    /// <summary>写云同步开关与「用户主动选择」标记</summary>
    void SetCloudSync(bool enabled, bool userOptOut);

    /// <summary>写加密同步开关</summary>
    void SetSyncEncrypt(bool enabled);

    /// <summary>写本地缓存的派生密钥（DPAPI 保护后的串）</summary>
    void SetDerivedKey(string key);

    /// <summary>落盘当前设置</summary>
    void Save();

    /// <summary>退出登录：清账号字段、停云同步、降级访客长连接、注册表回退内置工具、必要时重载窗口作用域</summary>
    void Logout();

    /// <summary>启动 / 停止云同步（内部吞异常，与整改前一致）</summary>
    void StartCloudSync();

    void StopCloudSync();

    /// <summary>重新校验本地 Token（离线或启动校验未完成时点「登录」走这条）</summary>
    Task ValidateTokenAsync();

    /// <summary>走统一登录入口（系统浏览器 OAuth2，失败降级内嵌登录窗）；成功后回调</summary>
    Task StartLoginAsync(Action onSuccess);

    /// <summary>登录成功后的核心持久化（幂等）</summary>
    void ApplyLoginSuccessCore();

    /// <summary>拉取并保存用户详情（昵称 / 头像）</summary>
    Task FetchUserInfoAsync(string token);

    /// <summary>立即同步一次（非静默）</summary>
    Task SyncNowAsync();

    /// <summary>从云端恢复设置，返回恢复的文件数（-1 失败）</summary>
    Task<int> RestoreSettingsAsync();

    /// <summary>是否存在本地备份</summary>
    bool HasLocalBackup();

    /// <summary>最近一次本地备份时间</summary>
    DateTime? LocalBackupTime();

    /// <summary>创建本地备份（覆盖最后一个）</summary>
    bool CreateLocalBackup();

    /// <summary>从最近一次本地备份恢复，返回恢复的文件数（-1 失败）</summary>
    int RestoreLocalBackup();

    /// <summary>从指定备份文件恢复，返回恢复的文件数（-1 失败）</summary>
    int RestoreFromBackupFile(string path);

    /// <summary>导出全部配置与数据为 zip</summary>
    void ExportBackupZip(string destPath);

    /// <summary>本地备份目录（用于把「选择备份文件」对话框定位过去）</summary>
    string LocalBackupDir { get; }

    /// <summary>把图片文件缩放为不超过 256px 的 JPEG 并转为 base64</summary>
    string PrepareAvatarBase64(string filePath);

    /// <summary>头像 base64 → OSS 缓存区直传 → URL 同步后端（发后不管，失败只记日志）</summary>
    Task UploadAvatarAsync(string avatarBase64);

    /// <summary>同步昵称 / 头像 URL 到后端（发后不管，失败只记日志）</summary>
    Task SyncProfileAsync(string? nickName, string? avatarUrl);

    /// <summary>进入个人后台：系统浏览器打开 web 控制台「我的」页（免登交接与降级策略在服务内）</summary>
    Task OpenUserConsoleAsync();

    /// <summary>用同步密码与用户 ID 派生 AES 密钥</summary>
    byte[] DeriveKey(string password, string userId);

    /// <summary>用 DPAPI 保护派生密钥后返回可落盘的串</summary>
    string ProtectKey(byte[] key);
}

/// <summary>seam 的真实实现：App / CloudSyncService / FriendService / SyncEncryption 直通。</summary>
internal sealed class AccountSeam : IAccountSeam
{
    private static App? Host => System.Windows.Application.Current as App;

    private static SideDesk.Settings S => Host!.AppSettings;

    public AccountState Read()
    {
        var s = S;
        return new AccountState(
            s.AccountToken,
            s.AccountUserId,
            s.AccountName,
            s.AccountAvatar,
            s.AccountLoginTime,
            App.AccountOffline,
            App.AccountVerified,
            App.AccountTokenExpiredMessage,
            s.EnableCloudSync,
            s.SyncEncryptEnabled,
            !string.IsNullOrEmpty(s.SyncDerivedKey),
            s.LastCloudSyncTime);
    }

    public void SetAccountName(string? name) => S.AccountName = name;

    public void SetAvatar(string? avatar) => S.AccountAvatar = avatar;

    public void SetCloudSync(bool enabled, bool userOptOut)
    {
        S.EnableCloudSync = enabled;
        S.CloudSyncUserOptOut = userOptOut;   // 记录用户主动选择：关闭=主动退出（后续登录不再自动开启），开启=取消退出
    }

    public void SetSyncEncrypt(bool enabled) => S.SyncEncryptEnabled = enabled;

    public void SetDerivedKey(string key) => S.SyncDerivedKey = key;

    public void Save() => S.Save();

    public void Logout()
    {
        // 作用域即将从 u:A 回退到未归属 local：记录是否已绑定账号（用于退出后切换窗口数据）
        bool wasLoggedIn = !string.IsNullOrEmpty(S.AccountUserId);
        S.AccountToken = null;
        S.AccountUserId = null;
        S.AccountName = null;
        S.AccountLoginTime = null;
        S.EnableCloudSync = false;
        S.SelectedCorpId = null;
        S.SelectedCorpName = null;
        S.Save();

        StopCloudSync();
        try { Composition.AppContainer.Resolve<Services.BackendWebSocketService>().Start(null); } catch { } // 登出后降级为访客连接，保持可接收设备维度通知
        _ = Composition.AppContainer.Resolve<Services.McpToolRegistryService>().SyncAsync(); // 登出：注册表回退内置工具（隐私模式）

        // 作用域已回退：进程内切换到未登录（本地）数据，无需重启打断用户
        if (wasLoggedIn)
            Host?.ReloadWindowConfigsForNewScope();
    }

    public void StartCloudSync()
    {
        try { Composition.AppContainer.Resolve<Services.CloudSyncService>().Start(); } catch { }
    }

    public void StopCloudSync()
    {
        try { Composition.AppContainer.Resolve<Services.CloudSyncService>().Stop(); } catch { }
    }

    public Task ValidateTokenAsync() => Host?.ValidateAccountTokenAsync() ?? Task.CompletedTask;

    public Task StartLoginAsync(Action onSuccess) => Host?.StartLoginAsync(onSuccess) ?? Task.CompletedTask;

    public void ApplyLoginSuccessCore() => Host?.ApplyLoginSuccessCore();

    public Task FetchUserInfoAsync(string token)
        => Host?.FetchAndSaveUserInfoAsync(token) ?? Task.CompletedTask;

    public Task SyncNowAsync() => Composition.AppContainer.Resolve<Services.CloudSyncService>().SyncNowAsync(silent: false);

    public Task<int> RestoreSettingsAsync() => Composition.AppContainer.Resolve<Services.CloudSyncService>().RestoreSettingsAsync();

    public bool HasLocalBackup() => Services.CloudSyncService.HasLocalBackup();

    public DateTime? LocalBackupTime() => Services.CloudSyncService.GetLocalBackupTime();

    public bool CreateLocalBackup() => Services.CloudSyncService.CreateLocalBackup();

    public int RestoreLocalBackup() => Services.CloudSyncService.RestoreLocalBackup();

    public int RestoreFromBackupFile(string path) => Services.CloudSyncService.RestoreFromBackupFile(path);

    public void ExportBackupZip(string destPath) => Services.CloudSyncService.ExportBackupZip(destPath);

    public string LocalBackupDir => Services.CloudSyncService.LocalBackupDir;

    public string PrepareAvatarBase64(string filePath)
    {
        var src = new System.Windows.Media.Imaging.BitmapImage();
        src.BeginInit();
        src.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        src.UriSource = new Uri(filePath);
        src.EndInit();
        src.Freeze();

        const double maxSize = 256.0;
        double scale = Math.Min(maxSize / src.PixelWidth, maxSize / src.PixelHeight);
        if (scale > 1.0) scale = 1.0;
        double w = src.PixelWidth * scale;
        double h = src.PixelHeight * scale;

        var resized = new System.Windows.Media.Imaging.TransformedBitmap(
            src,
            new System.Windows.Media.ScaleTransform(w / src.PixelWidth, h / src.PixelHeight));

        var encoder = new System.Windows.Media.Imaging.JpegBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(resized));
        using var ms = new System.IO.MemoryStream();
        encoder.Save(ms);
        return Convert.ToBase64String(ms.ToArray());
    }

    public async Task UploadAvatarAsync(string avatarBase64)
    {
        try
        {
            if (string.IsNullOrEmpty(S.AccountToken)) return;
            if (string.IsNullOrEmpty(avatarBase64)) return;
            byte[] bytes = Convert.FromBase64String(avatarBase64);
            string? url = await Composition.AppContainer.Resolve<Services.FriendService>().UploadAvatarToCacheAsync(bytes);
            if (string.IsNullOrEmpty(url))
            {
                RuntimeLog.Debug("[Settings] avatar OSS cache upload failed, skipping backend sync this time");
                return;
            }
            await SyncProfileAsync(null, url);
        }
        catch (Exception ex)
        {
            RuntimeLog.Debug($"[Settings] avatar sync to backend error: {ex.Message}");
        }
    }

    public async Task SyncProfileAsync(string? nickName, string? avatarUrl)
    {
        try
        {
            var (ok, msg) = await Composition.AppContainer.Resolve<Services.FriendService>().UpdateMyProfileAsync(nickName, avatarUrl);
            if (!ok) RuntimeLog.Debug($"[Settings] profile sync to backend failed: {msg}");
        }
        catch (Exception ex)
        {
            RuntimeLog.Debug($"[Settings] profile sync to backend error: {ex.Message}");
        }
    }

    public Task OpenUserConsoleAsync() => Services.OAuthLoginService.OpenConsolePageAsync("/system/user-center");

    public byte[] DeriveKey(string password, string userId) => Services.SyncEncryption.DeriveKey(password, userId);

    public string ProtectKey(byte[] key) => Services.SyncEncryption.ProtectKeyForLocal(key);
}
