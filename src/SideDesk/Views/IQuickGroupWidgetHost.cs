using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SideDesk.Models;

namespace SideDesk.Views;

/// <summary>
/// 快捷组控件构建对宿主服务的依赖（#331：从 QuickGroupUIService.WidgetBuilding / PanelBuilding 迁出）。
/// 只声明构建器真正用到的成员——把"构建代码直取 Service 私有状态"的隐式耦合变成显式契约，
/// 与 <see cref="IQuickGroupDialogHost"/> 同款哲学：UI 归 UI，服务归服务，中间靠窄接口说话。
/// </summary>
internal interface IQuickGroupWidgetHost
{
    // ---- 状态 ----
    Window? OwnerWindow { get; }
    WindowConfig? OwnerWindowConfig { get; }
    bool IsEditMode { get; }
    /// <summary>本服务实例绑定的分组 Id（1:1 面板绑定模式）；null = 未绑定</summary>
    string? BoundGroupId { get; }
    /// <summary>面板可调高包装注入点（由 NativeModePanel 设置）</summary>
    Func<UIElement, UIElement>? ContentResizer { get; }
    /// <summary>分组容器（PanelBuilder 遍历标题栏更新计数用）</summary>
    StackPanel Container { get; }

    // ---- 刷新 ----
    void LoadGroups();
    void LoadSingleGroup(string groupId);
    void RefreshGroupView();

    // ---- 项窗口操作 ----
    void OpenQuickItem(QuickItem item);
    void CloseItemWindow(QuickItem item);
    void ApplyTopmostIfPossible(QuickItem item);
    void ApplyTaskbarVisibility(QuickItem item);

    // ---- 计时器 ----
    void AccumulateToDailyRecord(TimerItem timer);

    // ---- 对话框 ----
    void ShowEditItemDialog(QuickItem item, string groupId, Button btn);
    void ShowEditTimerDialog(TimerItem timer, PanelItem panel);
    void ShowEditGroupDialog(QuickGroup group);
    void ShowAddItemDialog(string groupId, UniformGrid? contentPanel, string? presetType);
    void ShowPickWindowDialog(string? groupId);

    // ---- UI 更新 ----
    void UpdateGroupTitleCount(string groupId);
    void AddNewItemToUI(QuickItem newItem, string groupId, UniformGrid? contentPanel);
    void AddGroupToUI(QuickGroup group);
    void NotifyGroupDeleted(string groupId);

    // ---- 分组操作 ----
    void SetDisplayMode(QuickGroup group, string mode);
    void TileGroupWindows(QuickGroup group);
    void ShareGroup(QuickGroup group);

    // ---- 项按钮追踪 ----
    void RegisterItemButton(ItemButtonRef r);
    void RemoveItemButtons(QuickItem item);
    ItemButtonRef? FindItemButtonRef(Button btn);
}

/// <summary>
/// 快捷项按钮引用（原先 QuickGroupUIService 的 private 嵌套类，#331 迁出供构建器与交互层共享）。
/// 构建器登记，交互层（前台高亮）读改。
/// </summary>
internal class ItemButtonRef
{
    public QuickItem Item = null!;
    public Button Button = null!;
    public Brush BaseBackground = Brushes.Transparent;
    public bool IsActive;
    public bool IsAlive;
}
