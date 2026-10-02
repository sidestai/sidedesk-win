using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-外观页（[UI-2] #72 Stage 4d 第十批）：状态与流程在
/// <see cref="AppearanceSettingsViewModel"/>，本文件只做「需要窗口/宿主」的接线——
/// 颜色校验（BrushConverter，保持与整改前同款宽口径）、三个宿主动作
/// （刷新原生面板 / 应用通知条 / 应用面板透明度），以及两个数值输入框的失焦提交。
/// </summary>
public partial class AppearanceSettingsPage : UserControl
{
    private readonly AppearanceSettingsViewModel _viewModel;

    public AppearanceSettingsPage()
    {
        InitializeComponent();
        _viewModel = new AppearanceSettingsViewModel();
        DataContext = _viewModel;

        // 与整改前一致：用 WPF 的 BrushConverter 校验（它接受命名颜色等更宽的口径）
        _viewModel.IsValidColor = color =>
        {
            if (string.IsNullOrWhiteSpace(color)) return false;
            try
            {
                return new BrushConverter().ConvertFrom(color.Trim()) is SolidColorBrush;
            }
            catch
            {
                return false;
            }
        };

        _viewModel.RefreshHostPanels = () =>
        {
            // 即时重新渲染所有主窗口的原生面板（隐藏标题 / 卡片字号 / 边框色变化都需要）
            foreach (Window window in Application.Current.Windows)
                if (window is MainWindow main) main.RefreshNativePanels();
        };
        _viewModel.ApplyNotificationStrip = () =>
        {
            foreach (Window window in Application.Current.Windows)
                if (window is MainWindow main) main.ApplyNotificationStrip();
        };
        _viewModel.ApplyPanelBackgroundOpacity = () =>
        {
            // 与整改前一致：按透明度给每个主窗口赋一层黑色底的 ARGB 画刷
            double opacity = ((App)Application.Current).AppSettings.BackgroundOpacity / 100.0;
            foreach (Window window in Application.Current.Windows)
                if (window is MainWindow main)
                    main.Background = new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), 0, 0, 0));
        };
    }

    /// <summary>供宿主设置窗口调用（导航到本页时重读设置；语言切换后宿主也会调它重建配色主题下拉）</summary>
    public AppearanceSettingsViewModel ViewModel => _viewModel;

    private void BgOpacityBox_LostFocus(object sender, RoutedEventArgs e) => _viewModel.ApplyBgOpacity();

    private void CardFontSizeBox_LostFocus(object sender, RoutedEventArgs e) => _viewModel.ApplyCardFontSize();

    private void ShareBorderHexBox_LostFocus(object sender, RoutedEventArgs e)
        => _viewModel.ApplyBorderColor(isShare: true, _viewModel.ShareColorText);

    private void TeamBorderHexBox_LostFocus(object sender, RoutedEventArgs e)
        => _viewModel.ApplyBorderColor(isShare: false, _viewModel.TeamColorText);
}
