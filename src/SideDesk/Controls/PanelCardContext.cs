using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// 侧栏卡片共享状态上下文（批 3 / ADR-0011 Stage 4e 的前置）：
/// 打卡/倒计时/番茄钟/屏幕时间四张卡片分片原先直取宿主（NativeModePanel）私有字段——
/// 体检定性为"伪拆分"（分片寄生宿主状态，不是自治单元）。本类把真正共享的四项状态显式化：
/// 卡片依赖什么一目了然；未来卡片抽成自治 ViewModel/控件时，这就是它的构造参数。
/// 宿主以转发属性把读写路由到这里（<c>NativeModePanel.State.cs</c>）——上下文是唯一事实源，
/// 不做快照拷贝（快标会陈旧：换窗/编辑模式切换时不同步就是 bug）。
/// </summary>
internal sealed class PanelCardContext
{
    /// <summary>宿主主窗口（定位浮窗/弹菜单用）；构造期注入后不再变。</summary>
    public MainWindow? MainWindow { get; set; }

    /// <summary>当前窗口配置；切换侧边栏时由宿主更新。</summary>
    public WindowConfig? CurrentConfig { get; set; }

    /// <summary>窗口配置管理器（持久化）；构造期注入后不再变。</summary>
    public WindowConfigManager? ConfigManager { get; set; }

    /// <summary>编辑模式（拖拽排序/删除入口的显隐）；宿主切换。</summary>
    public bool IsEditMode { get; set; }

    /// <summary>
    /// 卡片数据改动后的整卡重绘（宿主注入 <c>RenderPanels</c>）：卡片与共用接线（如
    /// <see cref="CardRowSort"/>）改完数据经它交还宿主，不必自己拿到宿主的方法名。
    /// 落盘不在此列 —— 由改动方显式调 <see cref="ConfigManager"/>.Save()，与存量卡片同口径。
    /// </summary>
    public Action? Refresh { get; set; }
}
