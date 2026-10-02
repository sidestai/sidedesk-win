using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// DeveloperSettingsViewModel / ApiKeyRowViewModel 单测（[UI-2] #72 Stage 4d）：
/// 设置-开发者页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这一段是 <c>SettingsWindow.ApiKey.cs</c> 的命令式实现（建行、剪贴板、对话框全耦合在
/// 窗口里），零测试覆盖；现在密钥服务、账号 token、剪贴板、延时、对话框全部经构造参数
/// 与属性注入替身，故完全脱离 WPF、网络与剪贴板。
/// 测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身 —— 断言因此比对「同一键的调用结果」。
/// </para>
/// </summary>
public class DeveloperSettingsViewModelTests
{
    private static ApiKeyInfo MakeKey(
        int id = 1, string name = "备注", string prefix = "sk-abcd",
        int? corpId = null, string? corpCode = null, string? corpName = null,
        string scope = "", DateTime? expiresAt = null, DateTime? lastUsedAt = null)
        => new()
        {
            Id = id,
            Name = name,
            Prefix = prefix,
            CorpId = corpId,
            CorpCode = corpCode,
            CorpName = corpName,
            Scope = scope,
            ExpiresAt = expiresAt,
            LastUsedAt = lastUsedAt,
        };

    /// <summary>外部依赖替身：取数/创建/删除/账号 token/剪贴板/延时六个注入点全换成记录器</summary>
    private sealed class Spy
    {
        public List<(string Name, string? CorpId)> CreateArgs { get; } = new();
        public List<int> Deleted { get; } = new();
        public List<string> Copied { get; } = new();
        public List<(string Title, string Message)> Messages { get; } = new();
        public List<(string Message, string Title)> Confirms { get; } = new();
        public int ListCalls { get; private set; }

        /// <summary>列表返回；默认空列表</summary>
        public List<ApiKeyInfo>? Keys { get; set; } = new();

        /// <summary>列表替身；为 null 时返回 <see cref="Keys"/></summary>
        public Func<Task<List<ApiKeyInfo>?>>? ListOverride { get; set; }

        /// <summary>创建替身；为 null 时返回成功并给出固定密钥</summary>
        public Func<string, string?, Task<(bool ok, string msg, string key)>>? CreateOverride { get; set; }

        /// <summary>删除替身；为 null 时返回成功</summary>
        public Func<int, Task<(bool ok, string msg)>>? DeleteOverride { get; set; }

        /// <summary>「已复制」复位延时的闸门；为 null 时立即返回</summary>
        public TaskCompletionSource<bool>? Gate { get; set; }

        /// <summary>账号 token；null 表示未登录</summary>
        public string? Token { get; set; } = "token";

        /// <summary>新建对话框的返回；null 表示用户取消</summary>
        public ApiKeyDraft? Draft { get; set; } = new("我的密钥", null);

        /// <summary>删除确认的返回</summary>
        public bool ConfirmResult { get; set; } = true;

        public DeveloperSettingsViewModel Build()
        {
            var vm = new DeveloperSettingsViewModel(
                ListKeysAsync,
                (name, corpId) => CreateOverride is null ? RecordCreate(name, corpId) : CreateOverride(name, corpId),
                id => DeleteOverride is null ? RecordDelete(id) : DeleteOverride(id),
                () => Token,
                text => Copied.Add(text),
                _ => Gate?.Task ?? Task.CompletedTask);
            vm.ShowMessage = (title, message) => Messages.Add((title, message));
            vm.ConfirmDelete = (message, title) => { Confirms.Add((message, title)); return ConfirmResult; };
            vm.PickKeyDraft = () => Task.FromResult(Draft);
            return vm;
        }

        private Task<List<ApiKeyInfo>?> ListKeysAsync()
        {
            ListCalls++;
            return ListOverride is null ? Task.FromResult(Keys) : ListOverride();
        }

        private Task<(bool ok, string msg, string key)> RecordCreate(string name, string? corpId)
        {
            CreateArgs.Add((name, corpId));
            return Task.FromResult((true, "", "sk-test-key"));
        }

        private Task<(bool ok, string msg)> RecordDelete(int id)
        {
            Deleted.Add(id);
            return Task.FromResult((true, ""));
        }
    }

    // ===== 登录态与列表 =====

    [Fact]
    public void OnPageShown_未登录_只显示提示且不拉列表()
    {
        var spy = new Spy { Token = null };
        var vm = spy.Build();

        vm.OnPageShown();

        Assert.False(vm.IsLoggedIn);
        Assert.False(vm.HasEmptyText);
        Assert.Empty(vm.Keys);
        Assert.Equal(0, spy.ListCalls);
    }

    [Fact]
    public async Task OnPageShown_未登录_清掉上次会话的密钥展示()
    {
        var spy = new Spy();
        var vm = spy.Build();
        await vm.CreateAsync(); // 先造出「完整密钥仅显示一次」的展示框
        Assert.True(vm.HasCreatedKey);

        spy.Token = null;
        vm.OnPageShown();

        Assert.False(vm.HasCreatedKey);
    }

    [Fact]
    public async Task OnPageShown_已登录_拉取列表并建行()
    {
        var spy = new Spy
        {
            Keys = new List<ApiKeyInfo> { MakeKey(id: 1, name: "一号"), MakeKey(id: 2, name: "二号") },
        };
        var vm = spy.Build();

        vm.OnPageShown();
        await vm.LoadAsync(); // OnPageShown 内是即发即忘，测试里显式等一次

        Assert.True(vm.IsLoggedIn);
        Assert.False(vm.HasEmptyText);
        Assert.Equal(2, vm.Keys.Count);
        Assert.Equal(1, vm.Keys[0].Id);
        Assert.Equal(2, vm.Keys[1].Id);
        Assert.True(spy.ListCalls >= 1);
    }

    [Fact]
    public async Task LoadAsync_空列表_用还没有密钥文案()
    {
        var spy = new Spy { Keys = new List<ApiKeyInfo>() };
        var vm = spy.Build();

        await vm.LoadAsync();

        Assert.True(vm.HasEmptyText);
        Assert.Equal(Lang.T("settings.apiKey.noKeysHint"), vm.EmptyText);
        Assert.Empty(vm.Keys);
    }

    [Fact]
    public async Task LoadAsync_失败_用加载失败重试文案()
    {
        var spy = new Spy { Keys = null };
        var vm = spy.Build();

        await vm.LoadAsync();

        Assert.True(vm.HasEmptyText);
        Assert.Equal(Lang.T("settings.apiKey.loadFailedRetry"), vm.EmptyText);
    }

    [Fact]
    public async Task LoadAsync_重入_不重复请求()
    {
        var gate = new TaskCompletionSource<List<ApiKeyInfo>?>();
        var spy = new Spy { ListOverride = () => gate.Task };
        var vm = spy.Build();

        var first = vm.LoadAsync();
        await vm.LoadAsync(); // 重入：立即返回

        Assert.Equal(1, spy.ListCalls);

        gate.SetResult(new List<ApiKeyInfo> { MakeKey() });
        await first;
        Assert.Single(vm.Keys);
    }

    // ===== 新建 =====

    [Fact]
    public void CreateCommand_未接对话框_不可用()
    {
        var spy = new Spy();
        var vm = spy.Build();
        vm.PickKeyDraft = null;
        vm.OnPageShown();

        Assert.False(vm.CreateCommand.CanExecute(null));
    }

    [Fact]
    public async Task CreateCommand_已登录_可用()
    {
        var spy = new Spy();
        var vm = spy.Build();
        vm.OnPageShown();
        await vm.LoadAsync();

        Assert.True(vm.CreateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Create_留空名称_用默认备注并展示完整密钥()
    {
        var spy = new Spy { Draft = new ApiKeyDraft("", "corp-1") };
        var vm = spy.Build();

        await vm.CreateAsync();

        var (name, corpId) = Assert.Single(spy.CreateArgs);
        Assert.Equal(Lang.T("settings.apiKey.title"), name);
        Assert.Equal("corp-1", corpId);
        Assert.True(vm.HasCreatedKey);
        Assert.Equal("sk-test-key", vm.CreatedKey);
        Assert.Equal(1, spy.ListCalls); // 建完即刷新列表
        Assert.Empty(spy.Messages);
    }

    [Fact]
    public async Task Create_用户取消_不调后端也不展示()
    {
        var spy = new Spy { Draft = null };
        var vm = spy.Build();

        await vm.CreateAsync();

        Assert.Empty(spy.CreateArgs);
        Assert.False(vm.HasCreatedKey);
        Assert.Equal(0, spy.ListCalls);
    }

    [Fact]
    public async Task Create_后端失败_弹提示且不展示密钥()
    {
        var spy = new Spy
        {
            CreateOverride = (_, _) => Task.FromResult((false, "达到上限", "")),
        };
        var vm = spy.Build();

        await vm.CreateAsync();

        var (title, message) = Assert.Single(spy.Messages);
        Assert.Equal(Lang.T("common.notice"), title);
        Assert.Equal("达到上限", message);
        Assert.False(vm.HasCreatedKey);
        Assert.Equal(0, spy.ListCalls);
    }

    [Fact]
    public async Task Create_后端失败且无消息_用兜底文案()
    {
        var spy = new Spy { CreateOverride = (_, _) => Task.FromResult((false, "", "")) };
        var vm = spy.Build();

        await vm.CreateAsync();

        Assert.Equal(Lang.T("settings.apiKey.createFailed"), Assert.Single(spy.Messages).Message);
    }

    // ===== 删除 =====

    [Fact]
    public async Task Delete_未确认_不调后端()
    {
        var spy = new Spy { ConfirmResult = false };
        var vm = spy.Build();

        await vm.DeleteAsync(new ApiKeyRowViewModel(MakeKey(id: 7)));

        Assert.Empty(spy.Deleted);
        Assert.Equal(0, spy.ListCalls);
        var (message, title) = Assert.Single(spy.Confirms);
        Assert.Equal(Lang.T("settings.apiKey.deleteConfirm"), message);
        Assert.Equal(Lang.T("settings.apiKey.deleteKey"), title);
    }

    [Fact]
    public async Task Delete_确认后_按行ID删除并刷新()
    {
        var spy = new Spy();
        var vm = spy.Build();

        await vm.DeleteAsync(new ApiKeyRowViewModel(MakeKey(id: 7)));

        Assert.Equal(7, Assert.Single(spy.Deleted));
        Assert.Equal(1, spy.ListCalls);
        Assert.Empty(spy.Messages);
    }

    [Fact]
    public async Task Delete_传null_直接忽略()
    {
        var spy = new Spy();
        var vm = spy.Build();

        await vm.DeleteAsync(null);

        Assert.Empty(spy.Confirms);
        Assert.Empty(spy.Deleted);
    }

    [Fact]
    public async Task Delete_后端失败_弹提示且不刷新()
    {
        var spy = new Spy { DeleteOverride = _ => Task.FromResult((false, "")) };
        var vm = spy.Build();

        await vm.DeleteAsync(new ApiKeyRowViewModel(MakeKey(id: 7)));

        Assert.Equal(Lang.T("common.deletionFailed"), Assert.Single(spy.Messages).Message);
        Assert.Equal(Lang.T("common.notice"), spy.Messages[0].Title);
        Assert.Equal(0, spy.ListCalls);
    }

    // ===== 复制 =====

    [Fact]
    public async Task CopyCreatedKey_写剪贴板_延时后复位标志()
    {
        var spy = new Spy { Gate = new TaskCompletionSource<bool>() };
        var vm = spy.Build();
        await vm.CreateAsync();

        var task = vm.CopyCreatedKeyAsync();

        Assert.Equal("sk-test-key", Assert.Single(spy.Copied));
        Assert.True(vm.IsCreatedKeyCopied);

        spy.Gate.SetResult(true);
        await task;
        Assert.False(vm.IsCreatedKeyCopied);
    }

    [Fact]
    public async Task CopyCreatedKey_没有密钥_不写剪贴板()
    {
        var spy = new Spy();
        var vm = spy.Build();

        await vm.CopyCreatedKeyAsync();

        Assert.Empty(spy.Copied);
        Assert.False(vm.CopyCreatedKeyCommand.CanExecute(null));
    }

    [Fact]
    public async Task CopyCorpCode_团队密钥_写密文并复位该行标志()
    {
        var spy = new Spy { Gate = new TaskCompletionSource<bool>() };
        var vm = spy.Build();
        var row = new ApiKeyRowViewModel(MakeKey(corpId: 5, corpCode: "ENC-123"));

        Assert.True(vm.CopyCorpCodeCommand.CanExecute(row));

        var task = vm.CopyCorpCodeAsync(row);

        Assert.Equal("ENC-123", Assert.Single(spy.Copied));
        Assert.True(row.IsCorpCodeCopied);

        spy.Gate.SetResult(true);
        await task;
        Assert.False(row.IsCorpCodeCopied);
    }

    [Fact]
    public async Task CopyCorpCode_个人密钥_不可复制()
    {
        var spy = new Spy();
        var vm = spy.Build();
        var row = new ApiKeyRowViewModel(MakeKey());

        Assert.False(vm.CopyCorpCodeCommand.CanExecute(row));

        await vm.CopyCorpCodeAsync(row);

        Assert.Empty(spy.Copied);
        Assert.False(row.IsCorpCodeCopied);
    }

    // ===== 隐藏测试面板的 F12 揭示 =====

    [Fact]
    public void OnF12Pressed_本页可见_满十次揭示()
    {
        var vm = new Spy().Build();
        vm.IsPageVisible = true;

        for (int i = 0; i < 9; i++) vm.OnF12Pressed();
        Assert.False(vm.IsTestPanelVisible);

        vm.OnF12Pressed();
        Assert.True(vm.IsTestPanelVisible);
    }

    [Fact]
    public void OnF12Pressed_本页不可见_不计数()
    {
        var vm = new Spy().Build();
        vm.IsPageVisible = false;

        for (int i = 0; i < 12; i++) vm.OnF12Pressed();
        Assert.False(vm.IsTestPanelVisible);

        // 离开时按的次数不算数：回到本页后仍需连按 10 次
        vm.IsPageVisible = true;
        for (int i = 0; i < 9; i++) vm.OnF12Pressed();
        Assert.False(vm.IsTestPanelVisible);
        vm.OnF12Pressed();
        Assert.True(vm.IsTestPanelVisible);
    }

    [Fact]
    public void OnF12Pressed_揭示后_再按不重复触发()
    {
        var vm = new Spy().Build();
        vm.IsPageVisible = true;

        for (int i = 0; i < 20; i++) vm.OnF12Pressed();

        Assert.True(vm.IsTestPanelVisible);
    }

    [Fact]
    public void NotificationTest_构造时即就绪()
    {
        var vm = new Spy().Build();

        Assert.NotNull(vm.NotificationTest);
        Assert.NotNull(vm.NotificationTest.SendCommand);
    }

    // ===== 行数据（ApiKeyRowViewModel） =====

    [Fact]
    public void 行_个人密钥_标题带前缀且无密文行()
    {
        var row = new ApiKeyRowViewModel(MakeKey(name: "我的密钥", prefix: "sk-abcd"));

        Assert.Equal("我的密钥  sk-abcd••••••••", row.Title);
        Assert.False(row.HasCorpCode);
        Assert.Equal("", row.CorpCode);
        Assert.Contains(Lang.T("common.personal"), row.Subtitle);
    }

    [Fact]
    public void 行_团队密钥_副标题带团队名与有效期状态()
    {
        var row = new ApiKeyRowViewModel(MakeKey(
            corpId: 5, corpCode: "ENC-123", corpName: "测试团队", scope: "read"));

        Assert.True(row.HasCorpCode);
        Assert.Equal("ENC-123", row.CorpCode);
        Assert.Contains("测试团队", row.Subtitle);
        Assert.Contains("read", row.Subtitle);
        Assert.Contains(Lang.T("settings.apiKey.neverExpires"), row.Subtitle);
        Assert.Contains(Lang.T("settings.apiKey.neverUsed"), row.Subtitle);
    }

    [Fact]
    public void 行_有团队ID但无团队名_回退显示ID()
    {
        var row = new ApiKeyRowViewModel(MakeKey(corpId: 5, corpCode: "ENC-123"));

        Assert.Contains("#5", row.Subtitle);
    }

    [Fact]
    public void 行_有有效期与最近使用_按日期呈现()
    {
        var row = new ApiKeyRowViewModel(MakeKey(
            expiresAt: new DateTime(2027, 1, 2), lastUsedAt: new DateTime(2026, 3, 4, 5, 6, 0)));

        Assert.Contains("2027-01-02", row.Subtitle);
        Assert.Contains("2026-03-04 05:06", row.Subtitle);
        Assert.Contains(Lang.T("settings.apiKey.expires"), row.Subtitle);
        Assert.Contains(Lang.T("settings.apiKey.lastUsed"), row.Subtitle);
    }

    [Fact]
    public void 行_复制标志_默认关闭()
    {
        var row = new ApiKeyRowViewModel(MakeKey(corpCode: "ENC-123"));

        Assert.False(row.IsCorpCodeCopied);
    }
}
