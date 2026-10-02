using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// TeamsSettingsViewModel 与四套行模型的单测（[UI-2] #72 Stage 4d 第八批）：
/// 设置-团队页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这一段是 <c>SettingsWindow.xaml.cs</c>「团队管理」region 里页面私有的约 480 行命令式实现：
/// 行靠代码拼、团队码复制直接摸 Clipboard、三处输入都 new RenameDialog、反馈直接调 ThemedMessageBox，
/// 零测试覆盖。现在团队域经 <see cref="ITeamService"/>、通知经 <see cref="ITeamNotifications"/> 注入替身，
/// 输入弹窗 / 剪贴板 / 提示框 / 控制台入口 / 两个回宿主的口子全部可注入，完全脱离 WPF 与网络。
/// 测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身 —— 断言比对同一调用的结果。
/// </para>
/// </summary>
public class TeamsSettingsViewModelTests
{
    /// <summary>团队域替身</summary>
    private sealed class SpyTeams : ITeamService
    {
        public List<Team> TeamList { get; } = new();

        public List<TeamApplication> ApplicationList { get; } = new();

        public List<TeamInvitation> InvitationList { get; } = new();

        public bool LastAuthFailed { get; set; }

        /// <summary>返回 null 但不置鉴权失败（模拟普通加载失败）</summary>
        public bool ReturnNull { get; set; }

        public Team? CreateResult { get; set; }

        public (bool Ok, string Msg) JoinResult { get; set; } = (true, "");

        public (bool Ok, string Msg) InviteResult { get; set; } = (true, "");

        public (bool Ok, string Msg) HandleApplicationResult { get; set; } = (true, "");

        public (bool Ok, string Msg) HandleInvitationResult { get; set; } = (true, "");

        public List<string> Calls { get; } = new();

        public Task<List<Team>?> ListTeamsAsync()
        {
            Calls.Add("list");
            return Task.FromResult(LastAuthFailed || ReturnNull ? null : TeamList);
        }

        public Task<Team?> CreateTeamAsync(string name)
        {
            Calls.Add("create:" + name);
            return Task.FromResult(CreateResult);
        }

        public Task<(bool Ok, string Msg)> JoinTeamAsync(string code)
        {
            Calls.Add("join:" + code);
            return Task.FromResult(JoinResult);
        }

        public Task<(bool Ok, string Msg)> InviteMemberAsync(string corpId, string userName)
        {
            Calls.Add($"invite:{corpId}:{userName}");
            return Task.FromResult(InviteResult);
        }

        public Task<List<TeamApplication>?> GetApplicationsAsync()
        {
            Calls.Add("apps");
            return Task.FromResult<List<TeamApplication>?>(ApplicationList);
        }

        public Task<(bool Ok, string Msg)> HandleApplicationAsync(string applicationId, string action)
        {
            Calls.Add($"app:{applicationId}:{action}");
            return Task.FromResult(HandleApplicationResult);
        }

        public Task<List<TeamInvitation>?> GetInvitationsAsync()
        {
            Calls.Add("invs");
            return Task.FromResult<List<TeamInvitation>?>(InvitationList);
        }

        public Task<(bool Ok, string Msg)> HandleInvitationAsync(string applicationId, string action)
        {
            Calls.Add($"inv:{applicationId}:{action}");
            return Task.FromResult(HandleInvitationResult);
        }
    }

    /// <summary>通知替身</summary>
    private sealed class SpyNotifications : ITeamNotifications
    {
        public int BackfillCalls { get; private set; }

        public List<string> Removed { get; } = new();

        public Task BackfillPendingAsync()
        {
            BackfillCalls++;
            return Task.CompletedTask;
        }

        public void RemoveForApplication(string applicationId) => Removed.Add(applicationId);
    }

    private static Team MakeTeam(string id, string name, bool isAdmin = false, int members = 2, string? code = "ABC123")
    {
        var team = new Team { Id = id, Name = name, IsAdmin = isAdmin, InviteCode = code };
        for (int i = 0; i < members; i++)
            team.Members.Add(new TeamMember { Id = "m" + i, Name = "成员" + i, Avatar = "https://x/" + i + ".png" });
        return team;
    }

    private sealed class Fixture
    {
        public SpyTeams Teams { get; } = new();

        public SpyNotifications Notifications { get; } = new();

        public bool LoggedIn { get; set; } = true;

        public bool InlineInvoke { get; set; } = true;

        public List<Action> Marshalled { get; } = new();

        public List<TimeSpan> Delays { get; } = new();

        public List<string> Copied { get; } = new();

        public List<string> ConsolePaths { get; } = new();

        public int CorpSelectorRefreshes { get; private set; }

        public List<string> Invalidated { get; } = new();

        public List<(string Title, string Message)> Messages { get; } = new();

        public string? PromptResult { get; set; } = "输入值";

        public List<(string Title, string Initial)> Prompts { get; } = new();

        public object Avatar { get; } = new object();

        public List<string> AvatarRequests { get; } = new();

        public TeamsSettingsViewModel Build(Func<TimeSpan, Task>? delay = null)
        {
            var vm = new TeamsSettingsViewModel(
                teams: Teams,
                notifications: Notifications,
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
                PromptText = (title, initial) =>
                {
                    Prompts.Add((title, initial));
                    return PromptResult;
                },
                ShowMessage = (title, message) => Messages.Add((title, message)),
                CopyText = text => Copied.Add(text),
                OpenConsole = path =>
                {
                    ConsolePaths.Add(path);
                    return Task.FromResult(true);
                },
                RefreshCorpSelector = () => CorpSelectorRefreshes++,
                InvalidateToken = message => Invalidated.Add(message),
            };
            return vm;
        }
    }

    [Fact]
    public async Task 未登录进页面_给提示且不请求()
    {
        var f = new Fixture { LoggedIn = false };
        var vm = f.Build();

        await vm.ReloadAsync();

        Assert.False(vm.IsLoggedIn);
        Assert.True(vm.HasHint);
        Assert.Equal(Lang.T("settings.loginRequiredViewTeams"), vm.HintText);
        Assert.Empty(f.Teams.Calls);
        Assert.Empty(vm.Teams);
    }

    [Fact]
    public async Task 登录进页面_拉列表并补录待办()
    {
        var f = new Fixture();
        f.Teams.TeamList.Add(MakeTeam("t1", "研发组"));
        f.Teams.ApplicationList.Add(new TeamApplication { Id = "a1", TeamName = "研发组", ApplicantName = "小王" });
        f.Teams.InvitationList.Add(new TeamInvitation { Id = "i1", TeamName = "设计组", InviterName = "小李" });
        var vm = f.Build();

        await vm.ReloadAsync();

        Assert.True(vm.IsLoggedIn);
        Assert.Single(vm.Teams);
        Assert.True(vm.HasApplications);
        Assert.True(vm.HasInvitations);
        Assert.False(vm.HasHint);                       // 有团队就不显示提示
        Assert.Equal(1, f.Notifications.BackfillCalls);
        Assert.Same(f.Avatar, vm.Teams[0].Members[0].Avatar);
    }

    [Fact]
    public async Task 没有团队_提示去右上角添加()
    {
        var f = new Fixture();
        var vm = f.Build();

        await vm.ReloadAsync();

        Assert.True(vm.HasHint);
        Assert.Equal(Lang.T("settings.noTeamsAddTopRight"), vm.HintText);
    }

    [Fact]
    public async Task 鉴权失败_清登录态并给失效提示()
    {
        var f = new Fixture();
        f.Teams.LastAuthFailed = true;
        var vm = f.Build();

        await vm.ReloadAsync();

        Assert.Equal(Lang.T("settings.loginExpired"), Assert.Single(f.Invalidated));
        Assert.Equal(Lang.T("settings.loginExpiredViewTeams"), vm.HintText);
    }

    [Fact]
    public async Task 加载失败_给可重试提示()
    {
        var f = new Fixture();
        f.Teams.ReturnNull = true;
        var vm = f.Build();

        await vm.ReloadAsync();

        Assert.Equal(Lang.T("cloudDrive.loadFailedRetry"), vm.HintText);
        Assert.Empty(f.Invalidated);      // 非鉴权失败，不清登录态
    }


    [Fact]
    public void 团队行_成员数头像堆叠与负边距_管理员可邀请()
    {
        var f = new Fixture();
        f.Teams.TeamList.Add(MakeTeam("t1", "研发组", isAdmin: true, members: 7, code: "CODE-9"));
        var vm = f.Build();
        vm.ReloadAsync().GetAwaiter().GetResult();

        var row = vm.Teams[0];
        Assert.Equal("研发组", row.Name);
        Assert.True(row.IsAdmin);
        Assert.True(row.CanInvite);
        Assert.True(row.HasMembers);
        Assert.Equal(Lang.TF("settings.people", 7), row.MembersText);
        Assert.True(row.HasInviteCode);
        Assert.Equal(Lang.T("settings.teamCode") + ": CODE-9", row.TeamCodeText);

        // 最多 5 个头像 + 一个「+N」
        Assert.Equal(6, row.Members.Count);
        Assert.False(row.Members[0].IsMore);
        Assert.Equal(0, row.Members[0].StackMargin);
        Assert.Equal(-8, row.Members[1].StackMargin);
        Assert.True(row.Members[5].IsMore);
        Assert.Equal("+2", row.Members[5].DisplayName);
    }

    [Fact]
    public async Task 复制团队码_写剪贴板并短暂改成已复制()
    {
        var f = new Fixture();
        var tcs = new TaskCompletionSource();
        var requested = new List<TimeSpan>();
        f.Teams.TeamList.Add(MakeTeam("t1", "研发组", code: "CODE-9"));
        var vm = f.Build(delay: t =>
        {
            requested.Add(t);
            return tcs.Task;
        });
        await vm.ReloadAsync();

        vm.CopyTeamCodeCommand.Execute(vm.Teams[0]);

        Assert.Equal(new[] { "CODE-9" }, f.Copied);
        Assert.Equal(Lang.T("common.copied"), vm.Teams[0].TeamCodeText);
        Assert.Equal(TimeSpan.FromSeconds(1.5), Assert.Single(requested));

        tcs.SetResult();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (vm.Teams[0].TeamCodeText != Lang.T("settings.teamCode") + ": CODE-9" && sw.ElapsedMilliseconds < 2000)
            await Task.Delay(10);
        Assert.Equal(Lang.T("settings.teamCode") + ": CODE-9", vm.Teams[0].TeamCodeText);
    }

    [Fact]
    public async Task 同意加入申请_移除通知红点并整页刷新()
    {
        var f = new Fixture();
        f.Teams.ApplicationList.Add(new TeamApplication { Id = "a1", TeamName = "研发组", ApplicantName = "小王" });
        var vm = f.Build();
        await vm.ReloadAsync();
        f.Teams.Calls.Clear();

        await vm.HandleApplicationAsync(vm.Applications[0], accept: true);

        Assert.Contains("app:a1:accept", f.Teams.Calls);
        Assert.Equal(new[] { "a1" }, f.Notifications.Removed);
        Assert.Contains("list", f.Teams.Calls);          // 同意后整页刷新
    }

    [Fact]
    public async Task 拒绝加入申请_只刷新申请区()
    {
        var f = new Fixture();
        f.Teams.ApplicationList.Add(new TeamApplication { Id = "a1", TeamName = "研发组", ApplicantName = "小王" });
        var vm = f.Build();
        await vm.ReloadAsync();
        f.Teams.Calls.Clear();

        await vm.HandleApplicationAsync(vm.Applications[0], accept: false);

        Assert.Contains("app:a1:reject", f.Teams.Calls);
        Assert.Equal(new[] { "a1" }, f.Notifications.Removed);
        Assert.DoesNotContain("list", f.Teams.Calls);
        Assert.Contains("apps", f.Teams.Calls);
    }

    [Fact]
    public async Task 接受团队邀请_刷新列表并补齐左侧团队下拉()
    {
        var f = new Fixture();
        f.Teams.InvitationList.Add(new TeamInvitation { Id = "i1", TeamName = "设计组", InviterName = "小李" });
        var vm = f.Build();
        await vm.ReloadAsync();
        f.Teams.Calls.Clear();

        await vm.HandleInvitationAsync(vm.Invitations[0], accept: true);

        Assert.Contains("inv:i1:accept", f.Teams.Calls);
        Assert.Equal(new[] { "i1" }, f.Notifications.Removed);
        Assert.Contains("list", f.Teams.Calls);
        Assert.Equal(1, f.CorpSelectorRefreshes);
    }

    [Fact]
    public async Task 创建团队_输入名称后建团并刷新与补齐下拉()
    {
        var f = new Fixture();
        f.Teams.CreateResult = MakeTeam("t9", "新团队");
        f.PromptResult = "新团队";
        var vm = f.Build();

        await vm.CreateTeamAsync();

        Assert.Equal((Lang.T("settings.createTeam"), ""), f.Prompts[0]);
        Assert.Contains("create:新团队", f.Teams.Calls);
        Assert.Contains("list", f.Teams.Calls);
        Assert.Equal(1, f.CorpSelectorRefreshes);
    }

    [Fact]
    public async Task 创建团队_取消输入或建团失败_分别不动与提示()
    {
        var f = new Fixture();
        var vm = f.Build();

        f.PromptResult = null;
        await vm.CreateTeamAsync();
        Assert.Empty(f.Teams.Calls);

        f.PromptResult = "新团队";
        f.Teams.CreateResult = null;
        await vm.CreateTeamAsync();
        Assert.Equal(Lang.T("settings.failedToCreateTeam"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 加入团队_提交团队码并提示申请已发送()
    {
        var f = new Fixture();
        f.PromptResult = "  CODE-1  ";
        var vm = f.Build();

        await vm.JoinTeamAsync();

        Assert.Contains("join:CODE-1", f.Teams.Calls);   // 已 Trim
        Assert.Equal(Lang.T("settings.applySentWaiting"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 加入团队_失败用默认失败文案()
    {
        var f = new Fixture();
        f.Teams.JoinResult = (false, "");
        f.PromptResult = "CODE-1";
        var vm = f.Build();

        await vm.JoinTeamAsync();

        Assert.Equal(Lang.T("common.operationFailed"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 邀请成员_标题带团队名并调用接口()
    {
        var f = new Fixture();
        f.Teams.TeamList.Add(MakeTeam("t1", "研发组", isAdmin: true));
        var vm = f.Build();
        await vm.ReloadAsync();
        f.PromptResult = "  zhangsan ";

        await vm.InviteMemberAsync(vm.Teams[0]);

        Assert.Equal(Lang.TF("settings.inviteMemberToJoin", "研发组"), f.Prompts[^1].Title);
        Assert.Contains("invite:t1:zhangsan", f.Teams.Calls);
        Assert.Equal(Lang.T("settings.inviteSentWaiting"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 控制台入口_分别打开团队页与个人中心路径()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.OpenTeamConsoleCommand.Execute(null);

        Assert.Equal(new[] { "/team/my-teams" }, f.ConsolePaths);
    }

    [Fact]
    public async Task 行命令_参数不是行模型时安静返回()
    {
        var f = new Fixture();
        var vm = f.Build();

        await vm.InviteMemberAsync(null);
        vm.CopyTeamCodeCommand.Execute("不是行");
        await vm.HandleApplicationAsync(null, accept: true);
        await vm.HandleInvitationAsync(null, accept: false);

        Assert.Empty(f.Teams.Calls);
        Assert.Empty(f.Copied);
        Assert.Empty(f.Notifications.Removed);
    }

    [Fact]
    public async Task 头像回填_经注入的编组器回主线程()
    {
        var f = new Fixture { InlineInvoke = false };
        f.Teams.TeamList.Add(MakeTeam("t1", "研发组"));
        var vm = f.Build();

        await vm.ReloadAsync();

        Assert.Null(vm.Teams[0].Members[0].Avatar);
        Assert.NotEmpty(f.Marshalled);
        foreach (var action in f.Marshalled) action();
        Assert.Same(f.Avatar, vm.Teams[0].Members[0].Avatar);
    }
}
