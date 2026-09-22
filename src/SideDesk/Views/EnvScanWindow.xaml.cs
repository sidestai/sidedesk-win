using SideDesk.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// AI 环境体检窗口（#61）：硬件摘要 + 工具探测结果（✓/✗ 分组），一键复制纯文本报告。
/// <para>
/// 全部逻辑与数据在 <see cref="EnvScanViewModel"/>；本类只负责装配 DataContext 与触发首扫，
/// 不持有任何服务引用（整改前直接调 <c>EnvScanService</c> 静态方法并手工捏 TextBlock）。
/// </para>
/// </summary>
public partial class EnvScanWindow : ThemedWindow
{
    private readonly EnvScanViewModel _viewModel;

    public EnvScanWindow() : this(new EnvScanViewModel())
    {
    }

    /// <summary>注入自定义 ViewModel（供测试或复用场景）</summary>
    public EnvScanWindow(EnvScanViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        // VM 内部已捕获扫描异常并落到状态行，此处不会抛出
        await _viewModel.ScanAsync();
    }
}
