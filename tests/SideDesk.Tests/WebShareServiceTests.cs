using System.Linq;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// WebShareService 单测（#57）：渠道表完整性、分享规划策略、注入脚本的结构性约束。
/// 进程检测（IsRunning/GetAvailableChannels）依赖本机进程环境，不在此断言具体渠道的在场。
/// </summary>
public class WebShareServiceTests
{
    [Fact]
    public void 渠道表_五渠道且ID唯一()
    {
        Assert.Equal(5, WebShareService.Channels.Length);
        Assert.Equal(WebShareService.Channels.Length, WebShareService.Channels.Select(c => c.Id).Distinct().Count());
        Assert.All(WebShareService.Channels, c => Assert.NotEmpty(c.ProcessNames));
        Assert.All(WebShareService.Channels, c => Assert.NotEmpty(c.NameKey));
    }

    [Fact]
    public void 渠道表_微信覆盖新旧进程名_钉钉飞书有官方scheme_微信QQ企微无()
    {
        var wechat = WebShareService.Channels.First(c => c.Id == "wechat");
        Assert.Contains("Weixin", wechat.ProcessNames);   // 4.x
        Assert.Contains("WeChat", wechat.ProcessNames);   // 3.x
        Assert.Null(wechat.ShareSchemeTemplate);          // 无官方桌面分享接口

        Assert.Null(WebShareService.Channels.First(c => c.Id == "qq").ShareSchemeTemplate);
        Assert.Null(WebShareService.Channels.First(c => c.Id == "wecom").ShareSchemeTemplate);

        Assert.NotNull(WebShareService.Channels.First(c => c.Id == "dingtalk").ShareSchemeTemplate);
        Assert.NotNull(WebShareService.Channels.First(c => c.Id == "feishu").ShareSchemeTemplate);
    }

    [Fact]
    public void PlanShare_钉钉_官方scheme且URL已编码()
    {
        // 预置钉钉进程在跑的环境不可假设：直接验证模板渲染逻辑（绕过 IsRunning 的规划级测试见下）
        var dingtalk = WebShareService.Channels.First(c => c.Id == "dingtalk");
        var uri = dingtalk.ShareSchemeTemplate!.Replace("{url}", System.Web.HttpUtility.UrlEncode("https://www.bing.com/search?q=a b"));
        Assert.DoesNotContain(" ", uri.Split('?')[1]);
        Assert.StartsWith("dingtalk://", uri);
    }

    [Fact]
    public void PlanShare_未知渠道_返回null()
    {
        // 渠道不在表内 → null（在跑与否不掩盖未知渠道错误）
        Assert.Null(WebShareService.PlanShare("notexist", "t", "https://x.com"));
    }

    [Fact]
    public void 注入脚本_结构性约束_顶层守卫_fixed定位_CSP安全_复制首项()
    {
        var js = WebShareService.BuildInjectionScript("复制链接X", "分享Y");

        // 文案已翻译嵌入（JSON 转义）
        Assert.Contains("复制链接X", js);
        Assert.Contains("分享Y", js);
        // 仅顶层文档注入（iframe 守卫）
        Assert.Contains("window.self !== window.top", js);
        // 右下角 fixed 悬浮
        Assert.Contains("position", js);
        Assert.Contains("fixed", js);
        Assert.Contains("'16px'", js);
        // CSP 安全：不注入 <style> 标签文本（样式全走 CSSOM）
        Assert.DoesNotContain("<style", js);
        // 幂等哨兵
        Assert.Contains("__sdFloatBar", js);
        // 圆形主按钮（border-radius 50%）+ i18n 文案作 title
        Assert.Contains("'50%'", js);
        Assert.Contains("b.title = label", js);
        // 再点收起：展开态点击直接隐藏，不再发 shareMenu
        Assert.Contains("menu.style.display === 'flex'", js);
        // 复制固定为面板第一项（最顶），在渠道项之前 append
        var copyPos = js.IndexOf("L.copy", System.StringComparison.Ordinal);
        var channelPos = js.IndexOf("channels.forEach", System.StringComparison.Ordinal);
        Assert.True(copyPos >= 0 && channelPos > copyPos, "复制项必须先于渠道项 append");
        // 动作回宿主
        Assert.Contains("postMessage", js);
    }
}
