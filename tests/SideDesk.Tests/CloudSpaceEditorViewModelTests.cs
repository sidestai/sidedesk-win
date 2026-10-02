using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// CloudSpaceEditViewModel 与 S3SourceEditViewModel 单测（[UI-2] #72 Stage 4d 第七批）：
/// 两个编辑器窗口迁 MVVM 后的行为契约。
/// <para>
/// 整改前它们是 <c>SettingsWindow.xaml.cs</c> 里的 <c>ShowCloudSpaceEditDialog</c>（142 行）与
/// <c>ShowS3SourceEditDialog</c>（200 行）——命令式建窗、校验直接弹 <c>MessageBox.Show</c>、
/// 密码经 DPAPI 静态管理器加密，零测试覆盖。
/// 现在域经 <see cref="ICloudSpaceStore"/> 注入替身、连接测试函数可注入，
/// 完全脱离 WPF、DPAPI 与网络。测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身。
/// </para>
/// </summary>
public class CloudSpaceEditorViewModelTests
{
    /// <summary>云空间域替身（与页面单测同款，编辑器只用到其中一部分）</summary>
    private sealed class SpyStore : ICloudSpaceStore
    {
        public List<CloudSpace> SpaceList { get; } = new();

        public Dictionary<string, WebDavSource> Davs { get; } = new();

        public Dictionary<string, S3Source> S3s { get; } = new();

        public List<string> Calls { get; } = new();

        public IReadOnlyList<CloudSpace> Spaces => SpaceList;

        public string DisplayName(CloudSpace space) => space.Name;

        public string DisplayUrl(CloudSpace space) => space.Url;

        public void AddSpace(CloudSpace space)
        {
            Calls.Add("addSpace");
            SpaceList.Add(space);
        }

        public void UpdateSpace(CloudSpace space) => Calls.Add("updateSpace:" + space.Id);

        public void DeleteSpace(string id) => Calls.Add("deleteSpace:" + id);

        public WebDavSource? FindWebDav(string id) => Davs.TryGetValue(id, out var v) ? v : null;

        public void AddWebDav(WebDavSource source)
        {
            Calls.Add("addDav");
            Davs[source.Id] = source;
        }

        public void UpdateWebDav(WebDavSource source) => Calls.Add("updateDav:" + source.Id);

        public void DeleteWebDav(string id) => Calls.Add("deleteDav:" + id);

        public string EncryptWebDavPassword(string plain) => "enc:" + plain;

        public S3Source? FindS3(string id) => S3s.TryGetValue(id, out var v) ? v : null;

        public void AddS3(S3Source source)
        {
            Calls.Add("addS3");
            S3s[source.Id] = source;
        }

        public void UpdateS3(S3Source source) => Calls.Add("updateS3:" + source.Id);

        public void DeleteS3(string id) => Calls.Add("deleteS3:" + id);

        public string EncryptS3Secret(string plain) => "enc:" + plain;
    }

    private sealed class Fixture
    {
        public SpyStore Store { get; } = new();

        public List<(string Title, string Message)> Messages { get; } = new();

        public List<string> OpenedUrls { get; } = new();

        public (bool ok, string error) TestResult { get; set; } = (true, "");

        public List<string> TestedTargets { get; } = new();

        public CloudSpaceEditViewModel BuildWebDav(CloudSpace? space) => new(
            Store,
            space,
            () => ("c9", "当前团队"),
            testConnection: source =>
            {
                TestedTargets.Add("dav:" + source.Url);
                return Task.FromResult(TestResult);
            })
        {
            ShowMessage = (title, message) => Messages.Add((title, message)),
        };

        public S3SourceEditViewModel BuildS3(S3Source? source) => new(
            Store,
            source,
            () => ("c9", "当前团队"),
            testConnection: s =>
            {
                TestedTargets.Add("s3:" + s.Bucket);
                return Task.FromResult(TestResult);
            })
        {
            ShowMessage = (title, message) => Messages.Add((title, message)),
            OpenExternalUrl = url => OpenedUrls.Add(url),
        };
    }

    // ==================== WebDAV 编辑器 ====================

    [Fact]
    public void WebDAV新建_校验必填_名称与地址分别提示()
    {
        var f = new Fixture();
        var vm = f.BuildWebDav(null);

        Assert.False(vm.Save());
        Assert.Equal(Lang.T("settings.pleaseEnterAName"), f.Messages[^1].Message);

        vm.Name = "自建盘";
        Assert.False(vm.Save());
        Assert.Equal(Lang.T("settings.webdavFillRequired"), f.Messages[^1].Message);
        Assert.Empty(f.Store.Calls);
    }

    [Fact]
    public void WebDAV编辑_回填源配置与团队文案()
    {
        var f = new Fixture();
        var dav = new WebDavSource { Id = "dav-1", Name = "自建盘", Url = "https://dav.x.com/", Username = "u", CorpId = "c1", CorpName = "团队A" };
        f.Store.Davs[dav.Id] = dav;
        var space = new CloudSpace { Id = "d1", Name = "自建盘", Url = dav.Url, RefId = dav.Id, RefType = "webdav" };

        var vm = f.BuildWebDav(space);

        Assert.Equal("自建盘", vm.Name);
        Assert.Equal("https://dav.x.com/", vm.Url);
        Assert.Equal("u", vm.Username);
        Assert.Equal(Lang.TF("settings.cloudDriveTeam", "团队A"), vm.TeamText);
        Assert.Equal(Lang.T("settings.editCloudSpace"), vm.Title);
    }

    [Fact]
    public void WebDAV保存_新建_加密密码_快照团队_并写关联条目()
    {
        var f = new Fixture();
        var vm = f.BuildWebDav(null);
        vm.Name = "自建盘";
        vm.Url = "dav.x.com/";        // 故意缺协议，应自动补 https://
        vm.Password = "pw";

        Assert.True(vm.Save());

        Assert.Contains("addDav", f.Store.Calls);
        Assert.Contains("addSpace", f.Store.Calls);
        var dav = Assert.Single(f.Store.Davs.Values);
        Assert.Equal("https://dav.x.com/", dav.Url);
        Assert.Equal("enc:pw", dav.PasswordEncrypted);
        Assert.Equal("c9", dav.CorpId);
        Assert.Equal("当前团队", dav.CorpName);

        var space = Assert.Single(f.Store.SpaceList);
        Assert.Equal("webdav", space.RefType);
        Assert.Equal(dav.Id, space.RefId);
        Assert.Equal("🌐", space.Icon);
        Assert.Equal("WebDAV", space.Note);
    }

    [Fact]
    public void WebDAV保存_编辑_密码留空_保持原密()
    {
        var f = new Fixture();
        var dav = new WebDavSource { Id = "dav-1", Name = "自建盘", Url = "https://dav.x.com/", PasswordEncrypted = "old-cipher" };
        f.Store.Davs[dav.Id] = dav;
        var space = new CloudSpace { Id = "d1", RefId = dav.Id, RefType = "webdav" };
        var vm = f.BuildWebDav(space);
        vm.Password = "";

        Assert.True(vm.Save());

        Assert.Contains("updateDav:" + dav.Id, f.Store.Calls);
        Assert.Contains("updateSpace:" + space.Id, f.Store.Calls);
        Assert.Equal("old-cipher", dav.PasswordEncrypted);
    }

    [Fact]
    public async Task WebDAV测试连接_成功与失败文案()
    {
        var f = new Fixture();
        var vm = f.BuildWebDav(null);
        vm.Name = "自建盘";
        vm.Url = "https://dav.x.com/";

        await vm.TestAsync();
        Assert.Equal((Lang.T("common.notice"), Lang.T("settings.s3ConnectionOk")), f.Messages[^1]);
        Assert.Equal(Lang.T("settings.testConnection"), vm.TestButtonText);

        f.TestResult = (false, "401");
        await vm.TestAsync();
        Assert.Equal(Lang.T("common.operationFailed"), f.Messages[^1].Title);
        Assert.Equal(Lang.TF("settings.s3ConnectionFailed", "401"), f.Messages[^1].Message);
        Assert.Equal(new[] { "dav:https://dav.x.com/", "dav:https://dav.x.com/" }, f.TestedTargets);
    }

    // ==================== S3 编辑器 ====================

    [Fact]
    public void S3新建_必填校验提示()
    {
        var f = new Fixture();
        var vm = f.BuildS3(null);

        Assert.False(vm.Save());
        Assert.Equal(Lang.T("settings.s3FillRequired"), f.Messages[^1].Message);
        Assert.Empty(f.Store.Calls);
    }

    [Fact]
    public void S3保存_新建_名称兜底_建立关联条目()
    {
        var f = new Fixture();
        var vm = f.BuildS3(null);
        vm.Bucket = "bkt";
        vm.Region = "us-east-1";
        vm.AccessKeyId = "ak";
        vm.SecretKey = "sk";

        Assert.True(vm.Save());

        var source = Assert.Single(f.Store.S3s.Values);
        Assert.Equal("S3 · bkt", source.Name);
        Assert.Equal("enc:sk", source.SecretKeyEncrypted);
        Assert.Null(source.SessionTokenEncrypted);        // 未填会话令牌 → null
        Assert.Equal("c9", source.CorpId);

        var space = Assert.Single(f.Store.SpaceList);
        Assert.Equal("S3://bkt · us-east-1", space.Url);
        Assert.Equal("🪣", space.Icon);
        Assert.Equal("s3", space.RefType);
        Assert.Equal(source.Id, space.RefId);
    }

    [Fact]
    public void S3保存_编辑_更新已有关联条目()
    {
        var f = new Fixture();
        var source = new S3Source { Id = "s3-1", Name = "旧名", Bucket = "bkt", Region = "us-east-1", AccessKeyId = "ak", SecretKeyEncrypted = "old" };
        f.Store.S3s[source.Id] = source;
        var space = new CloudSpace { Id = "s1", Name = "旧名", RefId = source.Id, RefType = "s3" };
        f.Store.SpaceList.Add(space);

        var vm = f.BuildS3(source);
        vm.Name = "新名";
        vm.SecretKey = "sk2";
        vm.SessionToken = "tok";

        Assert.True(vm.Save());

        Assert.Contains("updateS3:" + source.Id, f.Store.Calls);
        Assert.Contains("updateSpace:" + space.Id, f.Store.Calls);
        Assert.Equal("新名", space.Name);
        Assert.Equal("S3://bkt · us-east-1", space.Url);
        Assert.Equal("enc:tok", source.SessionTokenEncrypted);
    }

    [Fact]
    public async Task S3测试连接_成功与失败文案()
    {
        var f = new Fixture();
        var vm = f.BuildS3(null);
        vm.Bucket = "bkt";
        vm.Region = "us-east-1";
        vm.AccessKeyId = "ak";
        vm.SecretKey = "sk";

        f.TestResult = (false, "签名错误");
        await vm.TestAsync();

        Assert.Equal(Lang.T("common.operationFailed"), f.Messages[^1].Title);
        Assert.Equal(Lang.TF("settings.s3ConnectionFailed", "签名错误"), f.Messages[^1].Message);
        Assert.Equal(new[] { "s3:bkt" }, f.TestedTargets);
    }

    [Fact]
    public void S3获取密钥_提示说明并打开AWS凭证页()
    {
        var f = new Fixture();
        var vm = f.BuildS3(null);

        vm.OpenWebGuideCommand.Execute(null);

        Assert.Equal((Lang.T("settings.s3WebGuide"), Lang.T("settings.s3WebGuideMsg")), f.Messages[^1]);
        var url = Assert.Single(f.OpenedUrls);
        Assert.StartsWith("https://console.aws.amazon.com/", url);
    }
}
