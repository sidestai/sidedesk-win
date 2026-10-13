using System.IO;
using SideDesk.UI.Yaml;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 模块声明的传输格式（#657）：模块经 <c>ui.declare</c> 传的是 **JSON** 文本
/// （JSON 是 YAML 1.2 的子集，宿主那条 YamlDotNet 校验管线原样吃下）——
/// 这两条用例把"能直接吃 JSON"钉住：换解析器/换格式前必须先红。
/// </summary>
public sealed class JsonDeclarationTests
{
    private const string JsonDeclaration = """
        {"schema":"sideui/v1","id":"vcode","title":"@nativePanel.moduleUi","category":"interactive",
         "body":{"type":"Box","props":{"color":"bg.panel","radius":"card","margin":"0,0,0,2"},
          "children":[{"type":"Stack","props":{"spacing":4,"margin":8,"align":"center"},
           "children":[
            {"type":"Button","if":"{ready}","props":{"label":"@common.open","size":"body"},"events":{"click":"dsh.open"}},
            {"type":"Text","props":{"text":"{statusText}","size":"small","align":"center"}}]}]}}
        """;

    [Fact]
    public void JSON声明_通过白名单校验()
    {
        var errors = UiDocumentValidator.Validate(JsonDeclaration, UiCardHost.Registries, "module:vcode");

        Assert.Empty(errors);
    }

    [Fact]
    public void JSON声明_能载入成文档()
    {
        var doc = UiDocumentLoader.Load(JsonDeclaration, "module:vcode", out var errors);

        Assert.NotNull(doc);
        Assert.Empty(errors);
        Assert.Equal("vcode", doc!.Id);
        Assert.Equal("@nativePanel.moduleUi", doc.Title);
    }

    /// <summary>
    /// **模块真实输出**对拍：<c>fixtures/vcode-declaration.json</c> 不是手写的，
    /// 是 Vcode（Rust 模块）在 Wine 下跑协议驱动抓下来的**原始 `ui.declare` 载荷**——
    /// 它证明"模块发出来的那份声明，宿主真能原样校验并载入"（跨仓那一环）。
    /// 模块改声明后需重新抓取（步骤见 Vcode 仓 README 的端到端一节）。
    /// </summary>
    [Fact]
    public void Vcode模块的真实声明_过白名单校验并载入()
    {
        var text = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "vcode-declaration.json"));

        var errors = UiDocumentValidator.Validate(text, UiCardHost.Registries, "module:vcode");
        Assert.Empty(errors);

        var doc = UiDocumentLoader.Load(text, "module:vcode", out var loadErrors);
        Assert.NotNull(doc);
        Assert.Empty(loadErrors);
        Assert.Equal("vcode", doc!.Id);
    }
}
