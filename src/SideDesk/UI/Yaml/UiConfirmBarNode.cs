using System.Windows;
using System.Windows.Controls;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **内联确认条节点**（#657 批 2）：一句话 + 「确认 / 取消」两个按钮，就地嵌在内容里。
///
/// <para>agent 界面里"要不要执行这条命令""要不要覆盖这个文件"这类问询是高频动作，
/// 而声明式此前**没有内联问询的落点**——宿主层的确认弹窗是模态的，用在卡片里的连续交互上太重。</para>
///
/// <para><b>它只负责表态，不负责结果</b>：点确认/取消各派一个动作名（与 Button 同款），
/// 后续怎么变（撤掉这一条、换成结果行）由数据源驱动——渲染器不做乐观更新。</para>
/// </summary>
public static partial class UiRenderer
{
    private static UIElement RenderConfirmBar(UiNode node, Ctx ctx, string source, string here)
    {
        var box = new Border { BorderThickness = new Thickness(1), CornerRadius = Services.ThemeTokens.Radius(4) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        box.Child = row;
        ApplyRadius(node, "radius", ctx, box);
        ApplyBrush(node, "color", ctx, box, Border.BackgroundProperty, null);
        ApplyBrush(node, "border", ctx, box, Border.BorderBrushProperty, null);

        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "text.main");
        ApplyValueSlot(node, "text", ctx, here, v => text.Text = v);
        row.Children.Add(text);

        foreach (var (slot, fallbackKey) in new[] { ("confirm", "common.accept"), ("cancel", "common.decline") })
        {
            var btn = new Button
            {
                Content = node.Events.ContainsKey(slot) ? Framework.Lang.T(fallbackKey) : "",
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (node.Events.TryGetValue(slot, out var action))
                btn.Click += (_, _) => DispatchValue(ctx, btn, action, null, here);
            row.Children.Add(btn);
        }

        ApplyCommon(box, node, ctx, here);
        return box;
    }
}
