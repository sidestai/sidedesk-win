using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// NativeModePanel 的共享状态分片（批 3）：四项跨卡片共享状态搬到 <see cref="PanelCardContext"/>，
/// 宿主原私有字段改为**转发属性**——全部存量读写（宿主 111/81/38/27 处）零改动地路由到上下文，
/// 卡片分片则直接经 CardCtx 取（不再触碰宿主私有名）。
/// 之所以转发而非删字段：一次改 250+ 处调用点的"干净"方案回归面不可控；转发让单一事实源落位，
/// 存量调用点可在后续批次自然消亡（用一处少一处，最终删转发）。
/// </summary>
public partial class NativeModePanel
{
    /// <summary>卡片共享状态上下文（唯一事实源；卡片分片经它取状态，见 PanelCardContext 注释）。</summary>
    internal PanelCardContext CardCtx { get; } = new();

    private MainWindow? _mainWindow
    {
        get => CardCtx.MainWindow;
        set => CardCtx.MainWindow = value;
    }

    // 当前窗口配置
    private WindowConfig? _currentWindowConfig
    {
        get => CardCtx.CurrentConfig;
        set => CardCtx.CurrentConfig = value;
    }

    private WindowConfigManager? _configManager
    {
        get => CardCtx.ConfigManager;
        set => CardCtx.ConfigManager = value;
    }

    // 编辑模式（持久化到 AppSettings）
    private bool _isEditMode
    {
        get => CardCtx.IsEditMode;
        set => CardCtx.IsEditMode = value;
    }
}
