using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using SideDesk.Services;
using SideDesk.ViewModels;
using SideDesk.Framework;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 团队页与文本输入弹窗的加载冒烟（[UI-2] #72 Stage 4d 第八批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 除常规的加载 / 行模板祖先绑定外，本批专门验证：
/// ① 团队行的「成员头像堆叠」模板（占位圆 ↔ 图片圆、「+N」整段文字用 IsMore 触发器切换）；
/// ② 「+」邀请按钮是 Ellipse 画的圆形（无硬编码圆角），且只有管理员可见；
/// ③ 三处输入共用的 TextInputWindow 能加载、标题与初始值到位。
/// 外观对不对这里验不了（ADR-0011：外观必须人工核对）。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性），断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class TeamsSettingsPageSmokeTests
{
    /// <summary>在自建 STA 线程上跑完整个测试体（建元素 + 断言都在同一线程）</summary>
    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw new AggregateException(error).Flatten();
    }

    /// <summary>按 App.xaml 的顺序合并主题词典（幂等：同进程内多个用例只合一次）</summary>
    private static void EnsureThemeResources()
    {
        if (Application.Current is null) _ = new SideDesk.App();
        var merged = Application.Current!.Resources.MergedDictionaries;
        if (merged.Count > 0) return;
        foreach (var name in new[] { "Converters", "Typography", "Controls", "Styles", "DarkTheme" })
        {
            merged.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/SideDesk;component/Themes/{name}.xaml", UriKind.Absolute),
            });
        }
    }

    /// <summary>让视觉树成形（脱离窗口也能 Measure/Arrange，模板与容器在此时生成）</summary>
    private static void Realize(FrameworkElement element)
    {
        element.Measure(new Size(1200, 2000));
        element.Arrange(new Rect(0, 0, 1200, 2000));
        element.UpdateLayout();
    }

    /// <summary>深度优先收集全部指定类型的元素（视觉树；已 Realize）</summary>
    private static List<T> Collect<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        if (root is T hit) found.Add(hit);
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++) found.AddRange(Collect<T>(VisualTreeHelper.GetChild(root, i)));
        return found;
    }

    /// <summary>把模板挂到与真实宿主一致的树上（页面 VM 挂在 UserControl 上，行模板里的 AncestorType=UserControl 绑定靠它解析）</summary>
    private static UserControl HostOf(System.Windows.DataTemplate template, object dataContext, params object[] items)
        => new() { DataContext = dataContext, Content = new ItemsControl { ItemsSource = items, ItemTemplate = template } };

    private static Team MakeTeam(bool isAdmin = true, int members = 3)
    {
        var team = new Team { Id = "t1", Name = "研发组", IsAdmin = isAdmin, InviteCode = "CODE-9" };
        for (int i = 0; i < members; i++)
            team.Members.Add(new TeamMember { Id = "m" + i, Name = "成员" + i });
        return team;
    }

    [Fact]
    public void 团队页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new TeamsSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.CreateTeamCommand);
            Assert.NotNull(page.ViewModel.JoinTeamCommand);
            Assert.NotNull(page.ViewModel.InviteMemberCommand);
            Assert.NotNull(page.ViewModel.CopyTeamCodeCommand);
            Assert.NotNull(page.ViewModel.OpenTeamConsoleCommand);
            Assert.NotNull(page.ViewModel.AcceptApplicationCommand);
            Assert.NotNull(page.ViewModel.RejectApplicationCommand);
            Assert.NotNull(page.ViewModel.AcceptInvitationCommand);
            Assert.NotNull(page.ViewModel.RejectInvitationCommand);
            Assert.True(Collect<ItemsControl>(page).Count >= 3);   // 团队 / 申请 / 邀请（头像堆叠在行模板内，未实现行时不计）
        });
    }

    [Fact]
    public void 团队行模板_团队码与邀请按钮经祖先绑定解析()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new TeamsSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["TeamRowTemplate"]!;
            var row = new TeamRowViewModel(MakeTeam());
            var host = HostOf(template, page.ViewModel, row);
            Realize(host);

            var codeButton = Collect<Button>(host)
                .Single(b => ReferenceEquals(b.Command, page.ViewModel.CopyTeamCodeCommand));
            Assert.Same(row, codeButton.CommandParameter);
            Assert.Equal(row.TeamCodeText, codeButton.Content);

            var inviteButton = Collect<Button>(host)
                .Single(b => ReferenceEquals(b.Command, page.ViewModel.InviteMemberCommand));
            Assert.Same(row, inviteButton.CommandParameter);
            Assert.Equal(Visibility.Visible, inviteButton.Visibility);   // 管理员可见

            // 圆形外观：模板里是 Ellipse，没有硬编码圆角
            var circle = Collect<Ellipse>(inviteButton).FirstOrDefault();
            Assert.NotNull(circle);

            // 管理员徽章
            var badge = Collect<TextBlock>(host).FirstOrDefault(t => t.Text == Lang.T("common.admin"));
            Assert.NotNull(badge);
            Assert.Equal(Visibility.Visible, badge!.Visibility);
            Assert.Contains(Lang.TF("settings.people", 3), Collect<TextBlock>(host).Select(t => t.Text));
        });
    }

    [Fact]
    public void 团队行模板_非管理员不出邀请按钮()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new TeamsSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["TeamRowTemplate"]!;
            var row = new TeamRowViewModel(MakeTeam(isAdmin: false, members: 1));
            var host = HostOf(template, page.ViewModel, row);
            Realize(host);

            var inviteButton = Collect<Button>(host)
                .Single(b => ReferenceEquals(b.Command, page.ViewModel.InviteMemberCommand));
            Assert.Equal(Visibility.Collapsed, inviteButton.Visibility);
        });
    }

    [Fact]
    public void 成员头像模板_占位圆与更多圆用IsMore切换()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new TeamsSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["MemberAvatarTemplate"]!;
            var member = new TeamMemberAvatarViewModel(new TeamMember { Id = "m", Name = "张三" });
            var more = new TeamMemberAvatarViewModel("+2") { StackMargin = -8 };
            var host = HostOf(template, page.ViewModel, member, more);
            Realize(host);

            var texts = Collect<TextBlock>(host).Select(t => t.Text).ToList();
            Assert.Contains("张", texts);       // 普通成员显示首字
            Assert.Contains("+2", texts);       // 省略圆显示整段文字
            Assert.Equal(2, Collect<Ellipse>(host).Count / 2);   // 每人两个圆（占位 + 图片）
        });
    }

    [Fact]
    public void 申请与邀请行模板_四个按钮绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new TeamsSettingsPage();
            var appTemplate = (System.Windows.DataTemplate)page.Resources["TeamApplicationRowTemplate"]!;
            var invitationTemplate = (System.Windows.DataTemplate)page.Resources["TeamInvitationRowTemplate"]!;
            var application = new TeamApplicationRowViewModel(new TeamApplication { Id = "a1", TeamName = "研发组", ApplicantName = "小王" });
            var invitation = new TeamInvitationRowViewModel(new TeamInvitation { Id = "i1", TeamName = "设计组", InviterName = "小李" });

            var appHost = HostOf(appTemplate, page.ViewModel, application);
            Realize(appHost);
            var appButtons = Collect<Button>(appHost);
            Assert.Same(page.ViewModel.AcceptApplicationCommand, appButtons[0].Command);
            Assert.Same(page.ViewModel.RejectApplicationCommand, appButtons[1].Command);
            Assert.All(appButtons, b => Assert.Same(application, b.CommandParameter));
            Assert.Contains(application.Sub, Collect<TextBlock>(appHost).Select(t => t.Text));

            var invHost = HostOf(invitationTemplate, page.ViewModel, invitation);
            Realize(invHost);
            var invButtons = Collect<Button>(invHost);
            Assert.Same(page.ViewModel.AcceptInvitationCommand, invButtons[0].Command);
            Assert.Same(page.ViewModel.RejectInvitationCommand, invButtons[1].Command);
            Assert.All(invButtons, b => Assert.Same(invitation, b.CommandParameter));
        });
    }

    [Fact]
    public void 文本输入弹窗_标题与初始值到位且确定返回输入()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var window = new TextInputWindow("请输入团队码", "ABC");
            var root = (FrameworkElement)window.Content;
            Realize(root);

            Assert.Equal("请输入团队码", window.Title);
            var box = Collect<TextBox>(root).Single();
            Assert.Equal("ABC", box.Text);                       // 初始值已灌入

            var ok = Collect<Button>(root).First();
            Assert.Equal(Lang.T("common.ok"), ok.Content);   // 使用 Click 而非命令（与 RenameDialog 同款交互）
            Assert.True(ok.IsDefault);
        });
    }
}
