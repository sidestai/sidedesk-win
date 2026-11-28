using System;
using System.Linq;
using System.Threading;
using System.Windows.Shapes;
using SideDesk.Controls;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 通用矢量图标库（红线 10 —— 图标一律 SVG / issue #252）：语义名都能解析出几何（path 数据没写坏）、
/// 未知名回退成中性方块而**不留白**、卡片目录用到的 20 个语义名都在库里。
///
/// <para><b>为什么目录名在测试里重复一份</b>：图标名由 <c>NativeModePanel.AddCards</c> 的目录给出，
/// 而取目录要构造真实面板实例（单测不适合）。重复的风险由两边兜住 —— 库里漏名这里当场红；
/// 目录新增卡片时同步加名（AddCards 处已注明）。</para>
/// </summary>
public class UiIconsTests
{
    /// <summary>添加卡片目录用到的语义名（与 Controls/NativeModePanel.AddCards.cs 一致）</summary>
    private static readonly string[] CardCatalogIcons =
    {
        "group", "notes", "folder", "bolt", "tomato", "diamond", "todo", "clipboard", "check", "fire",
        "timer", "hourglass", "calendar", "monitor", "stats", "trend", "traffic", "friends", "search", "package",
    };

    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw new AggregateException(error).Flatten();
    }

    [Fact]
    public void 每个登记名都能解析出几何_path数据没写坏() => Sta(() =>
    {
        Assert.NotEmpty(UiIcons.Names);
        foreach (var name in UiIcons.Names)
        {
            var icon = UiIcons.Create(name, 20);
            Assert.NotNull(icon.Data);
            Assert.False(icon.Data!.IsEmpty(), name + " 的几何为空");
        }
    });

    [Fact]
    public void 未知语义名_回退成中性方块而不是留白() => Sta(() =>
    {
        Assert.False(UiIcons.Has("__不存在的图标__"));
        var icon = UiIcons.Create("__不存在的图标__", 20);
        Assert.NotNull(icon.Data);
        Assert.False(icon.Data!.IsEmpty());
    });

    [Fact]
    public void 尺寸按参数给_不写死数值() => Sta(() =>
    {
        var icon = UiIcons.Create("timer", 16);
        Assert.IsType<Path>(icon);
        Assert.Equal(16, icon.Width);
        Assert.Equal(16, icon.Height);

        // 换语义色（换肤生效路径）不抛，图形照旧
        var muted = UiIcons.Create("timer", 24, "text.muted");
        Assert.NotNull(muted.Data);
    });

    [Fact]
    public void 添加卡目录用到的语义名都在库里()
    {
        var missing = CardCatalogIcons.Where(n => !UiIcons.Has(n)).ToArray();
        Assert.True(missing.Length == 0, "目录图标名未在 UiIcons 登记：" + string.Join(", ", missing));
    }
}
