using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SideDesk;

/// <summary>
/// 气泡提示浮窗：独立无边框透明置顶小窗（固定宽度，不被侧边栏窄宽度挤压成逐词换行），
/// 悬浮在侧边栏外侧（左停靠浮在右缘、右停靠浮在左缘），多张卡片自上而下堆叠；
/// 每张卡片带关闭小叉子与自动淡出定时器，栈空后整窗隐藏。
/// </summary>
public sealed class BubbleWindow : Window
{
    /// <summary>浮窗固定宽度（DIP）：明显宽于侧边栏窄宽，保证长文案可读</summary>
    public const double FixedWidth = 280;

    /// <summary>浮窗与侧边栏外缘的水平间距（DIP）</summary>
    private const double EdgeMargin = 6;

    /// <summary>浮窗顶部相对侧边栏顶部的下移量（DIP）</summary>
    private const double TopOffset = 8;

    private readonly StackPanel _stack = new() { VerticalAlignment = VerticalAlignment.Top };

    public BubbleWindow(Window owner)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false; // 弹出时不抢占焦点
        Topmost = true; // 完全居顶：避免被其他应用窗口压住
        Width = FixedWidth;
        SizeToContent = SizeToContent.Height;
        _stack.Margin = new Thickness(12); // 给阴影留渲染空间
        Content = _stack;
        // 属主（侧边栏）移动/缩放时跟随重放
        owner.LocationChanged += (_, _) => FollowOwner();
        owner.SizeChanged += (_, _) => FollowOwner();
    }

    /// <summary>追加一张气泡卡片：durationMs 后自动淡出，关闭小叉子可提前 dismiss</summary>
    public void ShowBubble(string text, int durationMs, bool wrap)
    {
        var card = new Controls.BubbleCard();
        card.Show(text, wrap);
        card.CloseRequested += () => Dismiss(card);
        _stack.Children.Add(card);

        if (!IsVisible) Show();
        UpdateLayout(); // 先测量 ActualHeight，摆放换算才准确
        Place();

        // 淡入
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Framework.Motion.Fade(200)));

        // 定时淡出并移除
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Dismiss(card);
        };
        timer.Start();
    }

    /// <summary>淡出并移除指定卡片；栈空后隐藏整窗（小叉子与定时器双路调用需防重入）</summary>
    private void Dismiss(Controls.BubbleCard card)
    {
        if (!_stack.Children.Contains(card)) return;
        var fadeOut = new DoubleAnimation(1, 0, Framework.Motion.Fade(400));
        fadeOut.Completed += (_, _) =>
        {
            _stack.Children.Remove(card);
            if (_stack.Children.Count == 0 && IsVisible) Hide();
        };
        card.BeginAnimation(OpacityProperty, fadeOut);
    }

    /// <summary>摆放到侧边栏外侧：左停靠浮在右缘、右停靠浮在左缘；顶部对齐侧栏顶并垂直钳制</summary>
    private void Place()
    {
        if (Owner is not AppBarWindow bar) return;
        // 基准取侧栏**收缩态**内缘（#466）：按实时 Width 算会在悬停展开期间偏出 (ExpandedWidth − AppBarWidth)
        double preferredLeft = bar.DockSide == DockEdge.Left
            ? bar.CollapsedInnerEdge + EdgeMargin
            : bar.CollapsedInnerEdge - Width - EdgeMargin;
        // 同栏共存的 AI 推荐浮窗横向让位（#471）：推荐窗叠侧栏向内延伸（宽 180 > 侧栏条），
        // 与内缘外侧起的气泡投影重叠；气泡短命、推荐窗长命，气泡避让
        var fc = FloatingContextWindow.VisibleOf(Owner!);
        Left = FlyoutAnchor.BubbleLeftAvoiding(bar.DockSide, preferredLeft, Width, EdgeMargin,
            fc != null, fc?.Left ?? 0, fc?.Width ?? 0);
        double maxTop = Math.Max(0, bar.Height - ActualHeight);
        Top = bar.Top + Math.Min(TopOffset, maxTop);
    }

    /// <summary>属主移动/缩放后重放（未显示时跳过）</summary>
    private void FollowOwner()
    {
        if (IsVisible) Place();
    }
}
