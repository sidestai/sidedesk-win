using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// FriendsSettingsViewModel 与三套行模型的单测（[UI-2] #72 Stage 4d 第六批）：
/// 设置-好友页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这一段是 <c>SettingsWindow.xaml.cs</c>「好友管理」region（约 430 行）加 XAML 里 15 个
/// x:Name 控件的命令式实现：行靠代码拼、删除好友挂右键菜单、反馈直接调 ThemedMessageBox、
/// 复制好友码直接摸 Clipboard，零测试覆盖。
/// 现在好友域经 <see cref="FriendsSettingsViewModel.IFriendService"/> 注入替身，
/// 登录态 / 头像下载 / 剪贴板 / 1.5 秒回退 / 线程编组全部可注入，完全脱离 WPF 与网络。
/// 测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身 —— 断言比对同一调用的结果。
/// </para>
/// </summary>
public class FriendsSettingsViewModelTests
{
    /// <summary>好友域替身：内存数据 + 调用记录 + 可注入失败</summary>
    private sealed class SpyFriends : FriendsSettingsViewModel.IFriendService
    {
        public List<FriendUser> FriendList { get; } = new();

        public List<FriendRequest> Requests { get; } = new();

        public List<FriendUser> SearchResults { get; } = new();

        public string Code { get; set; } = "CODE-1";

        public bool AllowSearch { get; set; } = true;

        public (bool ok, string msg) SetSearchableResult { get; set; } = (true, "");

        public (bool ok, string msg) HandleResult { get; set; } = (true, "");

        public (bool ok, string msg) RemoveResult { get; set; } = (true, "");

        public (bool ok, string msg) AddResult { get; set; } = (true, "");

        public string? RefreshCodeValue { get; set; } = "CODE-2";

        public int RequestListCalls { get; private set; }

        public List<string> HandleCalls { get; } = new();

        public List<string> RemoveCalls { get; } = new();

        public List<string> SearchCalls { get; } = new();

        public List<string> AddCalls { get; } = new();

        public List<bool> SetSearchableCalls { get; } = new();

        public Task<List<FriendUser>?> GetFriendListAsync() => Task.FromResult<List<FriendUser>?>(FriendList);

        public Task<List<FriendRequest>?> GetRequestsAsync()
        {
            RequestListCalls++;
            return Task.FromResult<List<FriendRequest>?>(Requests);
        }

        public Task<(bool ok, string msg)> HandleRequestAsync(string requestId, string action)
        {
            HandleCalls.Add($"{requestId}:{action}");
            return Task.FromResult(HandleResult);
        }

        public Task<(bool ok, string msg)> RemoveFriendAsync(string friendUserId)
        {
            RemoveCalls.Add(friendUserId);
            FriendList.RemoveAll(u => u.UserId == friendUserId);
            return Task.FromResult(RemoveResult);
        }

        public Task<List<FriendUser>?> SearchUserAsync(string keyword)
        {
            SearchCalls.Add(keyword);
            return Task.FromResult<List<FriendUser>?>(SearchResults);
        }

        public Task<(bool ok, string msg)> AddFriendAsync(string friendUserId)
        {
            AddCalls.Add(friendUserId);
            return Task.FromResult(AddResult);
        }

        public Task<(string? code, bool allowSearch)> GetMyCodeAsync()
            => Task.FromResult<(string?, bool)>((Code, AllowSearch));

        public Task<string?> RefreshCodeAsync() => Task.FromResult(RefreshCodeValue);

        public Task<(bool ok, string msg)> SetSearchableAsync(bool allow)
        {
            SetSearchableCalls.Add(allow);
            return Task.FromResult(SetSearchableResult);
        }
    }

    private static FriendUser User(string nick, string userName = "u1", string userId = "id-1", int online = 1)
        => new() { UserId = userId, NickName = nick, UserName = userName, Avatar = "https://x/a.png", IsOnline = online };

    /// <summary>装配好的测试夹具</summary>
    private sealed class Fixture
    {
        public SpyFriends Friends { get; } = new();

        public bool LoggedIn { get; set; } = true;

        public bool InlineInvoke { get; set; } = true;

        public List<Action> Marshalled { get; } = new();

        public List<TimeSpan> Delays { get; } = new();

        public List<string> Copied { get; } = new();

        public int FocusCalls { get; private set; }

        public bool ConfirmResult { get; set; } = true;

        public List<(string Message, string Title)> Confirms { get; } = new();

        public List<(string Title, string Message)> Messages { get; } = new();

        public object Avatar { get; } = new object();

        public List<string> AvatarRequests { get; } = new();

        public FriendsSettingsViewModel Build(Func<TimeSpan, Task>? delay = null) => new(
            friends: Friends,
            isLoggedIn: () => LoggedIn,
            loadAvatarAsync: url =>
            {
                AvatarRequests.Add(url ?? "");
                return Task.FromResult<object?>(Avatar);
            },
            uiInvoke: action =>
            {
                Marshalled.Add(action);
                if (InlineInvoke) action();
            },
            delay: delay ?? (t => { Delays.Add(t); return Task.CompletedTask; }))
        {
            Confirm = (message, title) =>
            {
                Confirms.Add((message, title));
                return ConfirmResult;
            },
            ShowMessage = (title, message) => Messages.Add((title, message)),
            CopyText = text => Copied.Add(text),
            FocusSearch = () => FocusCalls++,
        };
    }

    [Fact]
    public void 未登录进页面_清空各区块并提示登录()
    {
        var f = new Fixture { LoggedIn = false };
        f.Friends.FriendList.Add(User("张三"));
        var vm = f.Build();

        vm.OnPageShown();

        Assert.False(vm.IsLoggedIn);
        Assert.Equal(Lang.T("settings.loginRequiredFriendFeatures"), vm.Subtitle);
        Assert.False(vm.IsFriendCodeVisible);
        Assert.Empty(vm.Friends);
        Assert.False(vm.HasRequests);
        Assert.Equal(0, f.Friends.RequestListCalls);        // 未登录不请求接口
    }

    [Fact]
    public void 已登录进页面_刷新好友请求与好友码()
    {
        var f = new Fixture();
        f.Friends.FriendList.Add(User("张三"));
        f.Friends.Requests.Add(new FriendRequest { Id = "r1", FromUser = User("李四", "lisi", "id-2") });
        var vm = f.Build();

        vm.OnPageShown();

        Assert.True(vm.IsLoggedIn);
        Assert.Equal(Lang.T("settings.friendSearchHint"), vm.Subtitle);
        Assert.Single(vm.Friends);
        Assert.True(vm.HasRequests);
        Assert.Single(vm.Requests);
        Assert.True(vm.IsFriendCodeVisible);
        Assert.Equal("CODE-1", vm.FriendCodeText);
        Assert.True(vm.AllowFriendSearch);
    }

    [Fact]
    public void 列表与请求为空_显示空态与收起请求区()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.OnPageShown();

        Assert.True(vm.HasNoFriends);
        Assert.False(vm.HasRequests);
        Assert.Empty(vm.Requests);
    }

    [Fact]
    public void 行模型_首字母与稳定底色()
    {
        var f = new Fixture();
        f.Friends.FriendList.Add(User("张三"));
        f.Friends.FriendList.Add(User("😀张三", "u2", "id-2"));
        f.Friends.FriendList.Add(User("   ", "u3", "id-3"));
        var vm = f.Build();

        vm.OnPageShown();

        Assert.Equal("张", vm.Friends[0].Initial);
        Assert.Equal("😀张三".Substring(0, 2), vm.Friends[1].Initial);   // 首字符是代理对时取两个 char
        Assert.Equal("?", vm.Friends[2].Initial);                          // 空白
        Assert.Equal("@u1", vm.Friends[0].Handle);
        Assert.True(vm.Friends[0].IsOnline);
        Assert.Equal(Lang.T("common.online"), vm.Friends[0].OnlineTooltip);

        // 同昵称稳定同色，且是十六进制串（XAML 的 Brush 转换器直接吃）
        string color = vm.Friends[0].AvatarColor;
        Assert.StartsWith("#", color);
        Assert.Equal(6 + 1, color.Length);
    }

    [Fact]
    public void 头像异步到达_回填到行()
    {
        var f = new Fixture();
        f.Friends.FriendList.Add(User("张三"));
        var vm = f.Build();

        vm.OnPageShown();

        Assert.Equal(new[] { "https://x/a.png" }, f.AvatarRequests);
        Assert.Same(f.Avatar, vm.Friends[0].Avatar);
    }

    [Fact]
    public async Task 搜索_未登录_提示且不请求()
    {
        var f = new Fixture { LoggedIn = false };
        var vm = f.Build();
        vm.OnPageShown();

        vm.SearchKeyword = "张三";
        await vm.SearchAsync();

        Assert.Empty(f.Friends.SearchCalls);
        Assert.Equal(Lang.T("settings.loginRequiredSearchFriends"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 搜索_空关键词不请求_有结果与无结果分别落状态()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.OnPageShown();

        vm.SearchKeyword = "   ";
        await vm.SearchAsync();
        Assert.Empty(f.Friends.SearchCalls);

        vm.SearchKeyword = "张";
        await vm.SearchAsync();
        Assert.Equal(new[] { "张" }, f.Friends.SearchCalls);
        Assert.True(vm.HasNoSearchResults);

        f.Friends.SearchResults.Add(User("张三"));
        await vm.SearchAsync();
        Assert.False(vm.HasNoSearchResults);
        Assert.Single(vm.SearchResults);
    }

    [Fact]
    public async Task 添加好友_调用接口并刷新请求列表()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.OnPageShown();
        int before = f.Friends.RequestListCalls;

        vm.SearchResults.Add(new FriendSearchRowViewModel(User("张三")));
        await vm.AddFriendAsync(vm.SearchResults[0]);

        Assert.Equal(new[] { "id-1" }, f.Friends.AddCalls);
        Assert.Equal(before + 1, f.Friends.RequestListCalls);
        Assert.Equal(Lang.T("settings.friendRequestSent"), f.Messages[^1].Message);
    }

    [Fact]
    public void 添加好友_失败走默认失败文案()
    {
        var f = new Fixture();
        f.Friends.AddResult = (false, "");
        var vm = f.Build();

        vm.AddFriendCommand.Execute(new FriendSearchRowViewModel(User("张三")));

        Assert.Equal(Lang.T("system.sendFailed"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 同意请求_处理成功并刷新请求与好友()
    {
        var f = new Fixture();
        f.Friends.Requests.Add(new FriendRequest { Id = "r1", FromUser = User("李四") });
        f.Friends.FriendList.Add(User("李四"));   // 同意后对方成为好友
        var vm = f.Build();
        vm.OnPageShown();
        var row = vm.Requests[0];

        await vm.HandleRequestAsync(row, accept: true);

        Assert.Equal(new[] { "r1:accept" }, f.Friends.HandleCalls);
        Assert.True(vm.HasRequests);          // 重新拉取后替身仍返回同一条
        Assert.Single(vm.Friends);            // 同意后刷新好友列表
    }

    [Fact]
    public async Task 拒绝请求_失败提示服务端消息()
    {
        var f = new Fixture();
        f.Friends.HandleResult = (false, "服务端说不行");
        var vm = f.Build();
        vm.OnPageShown();
        var row = new FriendRequestRowViewModel(new FriendRequest { Id = "r9", FromUser = User("李四") });

        await vm.HandleRequestAsync(row, accept: false);

        Assert.Equal(new[] { "r9:reject" }, f.Friends.HandleCalls);
        Assert.Equal("服务端说不行", f.Messages[^1].Message);
    }

    [Fact]
    public async Task 删除好友_确认后调接口并刷新()
    {
        var f = new Fixture();
        f.Friends.FriendList.Add(User("张三"));
        var vm = f.Build();
        vm.OnPageShown();
        var row = vm.Friends[0];

        await vm.RemoveFriendAsync(row);

        Assert.Equal(Lang.TF("settings.deleteFriendConfirm", "张三"), f.Confirms[0].Message);
        Assert.Equal(Lang.T("common.confirm"), f.Confirms[0].Title);
        Assert.Equal(new[] { "id-1" }, f.Friends.RemoveCalls);
        Assert.True(vm.HasNoFriends);        // 替身随之移除，列表重新拉取后为空
    }

    [Fact]
    public async Task 删除好友_取消_不调接口()
    {
        var f = new Fixture { ConfirmResult = false };
        f.Friends.FriendList.Add(User("张三"));
        var vm = f.Build();
        vm.OnPageShown();

        await vm.RemoveFriendAsync(vm.Friends[0]);

        Assert.Empty(f.Friends.RemoveCalls);
        Assert.Single(vm.Friends);
    }

    [Fact]
    public async Task 关闭允许搜索_取消确认_勾选回滚且不调接口()
    {
        var f = new Fixture { ConfirmResult = false };
        var vm = f.Build();
        vm.OnPageShown();
        Assert.True(vm.AllowFriendSearch);

        vm.AllowFriendSearch = false;
        await Task.Yield();

        Assert.True(vm.AllowFriendSearch);
        Assert.Empty(f.Friends.SetSearchableCalls);
    }

    [Fact]
    public async Task 关闭允许搜索_确认后成功_好友码卡收起()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.OnPageShown();
        Assert.True(vm.AllowFriendSearch);

        f.Friends.AllowSearch = false;      // 服务端随后返回「不可被搜索」
        vm.AllowFriendSearch = false;
        await Task.Yield();

        Assert.Equal(new[] { false }, f.Friends.SetSearchableCalls);
        Assert.False(vm.AllowFriendSearch);
        Assert.False(vm.IsFriendCodeVisible);
    }


    [Fact]
    public async Task 关闭允许搜索_服务失败_回滚勾选并提示()
    {
        var f = new Fixture();
        f.Friends.SetSearchableResult = (false, "");
        var vm = f.Build();
        vm.OnPageShown();

        vm.AllowFriendSearch = false;
        await Task.Yield();

        Assert.True(vm.AllowFriendSearch);
        Assert.Equal(Lang.T("common.failedToSet"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 更换好友码_确认后更新_失败给默认文案()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.OnPageShown();

        await vm.RefreshCodeAsync();
        Assert.Equal("CODE-2", vm.FriendCodeText);

        f.Friends.RefreshCodeValue = null;
        await vm.RefreshCodeAsync();
        Assert.Equal(Lang.T("settings.failedToChangePlease"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 更换好友码_取消_不调接口()
    {
        var f = new Fixture { ConfirmResult = false };
        var vm = f.Build();
        vm.OnPageShown();
        string original = vm.FriendCodeText;

        await vm.RefreshCodeAsync();

        Assert.Equal(original, vm.FriendCodeText);
        Assert.Empty(f.Friends.SetSearchableCalls);
    }

    [Fact]
    public async Task 复制好友码_写入剪贴板并短暂改成已复制()
    {
        var f = new Fixture();
        var tcs = new TaskCompletionSource();
        var requested = new List<TimeSpan>();
        var vm = f.Build(delay: t =>
        {
            requested.Add(t);
            return tcs.Task;
        });
        vm.OnPageShown();

        vm.CopyCode();

        Assert.Equal(new[] { "CODE-1" }, f.Copied);
        Assert.Equal(Lang.T("common.copied"), vm.CopyButtonText);
        Assert.Equal(TimeSpan.FromSeconds(1.5), Assert.Single(requested));

        tcs.SetResult();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (vm.CopyButtonText != Lang.T("common.copy") && sw.ElapsedMilliseconds < 2000) await Task.Delay(10);
        Assert.Equal(Lang.T("common.copy"), vm.CopyButtonText);
    }

    [Fact]
    public void 复制好友码_仍是加载中或失败文案_不复制()
    {
        var f = new Fixture();
        f.Friends.Code = "";
        var vm = f.Build();
        vm.OnPageShown();

        Assert.Equal(Lang.T("common.failedToFetch"), vm.FriendCodeText);
        vm.CopyCode();

        Assert.Empty(f.Copied);
    }

    [Fact]
    public void 展开搜索_再点收起_展开时聚焦输入框()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.ToggleSearchCommand.Execute(null);
        Assert.True(vm.IsSearchOpen);
        Assert.Equal(1, f.FocusCalls);

        vm.ToggleSearchCommand.Execute(null);
        Assert.False(vm.IsSearchOpen);
        Assert.Equal(1, f.FocusCalls);
    }

    [Fact]
    public void 头像回填_经注入的编组器回主线程()
    {
        var f = new Fixture { InlineInvoke = false };
        f.Friends.FriendList.Add(User("张三"));
        var vm = f.Build();

        vm.OnPageShown();

        Assert.Null(vm.Friends[0].Avatar);      // 未经编组器执行前不落头像
        Assert.NotEmpty(f.Marshalled);

        foreach (var action in f.Marshalled) action();

        Assert.Same(f.Avatar, vm.Friends[0].Avatar);
    }

    [Fact]
    public void 行命令_参数不是行模型时安静返回()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.RemoveFriendCommand.Execute(null);
        vm.AddFriendCommand.Execute("不是行");
        vm.AcceptRequestCommand.Execute(null);
        vm.RejectRequestCommand.Execute(null);

        Assert.Empty(f.Friends.RemoveCalls);
        Assert.Empty(f.Friends.AddCalls);
        Assert.Empty(f.Friends.HandleCalls);
    }
}
