using SideDesk.Framework;
using System.Windows;
using System.Windows.Input;

namespace SideDesk.Controls;

/// <summary>
/// 主题化窗口基类：统一处理对话框的通用行为，消除各窗口重复的样板。
/// <para>
/// 回收的样板（整改前散落 81 处）：
/// <c>SourceInitialized += (s, e) =&gt; App.UpdateWindowDwmTheme(this);</c>
/// —— 见 <c>Views/AddCardDialog.xaml.cs:30</c>、<c>Views/RenameDialog.xaml.cs:13</c> 等。
/// </para>
/// <para>
/// 额外收益：整改前**主题切换时已打开的窗口不会更新标题栏**（只在创建时设一次）；
/// 本基类订阅 <see cref="App.ThemeChanged"/> 做实时同步。
/// </para>
/// </summary>
public class ThemedWindow : Window
{
    /// <summary>是否允许 ESC 关闭。默认 false —— 迁移时由各窗口显式开启，避免改变现有交互</summary>
    public bool CloseOnEscape { get; set; }

    public ThemedWindow()
    {
        SourceInitialized += OnSourceInitialized;
        App.ThemeChanged += OnAppThemeChanged;
        Closed += OnClosed;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        App.UpdateWindowDwmTheme(this);
    }

    private void OnAppThemeChanged()
    {
        // 主题可能在非 UI 线程触发；DWM 调用必须回 UI 线程
        if (Dispatcher.CheckAccess()) App.UpdateWindowDwmTheme(this);
        else UiDispatch.Send(() => App.UpdateWindowDwmTheme(this));
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!CloseOnEscape || e.Key != Key.Escape) return;
        e.Handled = true;
        try
        {
            // ShowDialog 打开的窗口：赋值 DialogResult 即关闭并返回 false
            DialogResult = false;
        }
        catch (InvalidOperationException)
        {
            // 非 ShowDialog 打开：赋值会抛异常，退化为直接关闭
            Close();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        // 静态事件必须退订，否则窗口实例无法回收
        App.ThemeChanged -= OnAppThemeChanged;
    }
}
