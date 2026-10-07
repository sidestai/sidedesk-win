using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 折叠块（<c>&lt;details&gt;</c>）承载核心 <see cref="DetailsBlock"/>（issue #356）：钉住解析（Extract/TryGetIndex）、
/// 构建（Build）、展开收起切换（Toggle）。三角图标点击 → Toggle 的 UI 布线依赖真实鼠标事件（InlineUIContainer 交互），
/// 走手工验证；此处直接调 <see cref="DetailsBlock.Toggle"/> 钉住「摘出/插回正文块 + 三角换向」的纯逻辑。
/// Build/Toggle 会建 Path（UIElement）→ 需 STA；Extract/TryGetIndex 是纯字符串函数，不约束线程。
/// </summary>
public class DetailsBlockTests
{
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

    // ---------------- Extract / TryGetIndex（纯字符串，无需 STA） ----------------

    [Fact]
    public void Extract_抽出details并原位换占位符()
    {
        var captures = new List<DetailsCapture>();
        var result = DetailsBlock.Extract("前\n\n<details>\n<summary>标题</summary>\n\n正文\n\n</details>\n\n后", captures);

        var cap = Assert.Single(captures);
        Assert.Equal("标题", cap.Summary);
        Assert.Contains("正文", cap.BodyRaw);
        Assert.False(cap.Open);

        Assert.DoesNotContain("<details", result);   // 原标签被抽走
        Assert.Contains("前", result);
        Assert.Contains("后", result);

        // 占位符独占一段，可被 TryGetIndex 反解回下标 0
        var placeholder = result.Split('\n').First(l => DetailsBlock.TryGetIndex(l, out _));
        Assert.True(DetailsBlock.TryGetIndex(placeholder, out var idx));
        Assert.Equal(0, idx);
    }

    [Fact]
    public void Extract_open属性被识别()
    {
        var captures = new List<DetailsCapture>();
        DetailsBlock.Extract("<details open>\n<summary>S</summary>\n\nB\n\n</details>", captures);
        Assert.True(Assert.Single(captures).Open);
    }

    [Fact]
    public void Extract_多个details按序编号()
    {
        var captures = new List<DetailsCapture>();
        DetailsBlock.Extract("<details><summary>一</summary>甲</details>\n\n<details><summary>二</summary>乙</details>", captures);
        Assert.Equal(2, captures.Count);
        Assert.Equal("一", captures[0].Summary);
        Assert.Equal("二", captures[1].Summary);
    }

    [Fact]
    public void Extract_无details时原样返回且不新建捕获()
    {
        var captures = new List<DetailsCapture>();
        const string md = "就是普通文本\n\n没有折叠块";
        Assert.Equal(md, DetailsBlock.Extract(md, captures));
        Assert.Empty(captures);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("普通段落文字")]
    [InlineData("<details>")]   // 只有开标签、非占位符
    public void TryGetIndex_非占位符返回false(string? text)
    {
        Assert.False(DetailsBlock.TryGetIndex(text, out _));
    }

    // ---------------- Build / Toggle（建 Path，需 STA） ----------------

    [Fact]
    public void Build_折叠态_正文入Hidden且Section只留摘要() => Sta(() =>
    {
        var body = new List<Block> { new Paragraph(new Run("正文一")) };
        var section = DetailsBlock.Build("摘要", body, open: false, ctx: null);

        var state = Assert.IsType<DetailsState>(section.Tag);
        Assert.False(state.Open);
        Assert.NotNull(state.Summary);
        Assert.NotNull(state.Triangle);
        Assert.Same(section, state.Section);
        Assert.Single(state.Hidden);                                        // 折叠：正文暂存 Hidden
        Assert.Single(section.Blocks);                                      // Section 里只有摘要段
        Assert.Contains(section.Blocks, b => ReferenceEquals(b, state.Summary));
    });

    [Fact]
    public void Build_展开态_正文入Section且Hidden为空() => Sta(() =>
    {
        var body = new List<Block> { new Paragraph(new Run("正文一")) };
        var section = DetailsBlock.Build("摘要", body, open: true, ctx: null);

        var state = (DetailsState)section.Tag;
        Assert.True(state.Open);
        Assert.Empty(state.Hidden);                                         // 展开：正文在 Section
        Assert.Equal(2, section.Blocks.Count);                             // 摘要段 + 正文段
    });

    [Fact]
    public void Toggle_折叠展开往返_正文块守恒且三角换向() => Sta(() =>
    {
        var body = new List<Block> { new Paragraph(new Run("a")), new Paragraph(new Run("b")) };
        var section = DetailsBlock.Build("S", body, open: false, ctx: null);
        var state = (DetailsState)section.Tag;

        Assert.False(state.Open);
        Assert.Equal(2, state.Hidden.Count);
        Assert.Single(section.Blocks);                                     // 折叠：只剩摘要段
        var triClosed = state.Triangle?.Data?.ToString();

        DetailsBlock.Toggle(section);                                      // → 展开
        Assert.True(state.Open);
        Assert.Empty(state.Hidden);
        Assert.Equal(3, section.Blocks.Count);                            // 摘要 + 2 正文
        var triOpen = state.Triangle?.Data?.ToString();
        Assert.NotEqual(triClosed, triOpen);                              // 三角 ▶ → ▼

        DetailsBlock.Toggle(section);                                      // → 再收起
        Assert.False(state.Open);
        Assert.Equal(2, state.Hidden.Count);
        Assert.Single(section.Blocks);
        Assert.Equal(triClosed, state.Triangle?.Data?.ToString());        // 三角换回 ▶
    });

    [Fact]
    public void Toggle_非折叠Section安全无操作() => Sta(() =>
    {
        var section = new Section();                                       // Tag 为 null
        section.Blocks.Add(new Paragraph(new Run("x")));
        DetailsBlock.Toggle(section);                                      // 不抛、不改
        Assert.Single(section.Blocks);
        Assert.Null(section.Tag);
    });

    // ---------------- 左侧彩色竖线：仅展开态显示 ----------------

    [Fact]
    public void 左侧竖线_仅展开态着色折叠态透明() => Sta(() =>
    {
        var ctx = RenderContext.Create("BrushStickyNoteText");
        var accent = new SolidColorBrush(Colors.Red);
        ctx.AccentBrush = accent;                                          // headless 无主题资源，显式注入 accent

        var body = new List<Block> { new Paragraph(new Run("正文")) };
        var section = DetailsBlock.Build("摘要", body, open: false, ctx);
        Assert.Equal(Brushes.Transparent, section.BorderBrush);            // 折叠：不显示竖线
        Assert.Equal(new Thickness(0), section.BorderThickness);           // 且不占边框位
        Assert.Equal(new Thickness(0), section.Padding);                   // 也不缩进：摘要行与普通段落左对齐

        DetailsBlock.Toggle(section);                                      // → 展开
        Assert.Same(accent, section.BorderBrush);
        Assert.Equal(new Thickness(2, 0, 0, 0), section.BorderThickness);
        Assert.Equal(new Thickness(6, 0, 0, 0), section.Padding);

        DetailsBlock.Toggle(section);                                      // → 再收起
        Assert.Equal(Brushes.Transparent, section.BorderBrush);
        Assert.Equal(new Thickness(0), section.BorderThickness);
        Assert.Equal(new Thickness(0), section.Padding);
    });

    [Fact]
    public void 左侧竖线_以展开态构建即着色() => Sta(() =>
    {
        var ctx = RenderContext.Create("BrushStickyNoteText");
        var accent = new SolidColorBrush(Colors.Blue);
        ctx.AccentBrush = accent;
        var section = DetailsBlock.Build("摘要", new List<Block> { new Paragraph(new Run("正文")) }, open: true, ctx);
        Assert.Same(accent, section.BorderBrush);
        Assert.Equal(new Thickness(2, 0, 0, 0), section.BorderThickness);   // 以展开态构建：竖线与缩进到位
        Assert.Equal(new Thickness(6, 0, 0, 0), section.Padding);
    });

    [Fact]
    public void 三角图标_用主题主色accent() => Sta(() =>
    {
        var ctx = RenderContext.Create("BrushStickyNoteText");
        var accent = new SolidColorBrush(Colors.Purple);
        ctx.AccentBrush = accent;                                          // headless 无主题资源，显式注入 accent
        var section = DetailsBlock.Build("摘要", new List<Block> { new Paragraph(new Run("正文")) }, open: false, ctx);
        var state = Assert.IsType<DetailsState>(section.Tag);
        Assert.Same(accent, state.Triangle?.Fill);                         // 三角与勾选框 / 左侧竖线同用主题主色
    });

    [Fact]
    public void 三角命中区_为正方形透明容器() => Sta(() =>
    {
        var section = DetailsBlock.Build("摘要", new List<Block> { new Paragraph(new Run("正文")) }, open: false, ctx: null);
        var state = Assert.IsType<DetailsState>(section.Tag);
        // 摘要首内联承载的是正方形命中区（Border），三角 Path 居中其内：点击区＝整块正方形而非尖角小三角
        var hit = Assert.IsType<Border>(Assert.IsType<InlineUIContainer>(state.Summary!.Inlines.FirstInline).Child);
        Assert.Equal(hit.Width, hit.Height);                          // 正方形
        Assert.Equal(Brushes.Transparent, hit.Background);            // 透明但参与命中测试：整块可点
        Assert.Same(state.Triangle, hit.Child);                       // 三角居中在命中区内
    });
}
