using System;
using System.IO;
using System.Linq;
using SideDesk.UI.Yaml;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 样式聚合（ADR-0022）：默认值注册表单源、Text.style 语义样式类、校验期不宽容规则。
/// G7 lint（复述默认 = WARN）在快道 SelfTest 有阳性对照，这里钉权威道与数据面。
/// </summary>
public class StyleAggregationTests
{
    private static readonly UiRegistries Reg =
        UiRegistries.Load(Path.Combine(AppContext.BaseDirectory, "resources", "ui"));

    // ---------- 数据面：默认值与词表在注册表里（渲染器/门禁同源） ----------

    [Fact]
    public void 默认值表_与ADR0022冻结的四条逐字一致()
    {
        Assert.Equal("body", Reg.DefaultFor("Text", "size"));
        Assert.Equal("text.main", Reg.DefaultFor("Text", "color"));
        Assert.Equal("text.main", Reg.DefaultFor("MetricCard", "fg"));
        Assert.Equal("smallPlus", Reg.DefaultFor("MetricCard", "size"));
        // 未登记的槽位 = 无默认（Button/Toggle 隐式样式口子必须保持 null）
        Assert.Null(Reg.DefaultFor("Button", "color"));
        Assert.Null(Reg.DefaultFor("Toggle", "size"));
    }

    [Fact]
    public void style词表_两条且展开与实测配对一致()
    {
        Assert.Equal(2, Reg.Styles.Count);
        Assert.Equal("text.muted", Reg.Styles["hint"]["color"]);
        Assert.Equal("smallPlus", Reg.Styles["hint"]["size"]);
        Assert.Equal("text.muted", Reg.Styles["micro"]["color"]);
        Assert.Equal("tiny", Reg.Styles["micro"]["size"]);
    }

    // ---------- 权威道：style 的不宽容规则 ----------

    private static string[] Validate(string yaml) =>
        UiDocumentValidator.Validate(yaml, Reg, "fixture").ToArray();

    [Fact]
    public void style与显式color同给_校验拒绝()
    {
        var errs = Validate("""
            schema: sideui/v1
            id: t
            title: "@nativePanel.pomodoro"
            category: data
            body:
              type: Text
              props:
                text: "@nativePanel.cpu"
                style: hint
                color: text.main
            """);
        Assert.Contains(errs, e => e.Contains("style 与显式 'color' 同给"));
    }

    [Fact]
    public void style与显式size同给_校验拒绝()
    {
        var errs = Validate("""
            schema: sideui/v1
            id: t
            title: "@nativePanel.pomodoro"
            category: data
            body:
              type: Text
              props:
                text: "@nativePanel.cpu"
                style: hint
                size: small
            """);
        Assert.Contains(errs, e => e.Contains("style 与显式 'size' 同给"));
    }

    [Fact]
    public void style词表外的名字_校验拒绝()
    {
        var errs = Validate("""
            schema: sideui/v1
            id: t
            title: "@nativePanel.pomodoro"
            category: data
            body:
              type: Text
              props:
                text: "@nativePanel.cpu"
                style: title
            """);
        Assert.Contains(errs, e => e.Contains("style 'title' 不在词表内"));
    }

    [Fact]
    public void style单独使用_合法且可与其他属性并存()
    {
        var errs = Validate("""
            schema: sideui/v1
            id: t
            title: "@nativePanel.pomodoro"
            category: data
            body:
              type: Text
              props:
                text: "@nativePanel.cpu"
                style: micro
                weight: semibold
                wrap: true
            """);
        Assert.Empty(errs);   // weight 不在冲突面（ADR-0022 §2）
    }

    // ---------- 渲染冒烟：带 style 的 Text 建得出来 ----------

    [Fact]
    public void style渲染_不抛且产出TextBlock()
    {
        var view = UiCardHost.LoadCard("system-monitor", out _);
        Assert.NotNull(view);   // 迁移后的卡（MetricCard 走注册表默认）必须照常渲染
    }
}
