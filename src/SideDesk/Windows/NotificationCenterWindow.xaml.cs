using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Windows;

/// <summary>
/// 通知中心窗口（[UI-2] #72 Stage 4b）：展示所有历史通知（含 silent 静默通知），
/// 支持已读标记、清空、点击执行动作。
/// <para>
/// 整改前这里是 354 行命令式 UI 构建；现在界面在 <c>NotificationCenterWindow.xaml</c>，
/// 状态与命令在 <see cref="NotificationCenterViewModel"/>，本文件只留接线：
/// 打开时刷新、关闭时退订、条目点击转发、标题栏拖动。
/// </para>
/// </summary>
public partial class NotificationCenterWindow : ThemedWindow
{
    private readonly NotificationCenterViewModel _viewModel;

    public NotificationCenterWindow() : this(new NotificationCenterViewModel())
    {
    }

    /// <summary>注入 ViewModel（单测/预览用；默认构造走真实通知服务）</summary>
    public NotificationCenterWindow(NotificationCenterViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        // 打开时不批量标已读：未读状态以服务端逐条记录为准，列表行显示红点，
        // 点击某行才标已读（行内红点消失；全部已读后外层菜单红点随之消除）
        Loaded += (s, e) => _viewModel.Refresh();
        // 关闭时退订历史变更（订阅由 ViewModel 构造时挂上，与原实现同为「开窗即订阅」）
        Closed += (s, e) => _viewModel.Dispose();
    }

    /// <summary>点击条目空白区：切换展开 → 标已读 → 执行 clickMain</summary>
    private void Item_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // 动作按钮点击已在 Button 内被消费（与原实现的同名判断一致），此处只处理条目空白区
        if (e.Handled) return;
        if ((sender as FrameworkElement)?.DataContext is NotificationItemViewModel item)
            _viewModel.ActivateItemCommand.Execute(item);
    }

    /// <summary>标题栏拖动（与原实现一致：按在按钮上时不拖动）</summary>
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Button) return;
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
