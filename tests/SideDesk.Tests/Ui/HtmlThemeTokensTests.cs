using System.Windows;
using System.Windows.Media;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// HTML 插件主题变量注入（issue #364 / ADR-0030 第二通道）的钉板测试：
/// ① 语义名 → <c>--sd-*</c> 变量名的命名规则（<c>.</c> → <c>-</c>）；
/// ② WPF 颜色 → CSS 颜色的取值口径（不透明 #RRGGBB / 半透明 rgba()）；
/// ③ 无 Application（单测宿主）时 <see cref="HtmlThemeTokens.BuildMap"/> 回落空表而不抛。
/// 全量变量表的正确性由词汇表单一事实源（tokens.v1.json）与 ThemeManager 的键覆盖链保证，
/// 这里只钉命名与换算规则——它们是插件侧契约，变了会破坏已发布插件。
/// </summary>
public class HtmlThemeTokensTests
{
    [Theory]
    [InlineData("text.muted", "--sd-text-muted")]
    [InlineData("bg.panel", "--sd-bg-panel")]
    [InlineData("accent", "--sd-accent")]
    [InlineData("font.body", "--sd-font-body")]
    [InlineData("radius.card", "--sd-radius-card")]
    public void 语义名按规则映射为CSS变量名(string semantic, string expected)
    {
        Assert.Equal(expected, HtmlThemeTokens.VarName(semantic));
    }

    [Fact]
    public void 不透明颜色转大写hex()
    {
        Assert.Equal("#40C977", HtmlThemeTokens.ToCssColor(Color.FromRgb(0x40, 0xC9, 0x77)));
        Assert.Equal("#000000", HtmlThemeTokens.ToCssColor(Colors.Black));
    }

    [Fact]
    public void 半透明颜色转rgba且alpha保留三位小数()
    {
        // 0.14 透明度（插件自有 --line 的典型写法）→ 36/255 ≈ 0.141
        Assert.Equal("rgba(232,228,216,0.141)",
            HtmlThemeTokens.ToCssColor(Color.FromArgb(36, 232, 228, 216)));
        // 完全不透明走 hex 分支而非 rgba(...,1)
        Assert.Equal("#E8E4D8", HtmlThemeTokens.ToCssColor(Color.FromArgb(255, 232, 228, 216)));
    }

    [Fact]
    public void 无Application时构建返回空表不抛()
    {
        // 单测宿主没有 Application（与 StatusTokenTests 等同环境）；
        // 真机路径由 ThemeManager 根级覆盖 + TryFindResource 解析链保证
        if (Application.Current != null) return; // 其他测试若建了 Application 则跳过
        Assert.Empty(HtmlThemeTokens.BuildMap());
    }
}
