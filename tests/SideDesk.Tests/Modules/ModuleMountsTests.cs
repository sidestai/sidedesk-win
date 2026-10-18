using System.Collections.Generic;
using Newtonsoft.Json;
using SideDesk.Models;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// mounts 挂载形态声明（#708）的纯逻辑单测：白名单解析、清单反序列化（含缺省与未知值）、
/// 形态判定（HasMount），以及 ModuleUiRuntime 多挂载面键空间的隔离语义——
/// 卡片/工具/悬浮/后台各自独立，RetreatAll 只撤退卡片面。
/// </summary>
public sealed class ModuleMountsTests
{
    // ---------- 白名单解析 ----------

    [Theory]
    [InlineData("card", ModuleMountKind.Card)]
    [InlineData("background", ModuleMountKind.Background)]
    [InlineData("tool", ModuleMountKind.Tool)]
    [InlineData("overlay", ModuleMountKind.Overlay)]
    public void 解析_白名单四值_逐一命中(string raw, ModuleMountKind expected)
    {
        Assert.True(ModuleMounts.TryParse(raw, out var kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Card")]        // 大小写敏感（与门禁同判据）
    [InlineData("widget")]
    [InlineData("card ")]
    public void 解析_白名单外或形态非法_返回false(string raw)
    {
        Assert.False(ModuleMounts.TryParse(raw, out _));
    }

    [Theory]
    [InlineData(ModuleMountKind.Card, "card")]
    [InlineData(ModuleMountKind.Overlay, "overlay")]
    public void 逆向表_枚举转清单字符串(ModuleMountKind kind, string token)
    {
        Assert.Equal(token, ModuleMounts.ToToken(kind));
    }

    // ---------- 清单反序列化 ----------

    [Fact]
    public void 清单_有mounts_全部解析()
    {
        var m = JsonConvert.DeserializeObject<ModuleManifest>(
            """{"id":"demo","mounts":["card","tool"]}""")!;
        Assert.Equal(new[] { ModuleMountKind.Card, ModuleMountKind.Tool }, m.MountKinds);
        Assert.True(m.HasMount(ModuleMountKind.Card));
        Assert.True(m.HasMount(ModuleMountKind.Tool));
        Assert.False(m.HasMount(ModuleMountKind.Background));
        Assert.False(m.HasMount(ModuleMountKind.Overlay));
    }

    [Fact]
    public void 清单_缺mounts字段_空集合_不挂任何UI面()
    {
        // 缺省语义（#708）：未声明 = 纯能力模块（按需拉起），不是缺省当卡片
        var m = JsonConvert.DeserializeObject<ModuleManifest>("""{"id":"demo"}""")!;
        Assert.Empty(m.MountKinds);
        Assert.False(m.HasMount(ModuleMountKind.Card));
    }

    [Fact]
    public void 清单_含未知值_不炸不参与分发_已知值保留()
    {
        // 宽松解析：坏一个字段不废整份清单（未知值只记日志）
        var m = JsonConvert.DeserializeObject<ModuleManifest>(
            """{"id":"demo","mounts":["widget","overlay"]}""")!;
        Assert.Equal(new[] { ModuleMountKind.Overlay }, m.MountKinds);
    }

    // ---------- 运行器挂载面键空间 ----------

    private static ModuleManifest Manifest(string id) =>
        new() { Id = id, Entry = id + ".exe", SourceDirectory = "/nonexistent" };

    [Fact]
    public void 运行器_同键复用_异键隔离()
    {
        var m = Manifest("demo");
        var cardA = ModuleUiRuntime.ForCard("item-1", m);
        var cardAgain = ModuleUiRuntime.ForCard("item-1", m);
        var tool = ModuleUiRuntime.ForSurface(ModuleToolKeys.Tool + "demo", m);

        Assert.Same(cardA, cardAgain);       // 一枚挂载面一枚运行器
        Assert.NotSame(cardA, tool);         // 卡片与工具面互不串台
    }

    [Fact]
    public void 运行器_Retreat只摘单键()
    {
        var m = Manifest("demo");
        var toolKey = ModuleToolKeys.Tool + "demo";
        var tool = ModuleUiRuntime.ForSurface(toolKey, m);

        ModuleUiRuntime.Retreat(toolKey);

        // 撤退后再取：新实例（旧的已 Dispose 归还池）
        var toolAgain = ModuleUiRuntime.ForSurface(toolKey, m);
        Assert.NotSame(tool, toolAgain);
    }

    [Fact]
    public void 运行器_RetreatAll只撤退卡片面_工具面不受牵连()
    {
        var m = Manifest("demo");
        var card = ModuleUiRuntime.ForCard("item-1", m);
        var toolKey = ModuleToolKeys.Tool + "demo";
        var tool = ModuleUiRuntime.ForSurface(toolKey, m);

        ModuleUiRuntime.RetreatAll();

        // 卡片面被清（再取是新实例）；工具面不随侧栏可见性联动（#708：生命周期属于各自容器）
        Assert.NotSame(card, ModuleUiRuntime.ForCard("item-1", m));
        Assert.Same(tool, ModuleUiRuntime.ForSurface(toolKey, m));

        ModuleUiRuntime.Retreat(toolKey);   // 清理，避免跨用例串键
    }
}

/// <summary>挂载面键前缀的测试侧引用（与宿主 Windows/ModuleSurfaceWindows.cs 的公开常量对齐）。</summary>
internal static class ModuleToolKeys
{
    public const string Tool = "tool:";
    public const string Overlay = "overlay:";
}
