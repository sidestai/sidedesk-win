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
}
