using System.Text.Json;
using SideDesk.Models;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// 模块 UI 运行器的纯逻辑单测（#657 批 2）：只覆盖**状态包摊平**这一条——
/// 起真边车要真产物，那部分归集成档；这里钉住"模块声明什么键，卡片就能绑什么路径"。
/// </summary>
public sealed class ModuleUiRuntimeTests
{
    private static ModuleUiRuntime NewRuntime() =>
        new(new ModuleManifest { Id = "demo", Entry = "demo.exe", SourceDirectory = "/nonexistent" });

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void 状态包_按顶层键摊平_四类值都能取()
    {
        var rt = NewRuntime();
        rt.OnEvent("state", Json("""{"state":"running","count":3,"ok":true,"missing":null}"""));

        Assert.True(rt.TryGetState("state", out var s));
        Assert.Equal("running", s);

        Assert.True(rt.TryGetState("count", out var n));
        Assert.Equal(3L, n);

        Assert.True(rt.TryGetState("ok", out var b));
        Assert.Equal(true, b);

        Assert.True(rt.TryGetState("missing", out var nul));
        Assert.Null(nul);

        Assert.False(rt.TryGetState("nope", out _));   // 未知路径 = false（渲染器据此走空值）
    }

    [Fact]
    public void 状态包_非state话题_一律忽略()
    {
        var rt = NewRuntime();
        rt.OnEvent("other", Json("""{"state":"running"}"""));

        Assert.False(rt.TryGetState("state", out _));
    }

    [Fact]
    public void 状态包_坏载荷_忽略而不抛()
    {
        var rt = NewRuntime();
        rt.OnEvent("state", Json("""[1,2,3]"""));      // 非对象
        rt.OnEvent("state", null);                     // 缺载荷

        Assert.False(rt.TryGetState("state", out _));
    }

    [Fact]
    public void 状态包_后续帧覆盖同键()
    {
        var rt = NewRuntime();
        rt.OnEvent("state", Json("""{"state":"stopped"}"""));
        rt.OnEvent("state", Json("""{"state":"running"}"""));

        Assert.True(rt.TryGetState("state", out var s));
        Assert.Equal("running", s);
    }

    [Fact]
    public void 状态变化_触发Changed()
    {
        var rt = NewRuntime();
        var fired = 0;
        rt.Changed += () => fired++;

        rt.OnEvent("state", Json("""{"state":"running"}"""));
        rt.OnEvent("other", Json("""{"state":"running"}"""));   // 不触发

        Assert.Equal(1, fired);
    }
}
