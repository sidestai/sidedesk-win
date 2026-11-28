using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **文本输入节点**（#657 批 2）：声明式此前**完全没有**输入通道——"用户打字"这件事表达不了，
/// 而这正是 agent 界面最核心的一环（提问、确认、改参数都得打字）。
///
/// <para><b>值怎么出去</b>：动作名不携带参数（ADR-0017 §1），所以走两条并行的通道——
/// ① 写进元素的 <c>Tag</c>（与 FileDrop 同款，宿主拿得到元素就取）；
/// ② 经 <see cref="IUiActionHost.TryInvoke(string,string?)"/> 的**带值重载**直接交给宿主。
/// 模块卡那条链路用的是 ②（它能拿到值去做跨进程调用）。</para>
///
/// <para><b>两个事件的分工</b>：<c>submit</c>（回车）立即派发；<c>input</c>（文本变化）
/// **300ms 防抖**——跨进程模块通道经不起逐键往返，防抖是这里唯一负责任的默认值。</para>
///
/// <para><b>v1 边界</b>：<c>placeholder</c> 落到 <c>ToolTip</c>（WPF 原生 TextBox 没有占位符，
/// 真占位符要自定模板，留待该节点下一批）；不做富文本、不做多行（<c>AcceptsReturn</c> 固定 false，
/// 多行场景需要与 submit 的键位重新协商）。</para>
/// </summary>
public static partial class UiRenderer
{
    /// <summary>input 事件的防抖窗口（毫秒）。</summary>
    private const int TextInputDebounceMs = 300;

    private static UIElement RenderTextBox(UiNode node, Ctx ctx, string source, string here)
    {
        var box = new TextBox { AcceptsReturn = false, TextWrapping = TextWrapping.NoWrap };
        ApplyValueSlot(node, "text", ctx, here, v => box.Text = v);
        ApplyValueSlot(node, "placeholder", ctx, here, v => box.ToolTip = string.IsNullOrEmpty(v) ? null : v);
        ApplyFontSize(node, "size", ctx, box, Control.FontSizeProperty);
        ApplyCommon(box, node, ctx, here);

        var hasSubmit = node.Events.TryGetValue("submit", out var submitAction);
        var hasInput = node.Events.TryGetValue("input", out var inputAction);

        if (hasSubmit)
        {
            box.KeyDown += (_, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Enter) return;
                e.Handled = true;
                Dispatch(ctx, box, submitAction!, here);
            };
        }

        if (hasInput)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TextInputDebounceMs) };
            timer.Tick += (_, _) => { timer.Stop(); Dispatch(ctx, box, inputAction!, here); };
            box.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };   // 每次变化重开窗口
            box.Unloaded += (_, _) => timer.Stop();                          // 卡片撤下即停，不留定时器
        }

        return box;
    }

    /// <summary>把当前文本交给宿主：Tag 一份（供拿得到元素的宿主），带值调用一份（模块卡走这条）。</summary>
    private static void Dispatch(Ctx ctx, TextBox box, string action, string here) =>
        DispatchValue(ctx, box, action, box.Text, here);

    /// <summary>共用的"把值交出去"：Tag 一份 + 带值调用一份；未注册的动作如实记日志（不静默）。</summary>
    private static void DispatchValue(Ctx ctx, FrameworkElement el, string action, string? value, string here)
    {
        el.Tag = value;
        if (ctx.Actions == null || !ctx.Actions.TryInvoke(action, value))
            Log($"{here} 的动作 '{action}' 未注册（宿主未提供或名字拼错）");
    }
}
