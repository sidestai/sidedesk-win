using System.Collections.Generic;
using SideDesk.Models;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 内置微屏云盘的「文件归属」判定（#790）。
///
/// <para>背景：旧版本把内置空间的 Id 存成运行时 <c>Guid.NewGuid()</c>，迁移/重装后就会变；
/// 文件区里早先导入的云文件存着旧 Id，精确匹配必然失败，于是点击落进静默分支、毫无反应。
/// 判定因此必须带「按名称再认一次」的兜底。</para>
/// </summary>
public class CloudFileResolverTests
{
    private const string StableId = CloudSpace.BuiltinSideDeskId;

    private static List<CloudSpace> BuiltinSpaces(string id) => new()
    {
        new CloudSpace { Id = id, Name = "微屏云盘", Url = "内置", IsBuiltin = true },
    };

    private static FileAreaItem CloudFile(string? spaceId, string? spaceName = "微屏云盘", string? fileId = "f-1")
        => new() { CloudSpaceId = spaceId, CloudSpaceName = spaceName, CloudFileId = fileId, Name = "a.png" };

    [Fact]
    public void 内置空间_固定Id_精确匹配命中()
        => Assert.True(CloudFileResolver.IsBuiltinCloudFile(CloudFile(StableId), BuiltinSpaces(StableId)));

    [Fact]
    public void 旧记录指向已失效的随机Guid_按名称兜底仍命中()
    {
        // 这正是一个真实升级现场：文件里存的还是老 Id，空间表里已经是固定 Id
        var spaces = BuiltinSpaces(StableId);
        Assert.True(CloudFileResolver.IsBuiltinCloudFile(CloudFile("旧版本的随机guid"), spaces));
    }

    [Fact]
    public void 缺CloudFileId_即使空间命中也不认()
        => Assert.False(CloudFileResolver.IsBuiltinCloudFile(CloudFile(StableId, fileId: null), BuiltinSpaces(StableId)));

    [Fact]
    public void 非内置空间_不认()
    {
        var spaces = new List<CloudSpace>
        {
            new CloudSpace { Id = "s3-1", Name = "我的S3", Url = "https://x", IsBuiltin = false },
        };
        Assert.False(CloudFileResolver.IsBuiltinCloudFile(CloudFile("s3-1", spaceName: "我的S3"), spaces));
    }

    [Fact]
    public void 名称不符且Id失配_不认()
        => Assert.False(CloudFileResolver.IsBuiltinCloudFile(CloudFile("bad", spaceName: "别的盘"), BuiltinSpaces(StableId)));

    [Fact]
    public void 复制链接_http真链照抄()
        => Assert.Equal("https://example.com/a", CloudFileResolver.ShareableLinkOrNull(new FileAreaItem { CloudUrl = "https://example.com/a" }));

    [Fact]
    public void 复制链接_内部对象键不外露()
    {
        // #790：云文件的 Path 是 cloud-drive/{corpId}/{文件名}，不能当链接给用户
        var item = new FileAreaItem { CloudUrl = null, Path = "cloud-drive/123/微信图片.png" };
        Assert.Null(CloudFileResolver.ShareableLinkOrNull(item));
    }

    [Fact]
    public void 复制链接_非http协议不认()
        => Assert.Null(CloudFileResolver.ShareableLinkOrNull(new FileAreaItem { CloudUrl = "file:///C:/x" }));
}
