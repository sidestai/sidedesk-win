using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-好友页（[UI-2] #72 Stage 4d 第六批）：好友列表 / 好友请求 / 搜索添加 / 好友码。
/// <para>
/// 整改前这一页是 <c>SettingsWindow.xaml.cs</c>「好友管理」region（约 430 行）加 XAML 里 15 个
/// x:Name 控件的命令式实现：行全靠代码拼（头像圆、在线点分别是命令式建的 Ellipse 与
/// <c>System.Windows.Shapes</c>）、删除好友挂在右键 ContextMenu 里、反馈直接调
/// <c>ThemedMessageBox</c>、好友码复制直接摸 <c>Clipboard</c>，零测试覆盖。
/// </para>
/// <para>
/// 现在：好友域经 <see cref="IFriendService"/> 注入替身；登录态判定、头像下载、剪贴板、1.5 秒
/// 「已复制」回退、线程编组全部可注入，可脱离 WPF 与网络单测。
/// 头像占位色与首字母算法照搬旧实现（保证观感一致）：六色调色板 + <c>hash*31+c</c> 取模。
/// </para>
/// </summary>
public sealed class FriendsSettingsViewModel : ViewModelBase
{
    /// <summary>头像占位调色板（与整改前的 HashToColor 同款六色）</summary>
    private static readonly string[] AvatarPalette =
    {
        "#5B8FF5", // 蓝
        "#52C47B", // 绿
        "#F58B5B", // 橙
        "#9B6BF0", // 紫
        "#F06B9B", // 粉
        "#3BC4C4", // 青
    };

    // ==================== 好友域 seam ====================

    /// <summary>好友接口（默认实现转发 <see cref="FriendService"/>；单测注入替身）</summary>
    public interface IFriendService
    {
        Task<List<FriendUser>?> GetFriendListAsync();
        Task<List<FriendRequest>?> GetRequestsAsync();
        Task<(bool ok, string msg)> HandleRequestAsync(string requestId, string action);
        Task<(bool ok, string msg)> RemoveFriendAsync(string friendUserId);
        Task<List<FriendUser>?> SearchUserAsync(string keyword);
        Task<(bool ok, string msg)> AddFriendAsync(string friendUserId);
        Task<(string? code, bool allowSearch)> GetMyCodeAsync();
        Task<string?> RefreshCodeAsync();
        Task<(bool ok, string msg)> SetSearchableAsync(bool allow);
    }

    private sealed class FriendServiceSeam : IFriendService
    {
        private static FriendService Real => Composition.AppContainer.Resolve<FriendService>();

        public Task<List<FriendUser>?> GetFriendListAsync() => Real.GetFriendListAsync();

        public Task<List<FriendRequest>?> GetRequestsAsync() => Real.GetRequestsAsync();

        public Task<(bool ok, string msg)> HandleRequestAsync(string requestId, string action)
            => Real.HandleRequestAsync(requestId, action);

        public Task<(bool ok, string msg)> RemoveFriendAsync(string friendUserId) => Real.RemoveFriendAsync(friendUserId);

        public Task<List<FriendUser>?> SearchUserAsync(string keyword) => Real.SearchUserAsync(keyword);

        public Task<(bool ok, string msg)> AddFriendAsync(string friendUserId) => Real.AddFriendAsync(friendUserId);

        public Task<(string? code, bool allowSearch)> GetMyCodeAsync() => Real.GetMyCodeAsync();

        public Task<string?> RefreshCodeAsync() => Real.RefreshCodeAsync();

        public Task<(bool ok, string msg)> SetSearchableAsync(bool allow) => Real.SetSearchableAsync(allow);
    }

    /// <summary>宿主 App（读账户 token 判定登录态；非 WPF 宿主下视为未登录）</summary>
    private static App? Host => System.Windows.Application.Current as App;

    // ==================== 依赖（构造注入，默认真实实现） ====================

    private readonly IFriendService _friends;
    private readonly Func<bool> _isLoggedIn;
    private readonly Func<string?, Task<object?>> _loadAvatarAsync;
    private readonly Action<Action> _uiInvoke;
    private readonly Func<TimeSpan, Task> _delay;

    public FriendsSettingsViewModel(
        IFriendService? friends = null,
        Func<bool>? isLoggedIn = null,
        Func<string?, Task<object?>>? loadAvatarAsync = null,
        Action<Action>? uiInvoke = null,
        Func<TimeSpan, Task>? delay = null)
    {
        _friends = friends ?? new FriendServiceSeam();
        _isLoggedIn = isLoggedIn ?? (() => !string.IsNullOrEmpty(Host?.AppSettings.AccountToken));
        _loadAvatarAsync = loadAvatarAsync ?? (_ => Task.FromResult<object?>(null));
        _uiInvoke = uiInvoke ?? (action => action());
        _delay = delay ?? Task.Delay;

        ToggleSearchCommand = new RelayCommand(ToggleSearch);
        SearchCommand = new AsyncRelayCommand(SearchAsync);
        AddFriendCommand = new AsyncRelayCommand(p => AddFriendAsync(p as FriendSearchRowViewModel));
        AcceptRequestCommand = new AsyncRelayCommand(p => HandleRequestAsync(p as FriendRequestRowViewModel, accept: true));
        RejectRequestCommand = new AsyncRelayCommand(p => HandleRequestAsync(p as FriendRequestRowViewModel, accept: false));
        RemoveFriendCommand = new AsyncRelayCommand(p => RemoveFriendAsync(p as FriendRowViewModel));
        CopyCodeCommand = new RelayCommand(CopyCode);
        RefreshCodeCommand = new AsyncRelayCommand(RefreshCodeAsync);

        _copyButtonText = Lang.T("common.copy");
    }

    // ==================== 注入的窗口能力（由页面 code-behind 接线） ====================

    /// <summary>确认框（页面注入 ThemedMessageBox.Confirm 并补 owner）</summary>
    public Func<string, string, bool>? Confirm { get; set; }

    /// <summary>提示框，参数为（标题, 正文）</summary>
    public Action<string, string>? ShowMessage { get; set; }

    /// <summary>复制文本到剪贴板</summary>
    public Action<string>? CopyText { get; set; }

    /// <summary>展开搜索区后让输入框取焦点</summary>
    public Action? FocusSearch { get; set; }

    // ==================== 登录态与副标题 ====================

    private bool _isLoggedInState;
    /// <summary>已登录（未登录时搜索/好友码等入口禁用）</summary>
    public bool IsLoggedIn
    {
        get => _isLoggedInState;
        private set => SetProperty(ref _isLoggedInState, value);
    }

    private string _subtitle = "";
    /// <summary>副标题：未登录提示登录，已登录提示搜索</summary>
    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    // ==================== 好友列表 / 请求 / 搜索 ====================

    /// <summary>好友列表</summary>
    public ObservableCollection<FriendRowViewModel> Friends { get; } = new();

    private bool _hasNoFriends;
    /// <summary>没有好友（XAML 据此显示空态）</summary>
    public bool HasNoFriends
    {
        get => _hasNoFriends;
        private set => SetProperty(ref _hasNoFriends, value);
    }

    /// <summary>收到的好友请求</summary>
    public ObservableCollection<FriendRequestRowViewModel> Requests { get; } = new();

    private bool _hasRequests;
    /// <summary>有好友请求（请求区整块显隐）</summary>
    public bool HasRequests
    {
        get => _hasRequests;
        private set => SetProperty(ref _hasRequests, value);
    }

    private bool _isSearchOpen;
    /// <summary>搜索区展开</summary>
    public bool IsSearchOpen
    {
        get => _isSearchOpen;
        private set => SetProperty(ref _isSearchOpen, value);
    }

    private string _searchKeyword = "";
    /// <summary>搜索关键词</summary>
    public string SearchKeyword
    {
        get => _searchKeyword;
        set => SetProperty(ref _searchKeyword, value);
    }

    /// <summary>搜索结果</summary>
    public ObservableCollection<FriendSearchRowViewModel> SearchResults { get; } = new();

    private bool _hasNoSearchResults;
    /// <summary>搜到 0 个用户</summary>
    public bool HasNoSearchResults
    {
        get => _hasNoSearchResults;
        private set => SetProperty(ref _hasNoSearchResults, value);
    }

    // ==================== 好友码 ====================

    private bool _allowFriendSearch;
    /// <summary>允许他人搜索到我（关闭会清空好友码，需二次确认；失败自动回滚）</summary>
    public bool AllowFriendSearch
    {
        get => _allowFriendSearch;
        set
        {
            if (!SetProperty(ref _allowFriendSearch, value)) return;
            if (_suppressAllowSearch) return;
            _ = ApplyAllowSearchAsync(value);
        }
    }

    private bool _isFriendCodeVisible;
    /// <summary>好友码卡片可见（未登录或不允许被搜索时隐藏）</summary>
    public bool IsFriendCodeVisible
    {
        get => _isFriendCodeVisible;
        private set => SetProperty(ref _isFriendCodeVisible, value);
    }

    private string _friendCodeText = "";
    /// <summary>我的好友码（取不到时显示失败文案）</summary>
    public string FriendCodeText
    {
        get => _friendCodeText;
        private set => SetProperty(ref _friendCodeText, value);
    }

    private string _copyButtonText = "";
    /// <summary>复制按钮文案（复制成功后短暂变成「已复制」）</summary>
    public string CopyButtonText
    {
        get => _copyButtonText;
        private set => SetProperty(ref _copyButtonText, value);
    }

    // ==================== 命令 ====================

    /// <summary>展开/收起搜索区</summary>
    public RelayCommand ToggleSearchCommand { get; }

    /// <summary>搜索用户</summary>
    public AsyncRelayCommand SearchCommand { get; }

    /// <summary>发送好友请求</summary>
    public AsyncRelayCommand AddFriendCommand { get; }

    /// <summary>同意好友请求</summary>
    public AsyncRelayCommand AcceptRequestCommand { get; }

    /// <summary>拒绝好友请求</summary>
    public AsyncRelayCommand RejectRequestCommand { get; }

    /// <summary>删除好友（需确认）</summary>
    public AsyncRelayCommand RemoveFriendCommand { get; }

    /// <summary>复制好友码</summary>
    public RelayCommand CopyCodeCommand { get; }

    /// <summary>更换好友码（需确认）</summary>
    public AsyncRelayCommand RefreshCodeCommand { get; }

    // ==================== 页面生命周期 ====================

    /// <summary>切换到本页时调用：按登录态刷新列表 / 请求 / 好友码（与整改前的 RefreshFriendsPageAsync 同款）</summary>
    public void OnPageShown()
    {
        bool loggedIn = _isLoggedIn();
        IsLoggedIn = loggedIn;
        Subtitle = loggedIn ? Lang.T("settings.friendSearchHint") : Lang.T("settings.loginRequiredFriendFeatures");

        if (!loggedIn)
        {
            // 未登录不请求接口，清空并收起各区块
            IsFriendCodeVisible = false;
            Friends.Clear();
            Requests.Clear();
            SearchResults.Clear();
            HasRequests = false;
            HasNoFriends = false;
            HasNoSearchResults = false;
            return;
        }

        _ = RefreshAllAsync();
    }

    private async Task RefreshAllAsync()
    {
        await RefreshFriendListAsync();
        await RefreshFriendRequestsAsync();
        await RefreshMyFriendCodeAsync();
    }

    /// <summary>刷新好友列表</summary>
    public async Task RefreshFriendListAsync()
    {
        var friends = await _friends.GetFriendListAsync();
        Friends.Clear();
        if (friends == null || friends.Count == 0)
        {
            HasNoFriends = true;
            return;
        }
        HasNoFriends = false;
        foreach (var f in friends)
            Friends.Add(new FriendRowViewModel(f));
        _ = LoadAvatarsAsync(Friends);
    }

    /// <summary>刷新好友请求（没有请求时整块收起）</summary>
    public async Task RefreshFriendRequestsAsync()
    {
        var requests = await _friends.GetRequestsAsync();
        Requests.Clear();
        if (requests == null || requests.Count == 0)
        {
            HasRequests = false;
            return;
        }
        HasRequests = true;
        foreach (var r in requests)
        {
            if (r.FromUser == null) continue;
            Requests.Add(new FriendRequestRowViewModel(r));
        }
        _ = LoadAvatarsAsync(Requests);
    }

    /// <summary>刷新我的好友码与「允许被搜索」开关状态</summary>
    public async Task RefreshMyFriendCodeAsync()
    {
        var (code, allowSearch) = await _friends.GetMyCodeAsync();

        _suppressAllowSearch = true;
        AllowFriendSearch = allowSearch;
        _suppressAllowSearch = false;

        if (!allowSearch)
        {
            IsFriendCodeVisible = false;
            return;
        }
        IsFriendCodeVisible = true;
        FriendCodeText = string.IsNullOrEmpty(code) ? Lang.T("common.failedToFetch") : code;
    }

    /// <summary>切换「允许被搜索」：关闭需确认；服务端失败则回滚勾选状态</summary>
    private async Task ApplyAllowSearchAsync(bool allow)
    {
        if (!allow && Confirm is { } confirm
            && !confirm(Lang.T("settings.friendCodeDisableConfirm"), Lang.T("settings.disableBeingSearched")))
        {
            SetAllowSearchSilently(true);
            return;
        }

        var (ok, msg) = await _friends.SetSearchableAsync(allow);
        if (!ok)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), string.IsNullOrEmpty(msg) ? Lang.T("common.failedToSet") : msg);
            SetAllowSearchSilently(!allow);
            return;
        }
        await RefreshMyFriendCodeAsync();
    }

    private void SetAllowSearchSilently(bool value)
    {
        _suppressAllowSearch = true;
        AllowFriendSearch = value;
        _suppressAllowSearch = false;
    }

    /// <summary>展开/收起搜索区，展开后聚焦输入框</summary>
    public void ToggleSearch()
    {
        IsSearchOpen = !IsSearchOpen;
        if (IsSearchOpen) FocusSearch?.Invoke();
    }

    /// <summary>搜索用户</summary>
    public async Task SearchAsync()
    {
        if (!IsLoggedIn)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.loginRequiredSearchFriends"));
            return;
        }

        string keyword = SearchKeyword.Trim();
        if (keyword.Length == 0) return;

        SearchResults.Clear();
        HasNoSearchResults = false;
        var users = await _friends.SearchUserAsync(keyword);
        if (users == null || users.Count == 0)
        {
            HasNoSearchResults = true;
            return;
        }
        foreach (var u in users)
            SearchResults.Add(new FriendSearchRowViewModel(u));
        _ = LoadAvatarsAsync(SearchResults);
    }

    /// <summary>发送好友请求（成功后立刻刷新请求列表，自己加自己时可直接处理）</summary>
    public async Task AddFriendAsync(FriendSearchRowViewModel? row)
    {
        if (row == null) return;

        var (ok, msg) = await _friends.AddFriendAsync(row.UserId);
        ShowMessage?.Invoke(
            Lang.T("common.notice"),
            string.IsNullOrEmpty(msg) ? (ok ? Lang.T("settings.friendRequestSent") : Lang.T("system.sendFailed")) : msg);
        if (ok) await RefreshFriendRequestsAsync();
    }

    /// <summary>同意 / 拒绝好友请求</summary>
    public async Task HandleRequestAsync(FriendRequestRowViewModel? row, bool accept)
    {
        if (row == null) return;

        var (ok, msg) = await _friends.HandleRequestAsync(row.Id, accept ? "accept" : "reject");
        if (!ok)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), string.IsNullOrEmpty(msg) ? Lang.T("common.operationFailed") : msg);
            return;
        }

        await RefreshFriendRequestsAsync();
        if (accept) await RefreshFriendListAsync();
    }

    /// <summary>删除好友（确认后调用接口并刷新列表）</summary>
    public async Task RemoveFriendAsync(FriendRowViewModel? row)
    {
        if (row == null) return;

        if (Confirm is { } confirm
            && !confirm(Lang.TF("settings.deleteFriendConfirm", row.DisplayName), Lang.T("common.confirm")))
            return;

        var (ok, msg) = await _friends.RemoveFriendAsync(row.UserId);
        if (ok)
        {
            await RefreshFriendListAsync();
            return;
        }
        ShowMessage?.Invoke(Lang.T("common.notice"), string.IsNullOrEmpty(msg) ? Lang.T("common.deletionFailed") : msg);
    }

    /// <summary>复制好友码（失败/未取到时不动）</summary>
    public void CopyCode()
    {
        string code = FriendCodeText;
        if (string.IsNullOrEmpty(code) || code == Lang.T("common.failedToFetch") || code == Lang.T("common.loading")) return;

        CopyText?.Invoke(code);
        CopyButtonText = Lang.T("common.copied");
        _ = RevertCopyTextAsync();
    }

    private async Task RevertCopyTextAsync()
    {
        await _delay(TimeSpan.FromSeconds(1.5));
        _uiInvoke(() => CopyButtonText = Lang.T("common.copy"));
    }

    /// <summary>更换好友码（旧码失效，需确认）</summary>
    public async Task RefreshCodeAsync()
    {
        if (Confirm is { } confirm
            && !confirm(Lang.T("settings.changeFriendCodeConfirm"), Lang.T("settings.changeFriendCode")))
            return;

        var newCode = await _friends.RefreshCodeAsync();
        if (!string.IsNullOrEmpty(newCode))
        {
            FriendCodeText = newCode;
            return;
        }
        ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.failedToChangePlease"));
    }

    // ==================== 内部实现 ====================

    private bool _suppressAllowSearch;

    /// <summary>逐个补头像（接口返回后异步到达；失败保留首字占位）</summary>
    private async Task LoadAvatarsAsync<T>(IReadOnlyList<T> rows) where T : FriendAvatarRowViewModel
    {
        foreach (var row in rows)
        {
            var avatar = await _loadAvatarAsync(row.AvatarUrl);
            if (avatar != null) _uiInvoke(() => row.SetAvatar(avatar));
        }
    }

    /// <summary>取昵称首字（代理对取两个 char）；空白返回「?」（与整改前 GetInitial 同款）</summary>
    internal static string GetInitial(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        string s = name.Trim();
        return char.IsSurrogatePair(s, 0) ? s.Substring(0, 2) : s.Substring(0, 1);
    }

    /// <summary>按昵称散列出稳定的占位底色（与整改前 HashToColor 同款调色板与 hash*31+c）</summary>
    internal static string HashToColorHex(string name)
    {
        int hash = 0;
        foreach (char c in name) hash = hash * 31 + c;
        // 用无符号取模避免 Math.Abs(int.MinValue) 溢出
        return AvatarPalette[(int)((uint)hash % AvatarPalette.Length)];
    }
}

/// <summary>带头像的行基类：头像到达前显示「首字 + 稳定底色」占位</summary>
public abstract class FriendAvatarRowViewModel : ViewModelBase
{
    protected FriendAvatarRowViewModel(string displayName, string? avatarUrl)
    {
        DisplayName = displayName;
        AvatarUrl = avatarUrl ?? "";
        Initial = FriendsSettingsViewModel.GetInitial(displayName);
        AvatarColor = FriendsSettingsViewModel.HashToColorHex(displayName);
    }

    /// <summary>昵称</summary>
    public string DisplayName { get; }

    /// <summary>头像地址（空表示只有占位）</summary>
    public string AvatarUrl { get; }

    /// <summary>占位圆里的首字</summary>
    public string Initial { get; }

    /// <summary>占位底色（十六进制串，XAML 的 Brush 转换器直接吃）</summary>
    public string AvatarColor { get; }

    private object? _avatar;

    /// <summary>头像（ImageBrush；未加载完为 null，界面显示占位圆）</summary>
    public object? Avatar
    {
        get => _avatar;
        private set => SetProperty(ref _avatar, value);
    }

    public void SetAvatar(object? avatar) => Avatar = avatar;
}

/// <summary>好友列表的一行：头像 + 昵称 + @用户名 + 在线点 + 删除</summary>
public sealed class FriendRowViewModel : FriendAvatarRowViewModel
{
    public FriendRowViewModel(FriendUser user) : base(user.NickName, user.Avatar)
    {
        UserId = user.UserId;
        Handle = "@" + user.UserName;
        IsOnline = user.IsOnline == 1;
        OnlineTooltip = IsOnline ? Lang.T("common.online") : Lang.T("common.offline");
    }

    public string UserId { get; }
    public string Handle { get; }
    public bool IsOnline { get; }

    /// <summary>在线/离线提示（悬停用）</summary>
    public string OnlineTooltip { get; }
}

/// <summary>好友请求的一行：头像 + 昵称 +「申请时间 @用户名」+ 同意/拒绝</summary>
public sealed class FriendRequestRowViewModel : FriendAvatarRowViewModel
{
    public FriendRequestRowViewModel(FriendRequest request) : base(request.FromUser!.NickName, request.FromUser.Avatar)
    {
        Id = request.Id;
        Sub = Lang.TF("settings.friendRequestAt", request.FromUser.UserName);
    }

    public string Id { get; }
    public string Sub { get; }
}

/// <summary>搜索结果的一行：头像 + 昵称 + @用户名 + 在线点 + 添加</summary>
public sealed class FriendSearchRowViewModel : FriendAvatarRowViewModel
{
    public FriendSearchRowViewModel(FriendUser user) : base(user.NickName, user.Avatar)
    {
        UserId = user.UserId;
        Handle = "@" + user.UserName;
        IsOnline = user.IsOnline == 1;
        OnlineTooltip = IsOnline ? Lang.T("common.online") : Lang.T("common.offline");
    }

    public string UserId { get; }
    public string Handle { get; }
    public bool IsOnline { get; }
    public string OnlineTooltip { get; }
}
