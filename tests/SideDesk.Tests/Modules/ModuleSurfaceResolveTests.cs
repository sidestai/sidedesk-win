using System.Collections.Generic;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.Windows;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// 模块窗口激活协议的**纯逻辑**单测（#774，协议见 docs/module-window-protocol.md）。
///
/// <para>只测 <see cref="ModuleSurfaceHost.ResolveSurface"/>：它是这条协议里唯一不碰窗口的部分，
/// 也是唯一"错了会静默生效"的部分（解析错了 = 开错面 / 该拒的没拒）。窗口的创建、单实例命中、
/// lifecycle 时序都需要真 WPF 窗口，属集成/E2E 面，不在本类。</para>
/// </summary>
public sealed class ModuleSurfaceResolveTests
{
    private static ModuleManifest Manifest(params string[] mounts) => new()
    {
        Id = "demo",
        Mounts = new List<string>(mounts),
    };

    // ---------- 阳性：该开的面必须开得出来 ----------

    [Fact]
    public void 只声明tool_缺省解析为tool()
    {
        var (token, code) = ModuleSurfaceHost.ResolveSurface(Manifest("tool"), null);
        Assert.Equal("tool", token);
        Assert.Equal(0, code);
    }

    [Fact]
    public void 只声明overlay_缺省解析为overlay()
    {
        var (token, code) = ModuleSurfaceHost.ResolveSurface(Manifest("overlay"), null);
        Assert.Equal("overlay", token);
        Assert.Equal(0, code);
    }

    [Fact]
    public void 缺省按mounts数组顺序取第一个可开窗形态()
    {
        // 数组顺序即优先级：overlay 写在 tool 前面就该是 overlay
        Assert.Equal("overlay", ModuleSurfaceHost.ResolveSurface(Manifest("overlay", "tool"), null).Token);
        Assert.Equal("tool", ModuleSurfaceHost.ResolveSurface(Manifest("tool", "overlay"), null).Token);
    }

    [Fact]
    public void card与UI形态并存时_跳过card取UI形态()
    {
        var (token, _) = ModuleSurfaceHost.ResolveSurface(Manifest("card", "tool"), null);
        Assert.Equal("tool", token);
    }

    [Fact]
    public void 显式请求已声明的形态_按请求走()
    {
        var m = Manifest("tool", "overlay");
        Assert.Equal("overlay", ModuleSurfaceHost.ResolveSurface(m, "overlay").Token);
        Assert.Equal("tool", ModuleSurfaceHost.ResolveSurface(m, "tool").Token);
    }

    // ---------- 阴性：该拒的必须拒，且码要对 ----------

    [Fact]
    public void 纯card模块请求开窗_回4201()
    {
        // 这是协议 §三 错误表的判据：只声明 card 的模块没有窗口形态可开。
        // 不能"缺省成 tool"——那会造出一个它没声明过的窗口。
        var (token, code) = ModuleSurfaceHost.ResolveSurface(Manifest("card"), null);
        Assert.Null(token);
        Assert.Equal(ModuleSurfaceBridge.NoUiSurface, code);
    }

    [Fact]
    public void 纯background模块请求开窗_回4201()
    {
        var (token, code) = ModuleSurfaceHost.ResolveSurface(Manifest("background"), null);
        Assert.Null(token);
        Assert.Equal(ModuleSurfaceBridge.NoUiSurface, code);
    }

    [Fact]
    public void 未声明mounts_回4201()
    {
        var (token, code) = ModuleSurfaceHost.ResolveSurface(Manifest(), null);
        Assert.Null(token);
        Assert.Equal(ModuleSurfaceBridge.NoUiSurface, code);
    }

    [Fact]
    public void 请求了未声明的形态_回4202()
    {
        // 只要了 tool 却请求 overlay —— 声明问题，不是缺形态
        var (token, code) = ModuleSurfaceHost.ResolveSurface(Manifest("tool"), "overlay");
        Assert.Null(token);
        Assert.Equal(ModuleSurfaceBridge.SurfaceNotDeclared, code);
    }

    [Theory]
    [InlineData("card")]        // 声明了但不能当窗口开
    [InlineData("background")]
    [InlineData("widget")]      // 乱写的形态
    [InlineData("tool ")]       // 尾空格：与门禁同判据，大小写与空白都敏感
    public void 请求不可开窗的形态_回4202(string requested)
    {
        var (token, code) = ModuleSurfaceHost.ResolveSurface(Manifest("tool", "overlay"), requested);
        Assert.Null(token);
        Assert.Equal(ModuleSurfaceBridge.SurfaceNotDeclared, code);
    }

    // ---------- 边界：未知挂载值不影响已声明形态的解析 ----------

    [Fact]
    public void 未知挂载值被忽略_不影响已知形态()
    {
        // 宽松解析：坏一个字段不能让整份清单失效（与 ModuleCatalog 同哲学）
        var (token, code) = ModuleSurfaceHost.ResolveSurface(Manifest("widget", "tool"), null);
        Assert.Equal("tool", token);
        Assert.Equal(0, code);
    }
}
