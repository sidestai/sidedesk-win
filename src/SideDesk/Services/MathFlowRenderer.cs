using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SideDesk.Services;

/// <summary>
/// LaTeX → WPF 矢量渲染（#349 原生 Markdown 预览的公式层）：
/// WpfMath（XamlMath）原生排版，不走 WebView2/KaTeX。
///
/// <para><b>降级约定</b>：WpfMath 不支持的记号 / 解析失败 → 等宽源码 <c>Run</c>，绝不抛到调用方。</para>
/// </summary>
public static class MathFlowRenderer
{
    /// <summary>行内公式 <c>$…$</c> → InlineUIContainer；失败降级为等宽 Run（返回 null 表示 caller 用降级）。</summary>
    public static Inline? RenderInline(string tex, double fontSize, Brush? foreground)
    {
        try
        {
            var el = BuildFormulaElement(tex, fontSize, foreground, isBlock: false);
            return el == null ? null : new InlineUIContainer(el) { BaselineAlignment = BaselineAlignment.Center };
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("StickyMarkdown", $"行内公式渲染失败，降级源码: {ex.Message}");
            return null;
        }
    }

    /// <summary>块级公式 <c>$$…$$</c> → BlockUIContainer；失败降级为等宽 Paragraph。</summary>
    public static Block? RenderBlock(string tex, double fontSize, Brush? foreground, Brush? background)
    {
        try
        {
            var el = BuildFormulaElement(tex, fontSize, foreground, isBlock: true);
            if (el != null) return new BlockUIContainer(el) { Margin = new Thickness(0, 4, 0, 4) };
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("StickyMarkdown", $"块级公式渲染失败，降级源码: {ex.Message}");
        }
        return MakeFallbackParagraph(tex, fontSize, foreground, background);
    }

    /// <summary>WpfMath 核心：解析 LaTeX → FormulaControl。返回 null = 调用方走降级。</summary>
    private static UIElement? BuildFormulaElement(string tex, double fontSize, Brush? foreground, bool isBlock)
    {
        if (string.IsNullOrWhiteSpace(tex)) return null;
        var parser = WpfMath.Parsers.WpfTeXFormulaParser.Instance;
        var formula = parser.Parse(tex, null);
        if (formula == null) return null;

        var control = new WpfMath.Controls.FormulaControl
        {
            Formula = tex,
            Scale = Math.Max(0.8, fontSize / 14.0),
            Foreground = foreground ?? Brushes.Black,
            HorizontalAlignment = isBlock ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return control;
    }

    /// <summary>降级段落：等宽 + 浅底色展示源码。</summary>
    private static Paragraph MakeFallbackParagraph(string tex, double fontSize, Brush? foreground, Brush? background)
    {
        var p = new Paragraph(new Run("$$" + tex + "$$"))
        {
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            FontSize = fontSize * 0.9,
            Foreground = foreground ?? Brushes.Gray,
            Margin = new Thickness(0, 4, 0, 4),
        };
        if (background != null) p.Background = background;
        return p;
    }

    /// <summary>行内降级 Run（公式解析失败时由调用方放回段落）。</summary>
    public static Inline MakeFallbackInline(string tex, double fontSize, Brush? foreground)
    {
        return new Run("$" + tex + "$")
        {
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            FontSize = fontSize * 0.9,
            Foreground = foreground ?? Brushes.Gray,
        };
    }
}
