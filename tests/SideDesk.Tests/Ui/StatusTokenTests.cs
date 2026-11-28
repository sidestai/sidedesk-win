using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using SideDesk.UI.Yaml;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 状态色 token 组（[UI-2] #72 Stage 4e 第十一批落地，第十四批补倒计时三色）。这一组的目的是
/// **解开被主题门禁挡住的卡**（好友 / 计时器 / 倒计时）：颜色字面量进不了新节点
/// （新文件耦合额度为 0），进常量表后节点只需引用语义名。
///
/// <para>钉住三件事：① 九个语义名到资源键的映射（渲染器与校验器两侧同一判据）；
/// ② 每个键在 <c>Styles.xaml</c> 里的色值与**旧的字面量逐一相等**（迁移不得改外观）；
/// ③ <c>timer.stopped</c> 与 WPF 的 <c>Brushes.IndianRed</c> **逐位一致**（旧实现用的正是它）。
/// 常量必须落在与主题无关的样式表 —— 这条由 <see cref="UiDocumentValidatorTests"/> 的专门锁管，
/// 这里只管色值本身。</para>
/// </summary>
public class StatusTokenTests
{
    private static readonly UiRegistries Reg = UiCardHost.Registries;

    private static string RepoRoot()
    {
        var d = AppContext.BaseDirectory;
        while (d != null && !File.Exists(Path.Combine(d, "SideDesk.slnx")))
            d = Directory.GetParent(d)?.FullName;
        Assert.NotNull(d);
        return d!;
    }

    private static string StylesXaml() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "src", "SideDesk", "Themes", "Styles.xaml"));

    /// <summary>从 Styles.xaml 里取某个键的色值（测试直接读仓库文件，钉的是"表里写的值"）</summary>
    private static string ColorOf(string key)
    {
        var m = Regex.Match(StylesXaml(), $"x:Key=\"{Regex.Escape(key)}\"\\s+Color=\"([^\"]+)\"");
        Assert.True(m.Success, $"Styles.xaml 里找不到键 {key} 的色值");
        return m.Groups[1].Value;
    }

    public static IEnumerable<object[]> StatusTokens() => new[]
    {
        new object[] { "status.friendOnline",  "BrushStatusFriendOnline",  "#4CAF50" },
        new object[] { "status.friendAway",    "BrushStatusFriendAway",    "#FFB300" },
        new object[] { "status.friendBusy",    "BrushStatusFriendBusy",    "#F44336" },
        new object[] { "status.friendOffline", "BrushStatusFriendOffline", "#9E9E9E" },
        new object[] { "timer.running",        "BrushTimerRunning",        "#3498DB" },
        // 第十四批（倒计时卡迁移同批）：三态语义色按状态命名，不按颜色
        new object[] { "countdown.running",    "BrushCountdownRunning",    "#FF8C00" },
        new object[] { "countdown.ready",      "BrushCountdownReady",      "#2EA043" },
        new object[] { "countdown.finished",   "BrushCountdownFinished",   "#FF4500" },
        // 插件主题契约批（issue #362）：通用「状态良好 / 超限告警」语义位，色值取 ADR-0007 的 Codex 色阶令牌
        new object[] { "status.success",       "BrushStatusSuccess",       "#40C977" },
        new object[] { "status.danger",        "BrushStatusDanger",        "#FA423E" },
    };

    [Theory]
    [MemberData(nameof(StatusTokens))]
    public void 语义名映射到资源键_且色值与旧字面量逐字相等(string semantic, string key, string color)
    {
        Assert.Equal(key, Reg.ResourceKey("brush", semantic));
        Assert.True(Reg.IsToken("brush", semantic));
        Assert.Equal(color, ColorOf(key));   // 迁移不得改外观
    }

    [Fact]
    public void 计时器停止态_与WPF的IndianRed逐位一致()
    {
        // 旧实现写的是 Brushes.IndianRed（BCL 静态，绕过门禁但也是"魔法色"）——
        // 常量表里的值必须与它逐位相同，否则圆钮外观会变。
        // 按 Color 值比较（不是字符串：Color.ToString() 带 alpha 前缀，与 XAML 里的简写形式不同）
        Assert.Equal("BrushTimerStopped", Reg.ResourceKey("brush", "timer.stopped"));
        var fromXaml = (Color)ColorConverter.ConvertFromString(ColorOf("BrushTimerStopped"));
        Assert.Equal(Brushes.IndianRed.Color, fromXaml);
    }

    [Fact]
    public void 倒计时三态色_与旧字面量逐位一致()
    {
        // 旧实现：运行态 Brushes.DarkOrange、就绪态 rgb(46,160,67)、已到期态 Brushes.OrangeRed。
        // 常量表里的值必须与它们逐位相同，否则圆钮与时间显示的外观会变。
        // 按 Color 值比较（不按字符串：Color.ToString() 带 alpha 前缀，与 XAML 的简写形式不同）。
        Assert.Equal(Brushes.DarkOrange.Color,
            (Color)ColorConverter.ConvertFromString(ColorOf("BrushCountdownRunning")));
        Assert.Equal(Color.FromRgb(46, 160, 67),
            (Color)ColorConverter.ConvertFromString(ColorOf("BrushCountdownReady")));
        Assert.Equal(Brushes.OrangeRed.Color,
            (Color)ColorConverter.ConvertFromString(ColorOf("BrushCountdownFinished")));
    }

    [Fact]
    public void 常量组不得被字号槽位接受()
    {
        // 常量是颜色：出现在字号槽位说明取用点写错了（与 activity.level2 同款断言）
        Assert.False(Reg.IsToken("font", "status.friendOnline"));
        Assert.False(Reg.IsToken("font", "timer.running"));
    }
}
