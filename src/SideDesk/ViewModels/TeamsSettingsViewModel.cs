using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>团队域（默认实现转发 <see cref="TeamService"/>；单测注入替身，避免联网）</summary>
public interface ITeamService
{
    bool LastAuthFailed { get; }
    Task<List<Team>?> ListTeamsAsync();
    Task<Team?> CreateTeamAsync(string name);
    Task<(bool Ok, string Msg)> JoinTeamAsync(string code);
    Task<(bool Ok, string Msg)> InviteMemberAsync(string corpId, string userName);
    Task<List<TeamApplication>?> GetApplicationsAsync();
    Task<(bool Ok, string Msg)> HandleApplicationAsync(string applicationId, string action);
    Task<List<TeamInvitation>?> GetInvitationsAsync();
    Task<(bool Ok, string Msg)> HandleInvitationAsync(string applicationId, string action);
}

/// <summary>团队相关通知（补录待办 / 已处理时移除红点）</summary>
public interface ITeamNotifications
{
    Task BackfillPendingAsync();
    void RemoveForApplication(string applicationId);
}

/// <summary>seam 的真实实现：转发 <see cref="TeamService"/> 与 <see cref="TeamNotificationService"/>。</summary>
internal sealed class TeamServiceSeam : ITeamService
{
    private static TeamService Real => Composition.AppContainer.Resolve<TeamService>();

    public bool LastAuthFailed => Real.LastAuthFailed;

    public Task<List<Team>?> ListTeamsAsync() => Real.ListTeamsAsync();

    public Task<Team?> CreateTeamAsync(string name) => Real.CreateTeamAsync(name);

    public Task<(bool Ok, string Msg)> JoinTeamAsync(string code) => Real.JoinTeamAsync(code);

    public Task<(bool Ok, string Msg)> InviteMemberAsync(string corpId, string userName) => Real.InviteMemberAsync(corpId, userName);

    public Task<List<TeamApplication>?> GetApplicationsAsync() => Real.GetApplicationsAsync();

    public Task<(bool Ok, string Msg)> HandleApplicationAsync(string applicationId, string action)
        => Real.HandleApplicationAsync(applicationId, action);

    public Task<List<TeamInvitation>?> GetInvitationsAsync() => Real.GetInvitationsAsync();

    public Task<(bool Ok, string Msg)> HandleInvitationAsync(string applicationId, string action)
        => Real.HandleInvitationAsync(applicationId, action);
}

internal sealed class TeamNotificationSeam : ITeamNotifications
{
    public Task BackfillPendingAsync() => Composition.AppContainer.Resolve<TeamNotificationService>().BackfillPendingAsync();

    public void RemoveForApplication(string applicationId) => Composition.AppContainer.Resolve<TeamNotificationService>().RemoveForApplication(applicationId);
}

/// <summary>
/// 设置-团队页（[UI-2] #72 Stage 4d 第八批）：团队列表（含成员头像堆叠 / 团队码复制 / 邀请成员）、
/// 待处理加入申请、收到的团队邀请。
/// <para>
/// 整改前这一段是 <c>SettingsWindow.xaml.cs</c>「团队管理」region 里属于页面私有的约 480 行命令式实现：
/// 行全靠代码拼（成员头像用共用的 <c>BuildAvatarCircle</c>）、团队码复制直接摸 <c>Clipboard</c>、
/// 三处输入提示都 new <c>RenameDialog</c>、反馈直接调 <c>ThemedMessageBox</c>，零测试覆盖。
/// </para>
/// <para>
/// 现在：团队域经 <see cref="ITeamService"/>、通知经 <see cref="ITeamNotifications"/> 注入替身；
/// 文本输入弹窗、剪贴板、提示框、控制台入口、以及两个必须回宿主的口子
/// （<c>RefreshCorpSelector</c> 刷新左侧团队下拉、<c>InvalidateLocalToken</c> 处理登录失效）
/// 全部经钩子注入，可脱离 WPF 与网络单测。
/// region 里的共用部分（<c>RefreshCorpSelector</c> / <c>BuildAvatarCircle</c> / <c>_avatarHttp</c> 等）
/// 仍留在设置窗口，未随本批迁出。
/// </para>
/// </summary>
public sealed class TeamsSettingsViewModel : ViewModelBase
{
    private static App? Host => System.Windows.Application.Current as App;

    private readonly ITeamService _teams;
    private readonly ITeamNotifications _notifications;
    private readonly Func<bool> _isLoggedIn;
    private readonly Func<string?, Task<object?>> _loadAvatarAsync;
    private readonly Action<Action> _uiInvoke;
    private readonly Func<TimeSpan, Task> _delay;

    public TeamsSettingsViewModel(
        ITeamService? teams = null,
        ITeamNotifications? notifications = null,
        Func<bool>? isLoggedIn = null,
        Func<string?, Task<object?>>? loadAvatarAsync = null,
        Action<Action>? uiInvoke = null,
        Func<TimeSpan, Task>? delay = null)
    {
        _teams = teams ?? new TeamServiceSeam();
        _notifications = notifications ?? new TeamNotificationSeam();
        _isLoggedIn = isLoggedIn ?? (() => !string.IsNullOrEmpty(Host?.AppSettings.AccountToken));
        _loadAvatarAsync = loadAvatarAsync ?? (_ => Task.FromResult<object?>(null));
        _uiInvoke = uiInvoke ?? (action => action());
        _delay = delay ?? Task.Delay;

        CreateTeamCommand = new AsyncRelayCommand(CreateTeamAsync);
        JoinTeamCommand = new AsyncRelayCommand(JoinTeamAsync);
        InviteMemberCommand = new AsyncRelayCommand(p => InviteMemberAsync(p as TeamRowViewModel));
        CopyTeamCodeCommand = new RelayCommand(p =>
        {
            if (p is TeamRowViewModel row) CopyTeamCode(row);
        });
        OpenTeamConsoleCommand = new AsyncRelayCommand(() => OpenConsoleAsync("/team/my-teams"));
        AcceptApplicationCommand = new AsyncRelayCommand(p => HandleApplicationAsync(p as TeamApplicationRowViewModel, accept: true));
        RejectApplicationCommand = new AsyncRelayCommand(p => HandleApplicationAsync(p as TeamApplicationRowViewModel, accept: false));
        AcceptInvitationCommand = new AsyncRelayCommand(p => HandleInvitationAsync(p as TeamInvitationRowViewModel, accept: true));
        RejectInvitationCommand = new AsyncRelayCommand(p => HandleInvitationAsync(p as TeamInvitationRowViewModel, accept: false));
    }

    // ==================== 注入的窗口能力（由页面 code-behind 接线） ====================

    /// <summary>单行文本输入弹窗：参数为（标题, 初始值），取消返回 null</summary>
    public Func<string, string, string?>? PromptText { get; set; }

    /// <summary>提示框，参数为（标题, 正文）</summary>
    public Action<string, string>? ShowMessage { get; set; }

    /// <summary>复制文本到剪贴板</summary>
    public Action<string>? CopyText { get; set; }

    /// <summary>带免登交接地打开 web 控制台页面（默认走 OAuthLoginService）</summary>
    public Func<string, Task<bool>> OpenConsole { get; set; } = path => OAuthLoginService.OpenConsolePageAsync(path);

    /// <summary>回宿主：刷新左侧面板顶部的团队切换下拉（创建团队 / 受邀入团后需要补齐）</summary>
    public Action? RefreshCorpSelector { get; set; }

    /// <summary>回宿主：Token 失效时清除本地登录态</summary>
    public Action<string>? InvalidateToken { get; set; }

    // ==================== 登录态与提示 ====================

    private bool _isLoggedInState;
    /// <summary>已登录（未登录时「添加团队 / 加入团队」禁用）</summary>
    public bool IsLoggedIn
    {
        get => _isLoggedInState;
        private set => SetProperty(ref _isLoggedInState, value);
    }

    private string _hintText = "";
    /// <summary>列表区提示文案（加载中 / 未登录 / 加载失败 / 暂无团队）</summary>
    public string HintText
    {
        get => _hintText;
        private set => SetProperty(ref _hintText, value);
    }

    private bool _hasHint;
    /// <summary>显示提示文案</summary>
    public bool HasHint
    {
        get => _hasHint;
        private set => SetProperty(ref _hasHint, value);
    }

    // ==================== 列表 ====================

    /// <summary>我加入的团队</summary>
    public ObservableCollection<TeamRowViewModel> Teams { get; } = new();

    /// <summary>待处理加入申请（管理员视角；空则整块收起）</summary>
    public ObservableCollection<TeamApplicationRowViewModel> Applications { get; } = new();

    private bool _hasApplications;
    public bool HasApplications
    {
        get => _hasApplications;
        private set => SetProperty(ref _hasApplications, value);
    }

    /// <summary>我收到的团队邀请（空则整块收起）</summary>
    public ObservableCollection<TeamInvitationRowViewModel> Invitations { get; } = new();

    private bool _hasInvitations;
    public bool HasInvitations
    {
        get => _hasInvitations;
        private set => SetProperty(ref _hasInvitations, value);
    }

    // ==================== 命令 ====================

    /// <summary>创建团队（弹输入框填团队名）</summary>
    public AsyncRelayCommand CreateTeamCommand { get; }

    /// <summary>加入团队（弹输入框填团队码）</summary>
    public AsyncRelayCommand JoinTeamCommand { get; }

    /// <summary>邀请成员（管理员；弹输入框填对方用户名）</summary>
    public AsyncRelayCommand InviteMemberCommand { get; }

    /// <summary>复制团队码</summary>
    public RelayCommand CopyTeamCodeCommand { get; }

    /// <summary>打开 web 控制台的团队管理页</summary>
    public AsyncRelayCommand OpenTeamConsoleCommand { get; }


    /// <summary>同意加入申请</summary>
    public AsyncRelayCommand AcceptApplicationCommand { get; }

    /// <summary>拒绝加入申请</summary>
    public AsyncRelayCommand RejectApplicationCommand { get; }

    /// <summary>接受团队邀请</summary>
    public AsyncRelayCommand AcceptInvitationCommand { get; }

    /// <summary>拒绝团队邀请</summary>
    public AsyncRelayCommand RejectInvitationCommand { get; }

    // ==================== 页面生命周期 ====================

    /// <summary>切换到本页时调用（未登录只给提示；登录后拉列表 + 申请 + 邀请）</summary>
    public void OnPageShown() => _ = ReloadAsync();

    /// <summary>重读团队列表与两个待办区（等价于整改前的 RefreshTeamListAsync）</summary>
    public async Task ReloadAsync()
    {
        IsLoggedIn = _isLoggedIn();
        Teams.Clear();
        SetHint(null);

        if (!IsLoggedIn)
        {
            Applications.Clear();
            Invitations.Clear();
            HasApplications = false;
            HasInvitations = false;
            SetHint(Lang.T("settings.loginRequiredViewTeams"));
            return;
        }

        // 打开团队页即把待处理申请/邀请补进通知中心（覆盖 WS/同步链路不可用场景；Id 去重防重复）
        _ = _notifications.BackfillPendingAsync();

        SetHint(Lang.T("cloudDrive.loading"));
        var teams = await _teams.ListTeamsAsync();
        Teams.Clear();

        if (teams == null)
        {
            if (_teams.LastAuthFailed)
            {
                InvalidateToken?.Invoke(Lang.T("settings.loginExpired"));
                SetHint(Lang.T("settings.loginExpiredViewTeams"));
            }
            else
            {
                SetHint(Lang.T("cloudDrive.loadFailedRetry"));
            }
            return;
        }

        SetHint(teams.Count == 0 ? Lang.T("settings.noTeamsAddTopRight") : null);
        foreach (var team in teams)
            Teams.Add(new TeamRowViewModel(team));
        foreach (var row in Teams) _ = LoadAvatarsAsync(row.Members);

        await RefreshApplicationsAsync();
        await RefreshInvitationsAsync();
    }

    private void SetHint(string? text)
    {
        HintText = text ?? "";
        HasHint = !string.IsNullOrEmpty(text);
    }

    /// <summary>重读待处理加入申请（空则收起整块）</summary>
    public async Task RefreshApplicationsAsync()
    {
        var list = await _teams.GetApplicationsAsync();
        Applications.Clear();
        if (list == null || list.Count == 0)
        {
            HasApplications = false;
            return;
        }
        HasApplications = true;
        foreach (var a in list)
            Applications.Add(new TeamApplicationRowViewModel(a));
        _ = LoadAvatarsAsync(Applications);
    }

    /// <summary>重读收到的团队邀请（空则收起整块）</summary>
    public async Task RefreshInvitationsAsync()
    {
        var list = await _teams.GetInvitationsAsync();
        Invitations.Clear();
        if (list == null || list.Count == 0)
        {
            HasInvitations = false;
            return;
        }
        HasInvitations = true;
        foreach (var inv in list)
            Invitations.Add(new TeamInvitationRowViewModel(inv));
    }

    // ==================== 行动作 ====================

    /// <summary>创建团队：输入团队名 → 建团 → 刷新列表并补齐左侧团队下拉</summary>
    public async Task CreateTeamAsync()
    {
        string? name = PromptText?.Invoke(Lang.T("settings.createTeam"), "");
        if (string.IsNullOrWhiteSpace(name)) return;

        var team = await _teams.CreateTeamAsync(name);
        if (team == null)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.failedToCreateTeam"));
            return;
        }
        await ReloadAsync();
        RefreshCorpSelector?.Invoke();
    }

    /// <summary>加入团队：输入团队码 → 提交申请（后端 WS 通知管理员审批）</summary>
    public async Task JoinTeamAsync()
    {
        string? code = PromptText?.Invoke(Lang.T("settings.enterTeamCode"), "");
        if (string.IsNullOrWhiteSpace(code)) return;

        var (ok, msg) = await _teams.JoinTeamAsync(code.Trim());
        ShowMessage?.Invoke(
            Lang.T("common.notice"),
            string.IsNullOrEmpty(msg)
                ? (ok ? Lang.T("settings.applySentWaiting") : Lang.T("common.operationFailed"))
                : msg);
    }

    /// <summary>邀请成员（管理员）：输入对方用户名 → 调用邀请接口</summary>
    public async Task InviteMemberAsync(TeamRowViewModel? team)
    {
        if (team == null) return;

        string? userName = PromptText?.Invoke(Lang.TF("settings.inviteMemberToJoin", team.Name), "");
        if (string.IsNullOrWhiteSpace(userName)) return;

        var (ok, msg) = await _teams.InviteMemberAsync(team.Id, userName.Trim());
        ShowMessage?.Invoke(
            Lang.T("common.notice"),
            string.IsNullOrEmpty(msg)
                ? (ok ? Lang.T("settings.inviteSentWaiting") : Lang.T("common.operationFailed"))
                : msg);
    }

    /// <summary>同意 / 拒绝加入申请：成功后从通知中心移除对应红点</summary>
    public async Task HandleApplicationAsync(TeamApplicationRowViewModel? row, bool accept)
    {
        if (row == null) return;

        var (ok, msg) = await _teams.HandleApplicationAsync(row.Id, accept ? "accept" : "reject");
        if (!ok)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), string.IsNullOrEmpty(msg) ? Lang.T("common.operationFailed") : msg);
            return;
        }

        _notifications.RemoveForApplication(row.Id);
        if (accept)
        {
            // 后端会 WS 通知申请人；本地刷新成员列表与剩余申请
            await ReloadAsync();
        }
        else
        {
            await RefreshApplicationsAsync();
        }
    }

    /// <summary>接受 / 拒绝团队邀请：成功后从通知中心移除对应红点；接受时补齐左侧团队下拉</summary>
    public async Task HandleInvitationAsync(TeamInvitationRowViewModel? row, bool accept)
    {
        if (row == null) return;

        var (ok, msg) = await _teams.HandleInvitationAsync(row.Id, accept ? "accept" : "reject");
        if (!ok)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), string.IsNullOrEmpty(msg) ? Lang.T("common.operationFailed") : msg);
            return;
        }

        _notifications.RemoveForApplication(row.Id);
        if (accept)
        {
            await ReloadAsync();
            RefreshCorpSelector?.Invoke();
        }
        else
        {
            await RefreshInvitationsAsync();
        }
    }

    /// <summary>复制团队码：文案临时变成「已复制」，1.5 秒后还原</summary>
    public void CopyTeamCode(TeamRowViewModel row)
    {
        if (string.IsNullOrEmpty(row.InviteCode)) return;

        CopyText?.Invoke(row.InviteCode);
        row.ShowCopied();
        _ = RevertCopyAsync(row);
    }

    private async Task RevertCopyAsync(TeamRowViewModel row)
    {
        await _delay(TimeSpan.FromSeconds(1.5));
        _uiInvoke(row.HideCopied);
    }

    private Task OpenConsoleAsync(string path) => OpenConsole(path);

    // ==================== 内部实现 ====================

    /// <summary>逐个补头像（异步到达；失败保留首字占位）</summary>
    private async Task LoadAvatarsAsync<T>(IReadOnlyList<T> rows) where T : TeamAvatarRowViewModel
    {
        foreach (var row in rows)
        {
            var avatar = await _loadAvatarAsync(row.AvatarUrl);
            if (avatar != null) _uiInvoke(() => row.SetAvatar(avatar));
        }
    }
}

/// <summary>带头像的行基类：头像到达前显示「首字 + 稳定底色」占位（与好友页同款算法）</summary>
public abstract class TeamAvatarRowViewModel : ViewModelBase
{
    protected TeamAvatarRowViewModel(string displayName, string? avatarUrl)
    {
        DisplayName = displayName;
        AvatarUrl = avatarUrl ?? "";
        Initial = GetInitial(displayName);
        AvatarColor = HashToColorHex(displayName);
    }

    /// <summary>昵称 / 名称（「+N」省略圆时为整段文字）</summary>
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

    /// <summary>取名称首字（代理对取两个 char）；空白返回「?」（与旧 GetInitial 同款）</summary>
    internal static string GetInitial(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        string s = name.Trim();
        return char.IsSurrogatePair(s, 0) ? s.Substring(0, 2) : s.Substring(0, 1);
    }

    /// <summary>按名称散列出稳定的占位底色（与旧 HashToColor 同款六色 + hash*31+c）</summary>
    internal static string HashToColorHex(string name)
    {
        string[] palette = { "#5B8FF5", "#52C47B", "#F58B5B", "#9B6BF0", "#F06B9B", "#3BC4C4" };
        int hash = 0;
        foreach (char c in name) hash = hash * 31 + c;
        // 用无符号取模避免 Math.Abs(int.MinValue) 溢出
        return palette[(int)((uint)hash % palette.Length)];
    }
}

/// <summary>一个团队成员的小头像（堆叠显示，最多 5 个）</summary>
public sealed class TeamMemberAvatarViewModel : TeamAvatarRowViewModel
{
    public TeamMemberAvatarViewModel(TeamMember member) : base(member.Name, member.Avatar)
    {
    }

    /// <summary>「+N」省略圆：整段文字显示 DisplayName，底色用弱化色</summary>
    public TeamMemberAvatarViewModel(string moreText) : base(moreText, null)
    {
        IsMore = true;
    }

    public bool IsMore { get; }

    /// <summary>左侧负边距（堆叠时非首个为 -8，与整改前的头像堆叠观感一致）</summary>
    public double StackMargin { get; init; }
}

/// <summary>一个团队：名称（管理员带徽章）+ 成员数 + 团队码（点击复制）+ 成员头像堆叠 + 邀请入口</summary>
public sealed class TeamRowViewModel : ViewModelBase
{
    private const int MaxAvatars = 5;

    public TeamRowViewModel(Team team)
    {
        Id = team.Id;
        Name = team.Name;
        IsAdmin = team.IsAdmin;
        InviteCode = team.InviteCode ?? "";
        MembersText = Lang.TF("settings.people", (team.Members ?? new List<TeamMember>()).Count);
        _teamCodeText = TeamCodePrefix + (team.InviteCode ?? "");

        var members = team.Members ?? new List<TeamMember>();
        int shown = Math.Min(members.Count, MaxAvatars);
        for (int i = 0; i < shown; i++)
            Members.Add(new TeamMemberAvatarViewModel(members[i]) { StackMargin = i > 0 ? -8 : 0 });
        if (members.Count > MaxAvatars)
            Members.Add(new TeamMemberAvatarViewModel("+" + (members.Count - MaxAvatars)) { StackMargin = -8 });

        CanInvite = team.IsAdmin;
        // 有成员头像时「+」按钮用负边距贴上去（与整改前的堆叠观感一致）
        InviteButtonMargin = members.Count > 0 ? -8 : 0;
    }

    public string Id { get; }
    public string Name { get; }

    /// <summary>我是管理员（创建者）</summary>
    public bool IsAdmin { get; }

    /// <summary>成员数文案（形如「3 人」）</summary>
    public string MembersText { get; }

    /// <summary>团队码（空表示没有）</summary>
    public string InviteCode { get; }

    /// <summary>只有管理员能邀请成员</summary>
    public bool CanInvite { get; }

    /// <summary>「+」邀请按钮的左边距（有头像时 -8 做堆叠）</summary>
    public double InviteButtonMargin { get; }

    /// <summary>已有成员头像（「+」按钮靠负边距贴上去）</summary>
    public bool HasMembers => Members.Count > 0;

    /// <summary>成员头像堆叠（最多 5 个 + 一个「+N」）</summary>
    public ObservableCollection<TeamMemberAvatarViewModel> Members { get; } = new();

    private static string TeamCodePrefix => Lang.T("settings.teamCode") + ": ";

    private string _teamCodeText = "";
    /// <summary>团队码文案（点击复制后短暂变成「已复制」）</summary>
    public string TeamCodeText
    {
        get => _teamCodeText;
        private set => SetProperty(ref _teamCodeText, value);
    }

    /// <summary>有团队码才显示复制入口</summary>
    public bool HasInviteCode => !string.IsNullOrEmpty(InviteCode);

    internal void ShowCopied() => TeamCodeText = Lang.T("common.copied");

    internal void HideCopied() => TeamCodeText = TeamCodePrefix + InviteCode;
}

/// <summary>一条加入申请：申请人头像 + 名称 +「申请加入 团队名」</summary>
public sealed class TeamApplicationRowViewModel : TeamAvatarRowViewModel
{
    public TeamApplicationRowViewModel(TeamApplication application) : base(application.ApplicantName, application.ApplicantAvatar)
    {
        Id = application.Id;
        Sub = Lang.TF("settings.applyToJoinTeam", application.TeamName);
    }

    public string Id { get; }
    public string Sub { get; }
}

/// <summary>一条团队邀请：团队名 +「邀请人 邀请你加入」</summary>
public sealed class TeamInvitationRowViewModel : TeamAvatarRowViewModel
{
    public TeamInvitationRowViewModel(TeamInvitation invitation) : base(invitation.TeamName, null)
    {
        Id = invitation.Id;
        Sub = Lang.TF("settings.teamInviteFrom", invitation.InviterName);
    }

    public string Id { get; }
    public string Sub { get; }
}
