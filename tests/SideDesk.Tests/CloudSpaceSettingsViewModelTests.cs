using System;
using System.Collections.Generic;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// CloudSpaceSettingsViewModel 单测（[UI-2] #72 Stage 4d 第七批）：设置-云空间页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这一段是 <c>SettingsWindow.xaml.cs</c> 的 <c>RefreshCloudSpaceList()</c>：214 行命令式行构建，
/// 内置 / S3 / WebDAV / 纯网址四种分支各建一套按钮、删除确认直接调 <c>MessageBox.Show</c>，零测试覆盖。
/// 现在域经 <see cref="ICloudSpaceStore"/> 注入替身、打开各类窗口与外部链接经钩子注入，
/// 完全脱离 WPF、SQLite 与 DPAPI。测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身。
/// </para>
/// </summary>
public class CloudSpaceSettingsViewModelTests
{
    /// <summary>云空间域替身：三张内存表 + 调用记录</summary>
    private sealed class SpyStore : ICloudSpaceStore
    {
        public List<CloudSpace> SpaceList { get; } = new();

        public Dictionary<string, WebDavSource> Davs { get; } = new();

        public Dictionary<string, S3Source> S3s { get; } = new();

        public List<string> Calls { get; } = new();

        public IReadOnlyList<CloudSpace> Spaces => SpaceList;

        public string DisplayName(CloudSpace space) => string.IsNullOrEmpty(space.Name) ? "(无名称)" : space.Name;

        public string DisplayUrl(CloudSpace space) => space.Url;

        public void AddSpace(CloudSpace space)
        {
            Calls.Add("addSpace");
            SpaceList.Add(space);
        }

        public void UpdateSpace(CloudSpace space) => Calls.Add("updateSpace:" + space.Id);

        public void DeleteSpace(string id)
        {
            Calls.Add("deleteSpace:" + id);
            SpaceList.RemoveAll(s => s.Id == id);
        }

        public WebDavSource? FindWebDav(string id) => Davs.TryGetValue(id, out var v) ? v : null;

        public void AddWebDav(WebDavSource source)
        {
            Calls.Add("addDav");
            Davs[source.Id] = source;
        }

        public void UpdateWebDav(WebDavSource source) => Calls.Add("updateDav:" + source.Id);

        public void DeleteWebDav(string id)
        {
            Calls.Add("deleteDav:" + id);
            Davs.Remove(id);
        }

        public string EncryptWebDavPassword(string plain) => "enc:" + plain;

        public S3Source? FindS3(string id) => S3s.TryGetValue(id, out var v) ? v : null;

        public void AddS3(S3Source source)
        {
            Calls.Add("addS3");
            S3s[source.Id] = source;
        }

        public void UpdateS3(S3Source source) => Calls.Add("updateS3:" + source.Id);

        public void DeleteS3(string id)
        {
            Calls.Add("deleteS3:" + id);
            S3s.Remove(id);
        }

        public string EncryptS3Secret(string plain) => "enc:" + plain;
    }

    /// <summary>装配好的测试夹具：一条内置 + 一条纯网址 + 关联 S3 / WebDAV 各一条</summary>
    private sealed class Fixture
    {
        public SpyStore Store { get; } = new();

        public List<string> OpenedUrls { get; } = new();

        public int BaiduPanCalls { get; private set; }

        public int CloudDriveCalls { get; private set; }

        public List<S3Source> OpenedS3 { get; } = new();

        public List<WebDavSource> OpenedDav { get; } = new();

        public List<CloudSpace?> EditedWebDav { get; } = new();

        public List<S3Source?> EditedS3 { get; } = new();

        public bool ConfirmResult { get; set; } = true;

        public List<(string Message, string Title)> Confirms { get; } = new();

        public CloudSpace Builtin { get; } = new() { Id = "b1", Name = "百度网盘", Url = "https://pan.baidu.com", IsBuiltin = true, Icon = "☁️" };

        public CloudSpace Plain { get; } = new() { Id = "p1", Name = "我的网盘", Url = "https://example.com/x" };

        public S3Source S3 { get; } = new() { Id = "s3-1", Name = "团队桶", Bucket = "bkt", Region = "us-east-1", CorpId = "c1", CorpName = "团队A" };

        public WebDavSource Dav { get; } = new() { Id = "dav-1", Name = "自建盘", Url = "https://dav.x.com/" };

        public CloudSpace S3Space { get; }

        public CloudSpace DavSpace { get; }

        public Fixture()
        {
            S3Space = new CloudSpace { Id = "s1", Name = S3.Name, Url = "S3://bkt · us-east-1", RefId = S3.Id, RefType = "s3" };
            DavSpace = new CloudSpace { Id = "d1", Name = Dav.Name, Url = Dav.Url, RefId = Dav.Id, RefType = "webdav" };
            Store.SpaceList.Add(Builtin);
            Store.SpaceList.Add(Plain);
            Store.SpaceList.Add(S3Space);
            Store.SpaceList.Add(DavSpace);
            Store.S3s[S3.Id] = S3;
            Store.Davs[Dav.Id] = Dav;
        }

        public CloudSpaceSettingsViewModel Build() => new(Store, () => ("c9", "当前团队"))
        {
            Confirm = (message, title) =>
            {
                Confirms.Add((message, title));
                return ConfirmResult;
            },
            OpenExternalUrl = url => OpenedUrls.Add(url),
            OpenBaiduPan = () => BaiduPanCalls++,
            OpenCloudDrive = () => CloudDriveCalls++,
            OpenCloudDriveForS3 = s => OpenedS3.Add(s),
            OpenCloudDriveForWebDav = d => OpenedDav.Add(d),
            OpenWebDavEditor = space => EditedWebDav.Add(space),
            OpenS3Editor = source => EditedS3.Add(source),
        };
    }

    [Fact]
    public void 装载_四种分支的标记与徽章()
    {
        var f = new Fixture();
        var vm = f.Build();

        Assert.Equal(4, vm.Spaces.Count);
        Assert.False(vm.HasNoSpaces);

        var builtin = vm.Spaces[0];
        Assert.True(builtin.IsBuiltin);
        Assert.False(builtin.CanEditOrDelete);
        Assert.False(builtin.HasTeamBadge);
        Assert.Equal("百度网盘", builtin.RawName);

        var plain = vm.Spaces[1];
        Assert.False(plain.IsBuiltin);
        Assert.True(plain.CanEditOrDelete);
        Assert.Null(plain.RefType);

        var s3 = vm.Spaces[2];
        Assert.Equal("s3", s3.RefType);
        Assert.True(s3.HasTeamBadge);
        Assert.Equal(Lang.TF("settings.cloudDriveTeam", "团队A"), s3.TeamBadge);

        var dav = vm.Spaces[3];
        Assert.Equal("webdav", dav.RefType);
        Assert.False(dav.HasTeamBadge);
    }

    [Fact]
    public void 空列表_显示空态()
    {
        var f = new Fixture();
        f.Store.SpaceList.Clear();

        var vm = f.Build();

        Assert.Empty(vm.Spaces);
        Assert.True(vm.HasNoSpaces);
    }

    [Fact]
    public void 打开_内置走对应窗口_纯网址走系统浏览器()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.OpenSpace(vm.Spaces[0]);                 // 百度网盘
        vm.OpenSpace(vm.Spaces[1]);                 // 纯网址

        Assert.Equal(1, f.BaiduPanCalls);
        Assert.Equal(0, f.CloudDriveCalls);
        Assert.Equal(new[] { "https://example.com/x" }, f.OpenedUrls);
    }

    [Fact]
    public void 打开_直连S3与WebDAV走云盘窗口()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.OpenSpace(vm.Spaces[2]);                 // S3
        vm.OpenSpace(vm.Spaces[3]);                 // WebDAV

        Assert.Equal(new[] { f.S3 }, f.OpenedS3);
        Assert.Equal(new[] { f.Dav }, f.OpenedDav);
        Assert.Equal(0, f.CloudDriveCalls);
    }

    [Fact]
    public void 编辑_S3走S3编辑器_其余走WebDAV编辑器_内置不参与()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.EditSpace(vm.Spaces[0]);                 // 内置 → 不动
        vm.EditSpace(vm.Spaces[2]);                 // S3
        vm.EditSpace(vm.Spaces[1]);                 // 纯网址 → WebDAV 编辑器

        Assert.Empty(f.EditedWebDav.FindAll(s => s != null && s.IsBuiltin));
        Assert.Equal(new[] { f.S3 }, f.EditedS3);
        Assert.Single(f.EditedWebDav);
        Assert.Equal("p1", f.EditedWebDav[0]!.Id);
    }

    [Fact]
    public void 删除_S3与WebDAV连源一起删_纯网址只删条目()
    {
        var f = new Fixture();
        var vm = f.Build();
        var plainRow = vm.Spaces[1];
        var s3Row = vm.Spaces[2];
        var davRow = vm.Spaces[3];

        vm.DeleteSpace(s3Row);                      // S3：连源一起删
        Assert.Contains("deleteS3:s3-1", f.Store.Calls);
        Assert.Contains("deleteSpace:s1", f.Store.Calls);

        f.Store.Calls.Clear();
        vm.DeleteSpace(davRow);                     // WebDAV：连源一起删
        Assert.Contains("deleteDav:dav-1", f.Store.Calls);
        Assert.Contains("deleteSpace:d1", f.Store.Calls);

        f.Store.Calls.Clear();
        vm.DeleteSpace(plainRow);                   // 纯网址：只删条目
        Assert.Contains("deleteSpace:p1", f.Store.Calls);
        Assert.DoesNotContain(f.Store.Calls, c => c.StartsWith("deleteS3") || c.StartsWith("deleteDav"));
    }


    [Fact]
    public void 删除_确认文案带名称_取消则不动()
    {
        var f = new Fixture { ConfirmResult = false };
        var vm = f.Build();

        vm.DeleteSpace(vm.Spaces[1]);

        var confirm = Assert.Single(f.Confirms);
        Assert.Equal(Lang.TF("settings.deleteCloudSpace", "我的网盘"), confirm.Message);
        Assert.Equal(Lang.T("cloudDrive.confirmDeletion"), confirm.Title);
        Assert.Empty(f.Store.Calls);
    }

    [Fact]
    public void 内置项_删除不做任何事()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.DeleteSpace(vm.Spaces[0]);

        Assert.Empty(f.Confirms);
        Assert.Empty(f.Store.Calls);
    }

    [Fact]
    public void 团队显示名_空团队显示个人_缺名回退Id()
    {
        Assert.Equal(Lang.T("common.personal"), CloudSpaceSettingsViewModel.CorpDisplay(null, null));
        Assert.Equal(Lang.T("common.personal"), CloudSpaceSettingsViewModel.CorpDisplay("", "团队A"));
        Assert.Equal("团队A", CloudSpaceSettingsViewModel.CorpDisplay("c1", "团队A"));
        Assert.Equal("c1", CloudSpaceSettingsViewModel.CorpDisplay("c1", ""));
        Assert.Equal(("c9", "当前团队"), new CloudSpaceSettingsViewModel(new SpyStore(), () => ("c9", "当前团队")).CurrentCorp());
    }

    [Fact]
    public void 行命令_参数不是行模型时安静返回()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.OpenSpaceCommand.Execute(null);
        vm.EditSpaceCommand.Execute("不是行");
        vm.DeleteSpaceCommand.Execute(null);

        Assert.Empty(f.OpenedUrls);
        Assert.Empty(f.EditedS3);
        Assert.Empty(f.Store.Calls);
    }
}
