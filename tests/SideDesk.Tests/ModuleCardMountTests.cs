using System.Collections.Generic;
using Newtonsoft.Json;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 模块清单 mounts 解析与 card 挂载判定（#732）。
/// 用户装了 mounts:["card"] 的第三方模块，模块卡选择菜单里却看不到它。
/// </summary>
public class ModuleCardMountTests
{
    private const string VcodeJson = """
    {
      "id": "vcode",
      "name": "Vcode",
      "entry": "vcode.exe",
      "mounts": ["card"],
      "apiVersion": 1
    }
    """;

    [Fact]
    public void Vcode清单_声明card_应判定为卡片形态()
    {
        var m = JsonConvert.DeserializeObject<ModuleManifest>(VcodeJson);
        Assert.NotNull(m);
        Assert.Equal("vcode", m!.Id);
        Assert.True(m.HasMount(ModuleMountKind.Card));
    }

    [Fact]
    public void 大小写不符_ordinal匹配不认()
    {
        var m = JsonConvert.DeserializeObject<ModuleManifest>("""{"id":"x","mounts":["Card"]}""");
        Assert.False(m!.HasMount(ModuleMountKind.Card));
    }

    [Fact]
    public void 未知挂载值_不炸反序列化()
    {
        var m = JsonConvert.DeserializeObject<ModuleManifest>("""{"id":"x","mounts":["weird"]}""");
        Assert.Single(m!.Mounts);
        Assert.Empty(m.MountKinds);
    }

    [Fact]
    public void 多形态_含card即成立()
    {
        var m = JsonConvert.DeserializeObject<ModuleManifest>("""{"id":"x","mounts":["tool","card"]}""");
        Assert.True(m!.HasMount(ModuleMountKind.Card));
        Assert.True(m.HasMount(ModuleMountKind.Tool));
    }
}
