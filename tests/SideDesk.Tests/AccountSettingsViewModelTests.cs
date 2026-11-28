using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using SideDesk.ViewModels;
using Xunit;
using SideDesk.Services;

namespace SideDesk.Tests;

/// <summary>
/// AccountSettingsViewModel 单测（[UI-2] #72 Stage 4d 第十一批）：设置-账户页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这些流程散在 <c>SettingsWindow.xaml.cs</c> 的账户区（约 600 行）：初值由跨全页的
/// <c>LoadCurrentSettings()</c> 触发 <c>RefreshAccountUI()</c>，宿主直接订阅云同步状态、直接弹
/// MessageBox、直接读写 AppSettings，零测试覆盖。现在账号与云同步读写经 <see cref="IAccountSeam"/>
/// 注入替身，确认 / 提示 / 选文件 / 密码输入 / UI 线程投递 / 头像解码全部经属性注入，
/// 测试脱离 WPF 与磁盘。
/// </para>
/// <para>
/// 文本断言一律用 <see cref="T"/>（<c>Lang.T</c>）或 <c>Lang.TF</c> 现算期望值，不写死任何一种语言的
/// 译文——测试宿主是否加载词典都不影响结论。
/// </para>
/// </summary>
public class AccountSettingsViewModelTests
{
    /// <summary>按当前语言取文案（测试宿主可能已加载词典，故断言不写死译文）</summary>
    private static string T(string key) => SideDesk.Framework.Lang.T(key);

    /// <summary>账户页宿主替身：内存状态 + 调用记录（写操作同步更新状态，与真实 seam 一致）</summary>
    private sealed class SpySeam : IAccountSeam
    {
        public AccountState State { get; set; } =
            new(null, null, null, null, null, false, false, null, false, false, false, null);

        public List<string> Calls { get; } = new();

        public bool CreateBackupResult { get; set; } = true;

        public int RestoreLocalBackupResult { get; set; } = 3;

        public int RestoreFromFileResult { get; set; } = 2;

        public int RestoreSettingsResult { get; set; } = 4;

        public bool HasBackup { get; set; }

        public DateTime? BackupTime { get; set; }

        public bool PrepareAvatarThrows { get; set; }

        public bool OfflineAfterValidate { get; set; }

        /// <summary>登录成功后 App 侧会写好的状态（<see cref="StartLoginAsync"/> 回调前应用）</summary>
        public AccountState? StateAfterLogin { get; set; }

        public string? NameAfterFetch { get; set; }

        public Exception? ExportThrows { get; set; }

        public AccountState Read() => State;

        public void SetAccountName(string? name)
        {
            Calls.Add("name:" + (name ?? "<null>"));
            State = State with { Name = name };
        }

        public void SetAvatar(string? avatar)
        {
            Calls.Add("avatar:" + (avatar ?? "<null>"));
            State = State with { Avatar = avatar };
        }

        public void SetCloudSync(bool enabled, bool userOptOut)
        {
            Calls.Add($"cloudSync:{enabled}:{userOptOut}");
            State = State with { EnableCloudSync = enabled };
        }

        public void SetSyncEncrypt(bool enabled)
        {
            Calls.Add("encrypt:" + enabled);
            State = State with { SyncEncryptEnabled = enabled };
        }

        public void SetDerivedKey(string key)
        {
            Calls.Add("key:" + key);
            State = State with { HasDerivedKey = true };
        }

        public void Save() => Calls.Add("save");

        public void Logout()
        {
            Calls.Add("logout");
            State = new AccountState(null, null, null, null, null, false, false, null, false, false, false, null);
        }

        public void StartCloudSync() => Calls.Add("startSync");

        public void StopCloudSync() => Calls.Add("stopSync");

        public Task ValidateTokenAsync()
        {
            Calls.Add("validate");
            if (OfflineAfterValidate)
                State = State with { Offline = true };
            return Task.CompletedTask;
        }

        public Task StartLoginAsync(Action onSuccess)
        {
            Calls.Add("startLogin");
            if (StateAfterLogin != null) State = StateAfterLogin;
            onSuccess();
            return Task.CompletedTask;
        }

        public void ApplyLoginSuccessCore() => Calls.Add("applyLoginSuccessCore");

        public Task FetchUserInfoAsync(string token)
        {
            Calls.Add("fetchUserInfo");
            if (NameAfterFetch != null)
                State = State with { Name = NameAfterFetch };
            return Task.CompletedTask;
        }

        public Task SyncNowAsync()
        {
            Calls.Add("syncNow");
            return Task.CompletedTask;
        }

        public Task<int> RestoreSettingsAsync()
        {
            Calls.Add("restoreSettings");
            return Task.FromResult(RestoreSettingsResult);
        }

        public bool HasLocalBackup() => HasBackup;

        public DateTime? LocalBackupTime() => BackupTime;

        public bool CreateLocalBackup()
        {
            Calls.Add("createBackup");
            return CreateBackupResult;
        }

        public int RestoreLocalBackup()
        {
            Calls.Add("restoreLocal");
            return RestoreLocalBackupResult;
        }

        public int RestoreFromBackupFile(string path)
        {
            Calls.Add("restoreFile:" + path);
            return RestoreFromFileResult;
        }

        public void ExportBackupZip(string destPath)
        {
            Calls.Add("export:" + destPath);
            if (ExportThrows != null) throw ExportThrows;
        }

        public string LocalBackupDir => @"C:\backup";

        public string PrepareAvatarBase64(string filePath)
        {
            if (PrepareAvatarThrows) throw new InvalidOperationException("坏图片");
            return "b64:" + filePath;
        }

        public Task UploadAvatarAsync(string avatarBase64)
        {
            Calls.Add("uploadAvatar:" + avatarBase64);
            return Task.CompletedTask;
        }

        public Task SyncProfileAsync(string? nickName, string? avatarUrl)
        {
            Calls.Add($"syncProfile:{nickName ?? "<null>"}:{avatarUrl ?? "<null>"}");
            return Task.CompletedTask;
        }

        public Task OpenUserConsoleAsync()
        {
            Calls.Add("openConsole");
            return Task.CompletedTask;
        }

        public byte[] DeriveKey(string password, string userId) => Encoding.UTF8.GetBytes(password + "|" + userId);

        public string ProtectKey(byte[] key) => "P:" + Convert.ToBase64String(key);
    }

    private sealed class Fixture
    {
        public SpySeam Seam { get; } = new();

        public List<(string Msg, string Title)> Alerts { get; } = new();

        public List<(string Msg, string Title)> Confirms { get; } = new();

        public bool ConfirmResult { get; set; } = true;

        public string? AvatarFile { get; set; }

        public string? BackupFile { get; set; }

        public string? ExportPath { get; set; }

        public string? Password { get; set; }

        public int CorpRefreshes { get; private set; }

        /// <summary>建 VM 并注入页面级能力；注入后补一次 Refresh（与页面 code-behind 的实际调用序一致）</summary>
        public AccountSettingsViewModel Build()
        {
            var vm = new AccountSettingsViewModel(Seam)
            {
                Confirm = (msg, title) => { Confirms.Add((msg, title)); return ConfirmResult; },
                Alert = (msg, title, warn) => Alerts.Add((msg, title)),
                PickAvatarFile = () => AvatarFile,
                PickBackupFile = () => BackupFile,
                PickExportPath = () => ExportPath,
                RequestSyncPassword = () => Password,
                DecodeAvatar = b64 => b64 == "BAD" ? null : "IMG:" + b64,
                RefreshCorpSelector = () => CorpRefreshes++,
            };
            vm.Refresh();
            return vm;
        }

        /// <summary>已登录状态（默认昵称「老王」）</summary>
        public void SetLoggedIn(string? name = "老王", string? avatar = null, bool cloudSync = false)
        {
            Seam.State = new AccountState("tok", "u1", name, avatar, new DateTime(2026, 10, 1, 9, 0, 0),
                Offline: false, Verified: true, TokenExpiredMessage: null,
                EnableCloudSync: cloudSync, SyncEncryptEnabled: false, HasDerivedKey: false, LastSyncTime: null);
        }

        /// <summary>未登录但本地仍有 Token（离线 / 启动校验未完成）</summary>
        public void SetTokenOnly()
        {
            Seam.State = new AccountState("tok", null, null, null, null, false, false, null, false, false, false, null);
        }
    }

    [Fact]
    public void 构造_已登录_填充状态且不落盘()
    {
        var f = new Fixture();
        f.SetLoggedIn(cloudSync: true);

        var vm = f.Build();

        Assert.True(vm.IsLoggedIn);
        Assert.True(vm.ProfileVisible);
        Assert.Equal(T("common.loggedIn") + "：老王", vm.StatusText);
        Assert.Equal(T("common.logOut"), vm.ActionButtonText);
        Assert.True(vm.CloudSyncOn);
        Assert.True(vm.CloudSyncSwitchEnabled);
        Assert.True(vm.EncryptSyncEnabled);      // 登录 + 已开云同步
        Assert.True(vm.RestoreSettingsEnabled);
        Assert.Empty(f.Seam.Calls);              // 加载不落盘
    }

    [Fact]
    public void 构造_未登录_引导文案与禁用()
    {
        var f = new Fixture();

        var vm = f.Build();

        Assert.False(vm.IsLoggedIn);
        Assert.False(vm.ProfileVisible);
        Assert.Equal(T("common.notLoggedIn"), vm.StatusText);
        Assert.Equal(T("settings.logInToEnable"), vm.SubText);
        Assert.Equal(T("common.logIn"), vm.ActionButtonText);
        Assert.False(vm.CloudSyncSwitchEnabled);
        Assert.False(vm.SyncNowEnabled);
        Assert.False(vm.EncryptSyncEnabled);
        Assert.Equal(T("settings.logInToSync"), vm.CloudSyncStatusText);
    }

    [Fact]
    public void 副文本_校验中离线与过期三种情形()
    {
        var f = new Fixture();
        f.SetTokenOnly();
        var vm = f.Build();
        Assert.Equal(T("settings.verifyingLoginStatus"), vm.SubText);   // 有 Token、不离线、未确认 → 校验中

        f.Seam.State = f.Seam.State with { Offline = true };
        vm.Refresh();
        Assert.Equal(T("settings.offlineServerUnreachable"), vm.SubText);

        // Token 过期消息是 App 写好的现成文案（非本页 Lang 键），原样透传
        f.Seam.State = new AccountState(null, null, null, null, null, false, false, "已过期", false, false, false, null);
        vm.Refresh();
        Assert.Equal("已过期", vm.SubText);
    }

    [Fact]
    public async Task 重新校验_离线时提示服务器不可达()
    {
        var f = new Fixture();
        f.SetTokenOnly();
        f.Seam.OfflineAfterValidate = true;
        var vm = f.Build();

        await vm.AccountActionAsync();

        Assert.Contains("validate", f.Seam.Calls);
        Assert.Contains((T("settings.serverStillUnreachable"), T("common.logIn")), f.Alerts);
        Assert.True(vm.ActionEnabled);            // 重新校验结束后恢复可用
    }

    [Fact]
    public async Task 无Token点登录_走统一入口_成功后重读并拉资料()
    {
        var f = new Fixture();
        f.Seam.StateAfterLogin = new AccountState("tok", "u1", null, null, null, false, true, null, false, false, false, null);
        f.Seam.NameAfterFetch = "新名字";
        var vm = f.Build();

        await vm.AccountActionAsync();
        await Task.Delay(30);                     // 等 fire-and-forget 的资料拉取

        Assert.Contains("startLogin", f.Seam.Calls);
        Assert.Contains("applyLoginSuccessCore", f.Seam.Calls);
        Assert.Contains("fetchUserInfo", f.Seam.Calls);
        Assert.Equal(1, f.CorpRefreshes);
        Assert.Equal(T("common.loggedIn") + "：新名字", vm.StatusText);
    }

    [Fact]
    public async Task 注销_确认后执行并刷新团队下拉()
    {
        var f = new Fixture();
        f.SetLoggedIn();
        var vm = f.Build();

        await vm.AccountActionAsync();

        Assert.Contains((T("settings.logoutConfirm"), T("common.logOut")), f.Confirms);
        Assert.Contains("logout", f.Seam.Calls);
        Assert.Equal(1, f.CorpRefreshes);
    }

    [Fact]
    public async Task 注销_用户取消则不执行()
    {
        var f = new Fixture();
        f.SetLoggedIn();
        f.ConfirmResult = false;
        var vm = f.Build();

        await vm.AccountActionAsync();

        Assert.DoesNotContain("logout", f.Seam.Calls);
        Assert.Equal(0, f.CorpRefreshes);
    }

    [Fact]
    public void 云同步_无Token时开启被拦回()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.CloudSyncOn = true;

        Assert.False(vm.CloudSyncOn);             // 回退
        Assert.Contains((T("settings.loginRequiredCloudSync"), T("common.notice")), f.Alerts);
        Assert.DoesNotContain("startSync", f.Seam.Calls);
    }

    [Fact]
    public void 云同步_开启与关闭分别落盘并启停()
    {
        var f = new Fixture();
        f.SetLoggedIn();
        var vm = f.Build();

        vm.CloudSyncOn = true;
        Assert.Contains("cloudSync:True:False", f.Seam.Calls);   // 开启 = 取消主动退出
        Assert.Contains("startSync", f.Seam.Calls);

        vm.CloudSyncOn = false;
        Assert.Contains("cloudSync:False:True", f.Seam.Calls);   // 关闭 = 主动退出
        Assert.Contains("stopSync", f.Seam.Calls);
    }

    [Fact]
    public void 加密同步_首次开启请求密码并派生()
    {
        var f = new Fixture();
        f.SetLoggedIn();
        f.Password = "pwd123";
        var vm = f.Build();

        vm.EncryptSyncOn = true;

        Assert.Contains("encrypt:True", f.Seam.Calls);
        Assert.Contains(f.Seam.Calls, c => c.StartsWith("key:P:") && c.Length > 6);   // 派生密钥并保护后落盘
        Assert.True(f.Seam.State.HasDerivedKey);
        Assert.True(f.Seam.State.SyncEncryptEnabled);
    }

    [Fact]
    public void 加密同步_取消密码或用户ID缺失则回退()
    {
        var f = new Fixture();
        f.SetLoggedIn();
        f.Password = null;                        // 用户取消
        var vm = f.Build();

        vm.EncryptSyncOn = true;
        Assert.False(vm.EncryptSyncOn);
        Assert.DoesNotContain("encrypt:True", f.Seam.Calls);

        f.Seam.State = f.Seam.State with { UserId = null };   // 用户 ID 缺失
        vm.EncryptSyncOn = true;
        Assert.False(vm.EncryptSyncOn);
        Assert.Contains((T("settings.userIdUnavailable"), T("common.notice")), f.Alerts);
    }

    [Fact]
    public void 昵称_保存与清除()
    {
        var f = new Fixture();
        f.SetLoggedIn();
        var vm = f.Build();

        vm.BeginEditNicknameCommand.Execute(null);
        Assert.True(vm.IsEditingNickname);
        Assert.Equal("老王", vm.NicknameBoxText);

        vm.NicknameBoxText = "  新昵称  ";
        vm.SaveNicknameCommand.Execute(null);
        Assert.Contains("name:新昵称", f.Seam.Calls);
        Assert.False(vm.IsEditingNickname);
        Assert.Contains("syncProfile:新昵称:<null>", f.Seam.Calls);   // 用落盘后的昵称同步后端
        Assert.Equal(1, f.CorpRefreshes);

        vm.BeginEditNicknameCommand.Execute(null);
        vm.NicknameBoxText = "   ";
        vm.SaveNicknameCommand.Execute(null);
        Assert.Contains("name:<null>", f.Seam.Calls);                // 空 = 清除
    }

    [Fact]
    public void 头像_成功与失败两路()
    {
        var f = new Fixture();
        f.SetLoggedIn();
        f.AvatarFile = @"C:\a.png";
        var vm = f.Build();

        vm.PickAvatarCommand.Execute(null);
        Assert.Contains(@"avatar:b64:C:\a.png", f.Seam.Calls);
        Assert.Contains(@"uploadAvatar:b64:C:\a.png", f.Seam.Calls);
        Assert.Equal(@"b64:C:\a.png", f.Seam.State.Avatar);

        f.Seam.PrepareAvatarThrows = true;
        vm.PickAvatarCommand.Execute(null);
        Assert.Single(f.Alerts);
        Assert.Contains(T("settings.failedToLoadAvatar"), f.Alerts[0].Msg);
    }

    [Fact]
    public void 备份_创建的两路提示()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.BackupCommand.Execute(null);
        Assert.Contains((T("settings.localBackupCreated"), T("common.backup")), f.Alerts);

        f.Seam.CreateBackupResult = false;
        vm.BackupCommand.Execute(null);
        Assert.Contains((T("settings.backupFailedPleaseRetry"), T("common.backup")), f.Alerts);
    }

    [Fact]
    public void 恢复最近备份_无备份与取消两路均不恢复()
    {
        var f = new Fixture();
        var vm = f.Build();

        f.Seam.HasBackup = false;
        vm.RestoreLastBackupCommand.Execute(null);
        Assert.Contains((T("settings.noLocalBackupsAvailable"), T("common.restore")), f.Alerts);

        f.Seam.HasBackup = true;
        f.ConfirmResult = false;
        vm.RestoreLastBackupCommand.Execute(null);
        Assert.DoesNotContain("restoreLocal", f.Seam.Calls);
    }

    [Fact]
    public void 恢复_本地与文件两条路径的结果提示()
    {
        var f = new Fixture();
        f.Seam.HasBackup = true;
        f.BackupFile = @"C:\b.zip";
        var vm = f.Build();

        vm.RestoreLastBackupCommand.Execute(null);
        Assert.Contains("restoreLocal", f.Seam.Calls);
        Assert.Contains((SideDesk.Framework.Lang.TF("settings.restoreConfigFilesDone", 3), T("common.restore")), f.Alerts);

        f.Seam.RestoreFromFileResult = -1;
        vm.RestoreFromFileCommand.Execute(null);
        Assert.Contains(@"restoreFile:C:\b.zip", f.Seam.Calls);
        Assert.Contains((T("settings.restoreFailedPleaseRetry"), T("common.restore")), f.Alerts);

        f.BackupFile = null;                       // 用户在对话框里取消
        var before = f.Seam.Calls.Count;
        vm.RestoreFromFileCommand.Execute(null);
        Assert.Equal(before, f.Seam.Calls.Count);
    }

    [Fact]
    public void 导出_成功与异常两路()
    {
        var f = new Fixture();
        f.ExportPath = @"C:\out.zip";
        var vm = f.Build();

        vm.ExportConfigCommand.Execute(null);
        Assert.Contains(@"export:C:\out.zip", f.Seam.Calls);
        Assert.Contains((T("settings.configurationExported"), T("common.export")), f.Alerts);

        f.Seam.ExportThrows = new InvalidOperationException("磁盘满");
        vm.ExportConfigCommand.Execute(null);
        Assert.Contains(T("settings.exportFailed") + "磁盘满", f.Alerts[^1].Msg);
    }

    [Fact]
    public async Task 云端恢复_三种计数分别提示()
    {
        var f = new Fixture();
        var vm = f.Build();

        f.Seam.RestoreSettingsResult = 4;
        await vm.RestoreSettingsAsync();
        Assert.Contains((SideDesk.Framework.Lang.TF("settings.restoredSettings", 4), T("common.done")), f.Alerts);
        Assert.True(vm.RestoreSettingsEnabled);    // 结束后恢复可用

        f.Seam.RestoreSettingsResult = 0;
        await vm.RestoreSettingsAsync();
        Assert.Contains((T("settings.noSyncedSettingsFound"), T("common.notice")), f.Alerts);

        f.Seam.RestoreSettingsResult = -1;
        await vm.RestoreSettingsAsync();
        Assert.Contains((T("settings.restoreFailedPleaseCheck"), T("common.failed")), f.Alerts);
    }

    [Fact]
    public async Task 云端恢复_用户取消则不请求()
    {
        var f = new Fixture();
        f.ConfirmResult = false;
        var vm = f.Build();

        await vm.RestoreSettingsAsync();

        Assert.DoesNotContain("restoreSettings", f.Seam.Calls);
    }

    [Fact]
    public async Task 立即同步_期间禁用结束后按Token恢复()
    {
        var f = new Fixture();
        f.SetLoggedIn();
        var vm = f.Build();

        await vm.SyncNowAsync();

        Assert.Contains("syncNow", f.Seam.Calls);
        Assert.True(vm.SyncNowEnabled);            // 仍有 Token → 恢复可用
    }

    [Fact]
    public void 状态回调_更新同步状态文本()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.OnCloudSyncStatus("正在同步 3/5…");

        Assert.Equal("正在同步 3/5…", vm.CloudSyncStatusText);
    }

    [Fact]
    public void 资料区_昵称首字与头像解码()
    {
        var f = new Fixture();
        f.SetLoggedIn(name: "alice", avatar: "AAA");
        var vm = f.Build();

        Assert.Equal("alice", vm.NicknameDisplay);
        Assert.True(vm.NicknameIsSet);
        Assert.Equal("A", vm.AvatarFallbackText);
        Assert.Equal("IMG:AAA", vm.AvatarImage);
        Assert.True(vm.AvatarHasImage);

        // 解码失败与无昵称两路
        f.Seam.State = f.Seam.State with { Name = null, Avatar = "BAD" };
        vm.Refresh();
        Assert.Equal(T("common.notSet"), vm.NicknameDisplay);
        Assert.False(vm.NicknameIsSet);
        Assert.Equal("?", vm.AvatarFallbackText);
        Assert.Null(vm.AvatarImage);
        Assert.False(vm.AvatarHasImage);
    }

    [Fact]
    public void 备份状态_按最近备份时间渲染()
    {
        var f = new Fixture();
        var vm = f.Build();
        Assert.Equal(T("settings.noLocalBackupYet"), vm.BackupStatusText);
        Assert.False(vm.RestoreLastBackupEnabled);

        f.Seam.BackupTime = new DateTime(2026, 10, 2, 8, 30, 0);
        vm.RefreshBackup();
        Assert.Equal(SideDesk.Framework.Lang.TF("settings.latestBackup", f.Seam.BackupTime), vm.BackupStatusText);
        Assert.True(vm.RestoreLastBackupEnabled);
    }

    [Fact]
    public void 再次进页面_按最新状态重读()
    {
        var f = new Fixture();
        var vm = f.Build();
        f.SetLoggedIn(name: "归来");

        vm.OnPageShown();

        Assert.True(vm.IsLoggedIn);
        Assert.Equal(T("common.loggedIn") + "：归来", vm.StatusText);
        Assert.Empty(f.Seam.Calls);
    }
}
