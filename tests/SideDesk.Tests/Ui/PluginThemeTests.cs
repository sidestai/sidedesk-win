using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 插件主题契约（issue #362 / ADR-0030）的纯函数面：token 词汇表来自随包 tokens.v1.json，
/// 未知 token 一律回落而不是抛（插件兼容旧版宿主的方式）。绑定的动态引用行为属 WPF 视觉树，
/// 由集成测试覆盖，这里只钉「表驱动 + 回落」这两条契约。
/// </summary>
public class PluginThemeTests
{
    [Fact]
    public void 词汇表含插件契约新增的状态色token()
    {
        Assert.Contains("status.success", PluginTheme.Tokens("constant"));
        Assert.Contains("status.danger", PluginTheme.Tokens("constant"));
        // brush 槽位对 constant 段的回落规则（与渲染器/校验器同判据）
        Assert.Contains("accent", PluginTheme.Tokens("brush"));
    }

    [Fact]
    public void 未知token快照回落_不抛异常()
    {
        // 无 Application 的单测进程里 TryFindResource 不可达：未知 token 与无 Application 都必须走回落
        Assert.Equal(7.5, PluginTheme.FontSize("no.such.token", 7.5));
        Assert.Equal(3, PluginTheme.Radius("no.such.token", 3).TopLeft);
        Assert.Null(PluginTheme.GetBrush("no.such.token"));
        Assert.Null(PluginTheme.Style("no.such.token"));
    }
}
